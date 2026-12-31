using System;
using System.Collections.Generic;
using System.Diagnostics;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames.Points;
using BrilliantSkies.Environments;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Runs the mod. The hook notes every explosion the game wants to show. Once per frame the notes become Blasts for the
    /// Stage, vents are looked for, and just before the camera takes its picture the scene is handed to the GPU.
    /// On: the game's explosions are ours. Resting, for the map: they are the game's, but our memory stays. Off: nothing of us is left.
    /// </summary>
    [DefaultExecutionOrder(500)] // after the game has moved its craft and its camera
    internal sealed class Director : MonoBehaviour
    {
        internal const int MostRequests = 256;
        private const double HullMs = 0.15, LeastMs = 0.04, UrgentMs = 0.6; // for everything that reads blocks, what the search for vents gets at least, and for a few frames after a blast in a closed room

        private readonly Request[] requests = new Request[MostRequests]; private int requestCount;
        private readonly Stopwatch clock = new Stopwatch(); private readonly List<(GpuHost host, int since)> leaving = new List<(GpuHost, int)>();
        private readonly HullWatch hulls = new HullWatch(); private readonly Surroundings around = new Surroundings(); private readonly DebrisTrails debris = new DebrisTrails(); private readonly SmokeWatch smoke = new SmokeWatch(); private BlastTracker blasts = null!; private PieceDirector pieces = null!; private FireWatch fires = null!;
        private Settings settings = null!; private Overlay overlay = null!; private LightPool lights = null!; private NukeHook nuke = null!;
        private ExplosionHook? hook; private GameObject? nothing; private GpuHost? host; private Stage? stage; private Limits limits = null!; private Camera? view; private Vector3 eye; private string? stopped; private bool told; private volatile bool prepared; private Quality made; private Action? withdraw;

        internal Settings Settings => settings; internal Stage? Stage => stage; internal GpuHost? Host => host; internal BlastTracker Blasts => blasts; internal PieceDirector Pieces => pieces; internal FireWatch Fires => fires; internal SmokeWatch Smoke => smoke;
        internal double MainMs { get; private set; } internal double RenderMs => host?.CpuMs ?? 0; internal double GpuMs => host?.GpuMs ?? 0;
        /// <summary>Explosions noted since the start.</summary>
        internal int Requests { get; private set; }
        internal string Status => stopped ?? (hook == null || !hook.Active ? "idle" : stage != null && stage.Alive ? "running" : "ready");

        private void Awake()
        {
            try { Prepare(); prepared = true; } catch (Exception e) { Log.Error("could not start. The game's own explosions stay.", e); stopped = "could not start"; enabled = false; }
        }

        private void Prepare()
        {
            settings = Settings.Load(); overlay = gameObject.AddComponent<Overlay>(); overlay.Director = this; overlay.enabled = false; lights = new LightPool(transform); nuke = new NukeHook(transform); pieces = new PieceDirector(hulls, around); blasts = new BlastTracker(hulls, around); fires = new FireWatch(hulls, around);
            GameEvents.FrameShifted += OnFrameShifted; GameEvents.PreFixedUpdateEvent.RegWithEvent(OnPhysics); GameEvents.ClearBattleEffects.RegWithEvent(Forget, false); Camera.onPreRender += BeforePicture;
            try { withdraw = SettingsTab.Offer(this); } catch (Exception e) { Log.Warn("no tab in the game's options, the settings file and the keys still work: " + e.Message); }
        }

        private void OnDestroy()
        {
            if (nuke == null || blasts == null) return; // never started
            GameEvents.FrameShifted -= OnFrameShifted; GameEvents.PreFixedUpdateEvent.UnregWithEvent(OnPhysics); GameEvents.ClearBattleEffects.UnregWithEvent(Forget); Camera.onPreRender -= BeforePicture; withdraw?.Invoke(); Stop();
        }

        // The game moved its coordinates. OriginMoved sounds like the event for this, but fires every frame.
        private void OnFrameShifted(UniversalFrame frame, UniversalTransform from, UniversalTransform to, Vector3d delta)
        {
            var by = delta.ToSingle(); stage?.Shift(BlastTracker.V(by)); blasts.Shift(by); hulls.Shift(by); debris.Shift(by); smoke.Shift(by); pieces.Shift(by); fires.Shift(by); eye += by;
            for (int i = 0; i < requestCount; i++) requests[i].At += by;
            for (int i = 0; i < Api.Where.Length; i++) Api.Where[i] += new Vector4(by.x, by.y, by.z, 0f);
        }

        /// <summary>The last moment to read how large the explosions were: the game is about to push the craft and forget them.</summary>
        private void OnPhysics(ITimeStep _)
        {
            if (hook == null || !hook.Active || stage == null) return;
            blasts.PhysicsStep(); try { if (hulls.ReadForces()) blasts.Resize(stage); } catch (Exception e) { hulls.GoBlind(e); }
        }

        /// <summary>A battle was left.</summary>
        private void Forget() { requestCount = 0; NukeHook.Went.Clear(); blasts.Clear(); debris.Clear(); smoke.Release(); pieces.Clear(); fires.Release(); stage?.Clear(); lights.Off(); host?.Rest(); }

        /// <summary>Called by the hook, often several times per frame and before the damage is worked out. Only takes a note. False for what we would not show: the game then does.</summary>
        private bool Note(float size, Vector3 at)
        {
            if (requestCount == requests.Length || !((at - eye).sqrMagnitude < limits.Range * limits.Range * 0.98f)) return false;
            requests[requestCount++] = new Request { At = at, Size = size }; Requests++; return true;
        }

        private void LateUpdate()
        {
            if (!prepared) return; clock.Restart();
            for (int i = leaving.Count - 1; i >= 0; i--) if (leaving[i].host.TryDispose(leaving[i].since)) leaving.RemoveAt(i);
            if (stopped != null) { if (leaving.Count == 0) enabled = false; return; }
            try { Keys(); Frame(); } catch (Exception e) { Quit(e); }
            MainMs += (clock.Elapsed.TotalMilliseconds - MainMs) * 0.05;
        }

        private void Frame()
        {
            var env = FtdEnvironmentManager.Exists ? FtdEnvironmentManager.Instance : null; var inputs = env?.Inputs;
            if (!settings.Enabled || env == null || inputs == null) { if (hook != null || host != null) Stop(); return; }
            var camera = Get.CamData.IsValid ? Get.CamData.Main : null; if (camera == null || inputs.IsMapView || inputs.IsOrthographic || camera.orthographic) { Rest(); return; }
            eye = camera.transform.position; var here = BlastTracker.V(eye); if (!here.Finite) { Rest(); return; }
            if (host != null && made != settings.Quality) Stop(); // all memory is made for one quality
            if (host == null)
            {
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !ExplosionHook.Possible) { stopped = "needs Direct3D 11 and this game version"; Log.Warn(stopped + ". The game's own explosions stay."); return; }
                limits = settings.Limits; made = settings.Quality; host = new GpuHost(limits) { Timing = overlay.enabled }; stage = new Stage(limits); stage.Step(0f, here); // so that it knows from where we look
            }
            limits.Amount = settings.Amount; limits.Intensity = settings.Intensity;
            if (host.Failure != null) throw new InvalidOperationException(host.Failure);
            if (hook?.Failure != null) throw new InvalidOperationException("could not show a blast", hook.Failure);
            if (host.Note != null) { Log.Info(host.Note); host.Note = null; }
            hook ??= new ExplosionHook(Note, nothing = Nothing()); hook.Install(); hook.Active = true; nuke.Active = true; view = camera;
            if (hook.Foreign && !told) { told = true; Log.Warn("another mod changes explosions too. It may show its own as well as ours."); }

            around.Look(env, inputs); hulls.Survey(eye, limits.HullRange); long began = Stopwatch.GetTimestamp(), until = began + Ticks(HullMs); Nukes(); if (stage!.Alive || requestCount > 0) around.Tell(stage, eye);
            requestCount = blasts.Take(requests, requestCount, stage!, limits, eye, until); float seconds = Time.deltaTime; // 0 while paused
            blasts.Step(stage!, seconds, Math.Max(until, Stopwatch.GetTimestamp() + Ticks(blasts.Urgent ? UrgentMs : LeastMs)));
            pieces.Step(settings.Pieces, settings.Quality, settings.Amount, stage!, camera, eye, seconds); // before the trails, so that they do not follow what it takes away
            debris.Step(stage!, blasts, around, seconds); hulls.Note(); stage!.Wind = BlastTracker.V(Surroundings.Wind); smoke.Step(settings.Smoke, stage, around, eye, limits.Range, seconds);
            fires.Step(settings.Fires, stage, eye, limits.Range, seconds);
            stage.Step(seconds, here); if (settings.Lights) lights.Show(stage.Lamps, stage.Lasting, stage.LampCount); else lights.Off();
            if (stage.Alive) host.Attach(camera);
        }

        private static long Ticks(double ms) => (long)(ms * 0.001 * Stopwatch.Frequency);

        private void Nukes()
        {
            var went = NukeHook.Went; if (went.Count == 0) return;
            foreach (var t in went)
            {
                if (t == null) continue; var at = t.position;
                if ((at - eye).magnitude < limits.Range && requestCount < requests.Length) { requests[requestCount++] = new Request { At = at, Size = NukeHook.Size, Cause = Cause.Nuke, Sure = true }; Requests++; } else nuke.Stock(at);
            }
            went.Clear();
        }

        // Only now is it certain where the camera stands: the game and other mods may still move it after LateUpdate.
        private void BeforePicture(Camera camera)
        {
            if (host == null || stage == null || !ReferenceEquals(camera, view)) return;
            try { if (!stage.Alive) { host.Rest(); return; } var p = host.Next(); stage.Fill(p); around.Describe(ref p.Frame, camera); host.Submit(); }
            catch (Exception e) { Quit(e); }
        }

        /// <summary>What the game shows instead of its own picture: an invisible particle system.</summary>
        private GameObject Nothing()
        {
            var o = new GameObject("ftd-explosion-realism nothing") { hideFlags = HideFlags.HideAndDontSave }; o.SetActive(false); o.transform.SetParent(transform, false);
            var p = o.AddComponent<ParticleSystem>(); var main = p.main; main.playOnAwake = false; o.GetComponent<ParticleSystemRenderer>().enabled = false; return o;
        }

        private void Keys()
        {
            if (!Input.GetKeyDown(settings.Key)) return;
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl), shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (control && shift) { settings.Quality = (Quality)(((int)settings.Quality + 1) % 4); settings.Save(); }
            else if (control) { settings.Enabled = !settings.Enabled; settings.Save(); }
            else if (shift) { overlay.enabled = !overlay.enabled; if (host != null) host.Timing = overlay.enabled; return; }
            else return;
            overlay.Flash();
        }

        /// <summary>The map is open, or there is no camera for a moment: explosions are the game's, and what we showed is gone. Memory stays, so that coming back does not stutter.</summary>
        private void Rest()
        {
            view = null; if (hook == null || !hook.Active) return;
            hook.Active = false; nuke.Active = false; Forget();
        }

        /// <summary>Hand everything back to the game.</summary>
        private void Stop()
        {
            // The hook stays ours if another mod sits on top of it, because that mod still calls it. It then passes everything through.
            if (hook != null && hook.Remove()) { hook = null; if (nothing != null) Destroy(nothing); nothing = null; }
            nuke.Active = false; Forget(); pieces.Stop(); hulls.Clear(); view = null; stage = null; if (host != null) { host.Detach(); leaving.Add((host, Time.frameCount)); host = null; }
        }

        private void Quit(Exception e) { Log.Error("stopped after an error. The game's own explosions are back.", e); stopped = "stopped, see log"; overlay.enabled = false; Stop(); }
    }
}
