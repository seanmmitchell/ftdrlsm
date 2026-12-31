using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BrilliantSkies.Boot.Instructions;
using BrilliantSkies.Core.Collections;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames.Points;
using BrilliantSkies.Effects;
using BrilliantSkies.Effects.Explosions;
using BrilliantSkies.Environments;
using BrilliantSkies.Ftd.Constructs.Modules.All.StandardExplosion;
using BrilliantSkies.Ftd.DamageModels;
using BrilliantSkies.Modding;
using UnityEngine;
using UnityEngine.LowLevel;

namespace ExplosionRealismProbe
{
    /// <summary>
    /// Development only. Sets off blasts near and inside a ship in a windowless game, and saves strips of pictures and
    /// figures. Does nothing unless FTD_EXPLOSION_PROBE names an output folder. See Probe.ps1.
    /// </summary>
    public sealed class Plugin : GamePlugin
    {
        public string name => "ExplosionRealismProbe";
        public Version version => new Version(1, 0, 0);
        public void OnSave() { }
        public void OnLoad()
        {
            string folder = Environment.GetEnvironmentVariable("FTD_EXPLOSION_PROBE");
            if (string.IsNullOrEmpty(folder)) return;
            var host = new GameObject("ExplosionRealismProbe") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host); host.AddComponent<Probe>().Folder = folder;
        }
        private static void DontDestroyOnLoad(UnityEngine.Object o) => UnityEngine.Object.DontDestroyOnLoad(o);
    }

    /// <summary>The game puts its camera back in LateUpdate. This puts it where we want it again, just before the mod looks.</summary>
    [DefaultExecutionOrder(499)] public sealed class Hold : MonoBehaviour { public Action Do; private void LateUpdate() => Do?.Invoke(); }

    [DefaultExecutionOrder(-30000)] // so that the camera stands right before the game looks at it
    public sealed partial class Probe : MonoBehaviour
    {
        public string Folder;
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly float[] Moments = { 0.03f, 0.1f, 0.3f, 0.7f, 1.5f, 3f, 6f }; // seconds after the blast. The strip starts with a picture from before it
        private const int Wide = 1600, High = 900, Columns = 4;

        private StreamWriter log; private int errors;
        private MainConstruct ship; private Component mod; private FieldInfo live;
        private RenderTexture target, half, large; private Texture2D pixel;
        private Vector3 eye, look; private Vector3d spot; private bool onShip, filming; // the camera stands at eye and looks at look, seen from the ship or from the spot
        private float hour = 10.5f, waves = 1f; private int shifts;

        private void Start()
        {
            log = new StreamWriter(Path.Combine(Folder, "probe.txt")) { AutoFlush = true };
            Application.logMessageReceived += (text, stack, type) =>
            {
                bool ours = text.Contains("ftd-explosion-realism") || stack != null && stack.Contains("FtdExplosionRealism."), bad = type == LogType.Exception || type == LogType.Error || type == LogType.Assert;
                if (!ours && !(bad && errors++ < 40)) return;
                log.WriteLine($"[{type}] {(ours || text.Length < 400 ? text : text.Substring(0, 400))}{(type == LogType.Exception ? "\n" + stack : "")}");
            };
            Camera.onPreCull += c => { if (filming && c == Eye) Aim(c); };
            BrilliantSkies.Core.Timing.GameEvents.FrameShifted += (a, b, c, d) => shifts++;
            // Batch mode never renders cameras by itself, so do it where the player normally would: after every LateUpdate.
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                string phase = loop.subSystemList[i].type.Name; if (phase != "PreLateUpdate" && phase != "PostLateUpdate") continue;
                var list = loop.subSystemList[i].subSystemList.ToList(); int at = phase == "PreLateUpdate" ? 0 : list.FindIndex(s => s.type.Name == "FinishFrameRendering");
                list.Insert(at < 0 ? list.Count : at, new PlayerLoopSystem { type = typeof(Probe), updateDelegate = phase == "PreLateUpdate" ? (PlayerLoopSystem.UpdateFunction)BeginFrame : RenderNow });
                loop.subSystemList[i].subSystemList = list.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
            gameObject.AddComponent<Hold>().Do = () => { if (filming && Eye != null) Aim(Eye); if (frozen) Time.timeScale = 0f; };
            StartCoroutine(Guard(Run()));
        }

        private bool frozen; // the pause of the game does the same, but a panel that is open here starts time again in every Update
        private static Camera Eye => Get.CamData.IsValid ? Get.CamData.Main : null;
        private void Say(string text) => log.WriteLine($"{Time.realtimeSinceStartup,6:F1}s {text}");
        private static WaitForSecondsRealtime Pause(float seconds) => new WaitForSecondsRealtime(seconds);

        /// <summary>Runs a coroutine and those inside it, so that an exception anywhere is written down and the end is always reported.</summary>
        private IEnumerator Guard(IEnumerator body)
        {
            var stack = new Stack<IEnumerator>(); stack.Push(body);
            while (stack.Count > 0)
            {
                object step = null;
                try { if (!stack.Peek().MoveNext()) { stack.Pop(); continue; } step = stack.Peek().Current; }
                catch (Exception e) { Say("PROBE FAILED " + e); break; }
                if (step is IEnumerator inner && !(step is CustomYieldInstruction)) { stack.Push(inner); continue; }
                yield return step;
            }
            Say("END");
        }

        // ---- the picture ----

        private readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch(); private List<float> timings;
        // Reading a pixel back makes the processor wait for the card, so a time covers everything from LateUpdate to the finished picture.
        private void Wait() { var old = RenderTexture.active; RenderTexture.active = large; pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); RenderTexture.active = old; }
        private void BeginFrame() { if (timings == null) return; Wait(); clock.Restart(); }

        private void RenderNow()
        {
            if (!filming || Eye == null) return;
            Aim(Eye); Eye.targetTexture = timings == null ? target : large; Eye.Render();
            if (timings != null) { Wait(); timings.Add((float)clock.Elapsed.TotalMilliseconds); }
        }

        private static BrilliantSkies.Environments.Oceans.Ocean Ocean => (BrilliantSkies.Environments.Oceans.Ocean)FtdEnvironmentManager.Instance.Ocean;
        private void Aim(Camera c)
        {
            if (onShip && ship != null && ship.myTransform != null) { var t = ship.myTransform; c.transform.position = t.TransformPoint(eye); c.transform.LookAt(t.TransformPoint(look)); }
            else if (!onShip) { var at = ToFrame(spot); c.transform.position = at + eye; c.transform.LookAt(at + look); }
            // The stock sea takes the camera's place from here, and only looks once per frame.
            var sea = Ocean.Hydrofoam; sea?.GetType().GetMethod("UpdateCamData", Any)?.Invoke(sea, null);
        }

        /// <summary>The scene has craft of its own that shoot at ours. They would wreck the ship and spoil pictures and times.</summary>
        private void Alone()
        {
            List<MainConstruct> others; lock (StaticConstructablesManager.LOCK) others = StaticConstructablesManager.Constructables.Where(c => c != null && !ReferenceEquals(c, ship)).ToList();
            foreach (var c in others) { if (sent.Add(c)) Say($"taking away {c.GetName()}"); c.DestroyCompletely(default, true); }
        }
        private readonly HashSet<MainConstruct> sent = new HashSet<MainConstruct>(); private float nextAlone;

        private void Update() { if (filming && Eye != null) Aim(Eye); if (filming && Time.unscaledTime > nextAlone) { nextAlone = Time.unscaledTime + 0.5f; Alone(); } } // the game picks its look above or under water from where the camera is now

        private void LateUpdate()
        {
            AudioListener.volume = 0f;
            if (filming && Eye != null) { Aim(Eye); FtdEnvironmentManager.Instance.TimeOfDay = hour; Ocean.WaveAmplitude.Set(waves); }
            if (filming && timings == null) Watch();
        }

        // The ship lies still, but may roll, heave and sink.
        private void FixedUpdate() { if (throttle > 0f) ship.ControlsRestricted.MakeRequest(BrilliantSkies.Common.Controls.ConstructModules.ControlType.ThrustForward, throttle); var b = ship?.MyRigidbody; if (filming && b != null) { b.linearVelocity = new Vector3(0f, b.linearVelocity.y, 0f); b.angularVelocity = new Vector3(b.angularVelocity.x, 0f, b.angularVelocity.z); } if (awash > 0f && b != null) { b.linearVelocity = b.angularVelocity = Vector3.zero; b.rotation = Quaternion.identity; var at = b.position; at.y += ToFrame(new Vector3d(0, 0.2, 0)).y - ship.myTransform.TransformPoint(new Vector3(0f, awash, 0f)).y; b.position = at; } }
        private float awash;

        // A deck as low as the waves, as on every sinking ship, and a blast in the sea beside it. The foam belongs on the water, not on the deck.
        private IEnumerator Awash()
        {
            var a = ship.AllBasicsRestricted; var low = a.GetMin(); var high = a.GetMax(); var tops = new List<Vector3i>();
            for (int z = low.z * 3 / 5; z <= high.z * 3 / 5; z++) { int y = high.y; while (y > low.y && a.GetAliveBlockViaLocalPosition(2, y, z) == null) y--; if (y > 0) tops.Add(new Vector3i(2, y, z)); }
            if (tops.Count == 0) { Say("no deck to put under water"); yield break; } var deck = tops.OrderBy(t => t.y).ElementAt(tops.Count / 4); awash = deck.y + 0.5f; Say($"deck at {deck.x} {deck.y} {deck.z} goes down to the sea");
            AtShip((Vector3)deck + new Vector3(30f, 15f, -16f), deck); yield return Pause(1.5f); yield return Film("awash-12", () => { var p = ship.myTransform.TransformPoint(new Vector3(deck.x + 9f, awash + 1f, deck.z)); Boom(12f, p); }); yield return Pause(2f); Shoot("awash-12-later"); Stats("awash"); awash = 0f;
        }

        private static Vector3 ToFrame(Vector3d p) => PlanetList.MainFrame.UniversalPositionToFramePosition(p);
        private static Vector3d ToUniverse(Vector3 p) => PlanetList.MainFrame.FramePositionToUniversalPosition(p);

        private void Grab(Texture2D into, int x, int y)
        {
            Graphics.Blit(target, half); var old = RenderTexture.active; RenderTexture.active = half;
            into.ReadPixels(new Rect(0, 0, half.width, half.height), x, y, false); RenderTexture.active = old;
        }

        private void Save(Texture2D picture, string name) { picture.Apply(false); File.WriteAllBytes(Path.Combine(Folder, name + ".jpg"), ImageConversion.EncodeToJPG(picture, 90)); Destroy(picture); }
        private void Shoot(string name) { var p = new Texture2D(half.width, half.height, TextureFormat.RGB24, false); Grab(p, 0, 0); Save(p, name); }
        /// <summary>How far two pictures differ, 0 to 255, on average and at most.</summary>
        private static string Difference(Texture2D a, Texture2D b)
        {
            var p = a.GetRawTextureData(); var q = b.GetRawTextureData(); long sum = 0; int most = 0; for (int i = 0; i < p.Length; i++) { int d = Math.Abs(p[i] - q[i]); sum += d; if (d > most) most = d; }
            return $"mean {sum / (double)p.Length:F3}, most {most}";
        }

        /// <summary>One strip: the scene before, the blast, and a picture at each of the Moments. Notes when blocks died and what the mod made of it.</summary>
        private IEnumerator Film(string name, Action bang, bool withMod = true, float slow = 1f)
        {
            SetMod(withMod); yield return Pause(0.6f); int rows = (Moments.Length + Columns) / Columns, w = half.width, h = half.height;
            var strip = new Texture2D(w * Columns, h * rows, TextureFormat.RGB24, false); strip.SetPixels32(new Color32[strip.width * strip.height]);
            Grab(strip, 0, (rows - 1) * h); Say($"--- {name}"); seen.Clear();
            int dead = Dead(), api = ApiCount(), firstDead = 0; float died = -1f, worst = 0f; var at = new List<string>(); bang(); float began = Time.time;
            for (int k = 0; k < Moments.Length; k++)
            {
                while (Time.time - began < Moments[k] * slow) { yield return null; worst = Mathf.Max(worst, Time.unscaledDeltaTime); if (died < 0f && Dead() > dead) { died = Time.time - began; firstDead = Dead() - dead; } }
                // The frame that began now is drawn after this line, so what target holds next time is this moment.
                float shown = Time.time - began; yield return null; int cell = k + 1; Grab(strip, cell % Columns * w, (rows - 1 - cell / Columns) * h); at.Add(shown.ToString("F2"));
                if (k == 2 || k == 4) Stats($"{name} at {shown:F2} s");
            }
            Save(strip, name); Say($"{name}: pictures at {string.Join(" ", at)} s, longest frame {worst * 1000f:F0} ms, blasts told to other mods {ApiCount() - api}" +
                (died >= 0f ? $", first {firstDead} dead blocks after {died * 1000f:F0} ms, {Dead() - dead} in the end" : ", no blocks died"));
        }

        // ---- the mod, looked at through its own fields ----

        private static object Pull(object o, string name) => o == null ? null : o.GetType().GetProperty(name, Any)?.GetValue(o) ?? o.GetType().GetField(name, Any)?.GetValue(o);
        private object Stage => Pull(mod, "Stage"); private object Host => Pull(mod, "Host");
        private void SetMod(bool on) { var s = Pull(mod, "Settings"); s?.GetType().GetField("Enabled", Any).SetValue(s, on); }
        private Type api; private int ApiCount() => (int)((api = api ?? mod?.GetType().Assembly.GetType("FtdExplosionRealism.Api"))?.GetField("Count").GetValue(null) ?? 0);
        private int Dead() => ship == null || ship.myTransform == null ? 0 : ship.AllBasicsRestricted.Dead.Count;

        private void Stats(string name)
        {
            object h = Host, s = Stage, t = Pull(mod, "Blasts"); if (h != null) h.GetType().GetProperty("Timing", Any).SetValue(h, true);
            Say($"{name}: {Pull(mod, "Status")} main={Pull(mod, "MainMs"):F3} render thread={Pull(mod, "RenderMs"):F3} gpu={Pull(mod, "GpuMs"):F3} ms | blasts {Pull(s, "Blasts")} clouds {Pull(s, "CloudsInUse")} lamps {Pull(s, "LampCount")} dropped {Pull(s, "Dropped")}, vents found so far {Pull(t, "VentsFound")}, seeped {Pull(t, "Seeped")} after {Pull(t, "LastSeep")}, the last after {Pull(t, "LastDelay")} | smoke from {Pull(Pull(mod, "Smoke"), "Count")} places, {Pull(Pull(mod, "Smoke"), "Vents")} vents, plumes {Pull(s, "PlumesKnown")} knots {Pull(s, "KnotsUsed")} | {Pieces()} | {Pull(h, "Timings")}");
        }

        private void SetPieces(bool on) { var s = Pull(mod, "Settings"); s?.GetType().GetField("Pieces", Any)?.SetValue(s, on); }
        private string Pieces() { var p = Pull(mod, "Pieces"); return p == null ? "no pieces" : $"pieces {Pull(p, "Status")} {Pull(p, "Count")} in {Pull(p, "Draws")} draws {Pull(p, "Ms"):F3} ms, refused {Pull(p, "Refused")}, blocks broken by Fate {string.Join(" ", (int[])Pull(p, "Broken"))}, {Pull(p, "Timings")}"; }

        // Every blast the mod is showing, written down when it appears and each time it finds other vents.
        private readonly Dictionary<int, string> seen = new Dictionary<int, string>();
        private void Watch()
        {
            var s = Stage; if (s == null) return; live = live ?? s.GetType().GetField("live", Any); if (!(live?.GetValue(s) is Array all)) return;
            foreach (var l in all)
            {
                int id = (int)(Pull(l, "Id") ?? 0); if (id == 0) continue; var b = Pull(l, "Blast"); int vents = (int)(Pull(l, "Vents") ?? 0);
                string what = $"size {Pull(b, "Size"):F1} {Pull(b, "Cause")} {Pull(b, "Medium")} {Pull(b, "Contact")} vents {vents}"; if (seen.TryGetValue(id, out var old) && old == what) continue;
                if (seen.Count < 60) Say($"  blast {id} at {Pull(l, "Age"):F3} s: {what}"); seen[id] = what;
            }
        }

        // ---- blasts ----

        private static void Boom(float size, Vector3 at) => ExplosionVisualiser.Instance.MakeExplosion(size, at, null, false);
        private Vector3 Spot(float height) { var p = ToFrame(spot); p.y = height; return p; }

        /// <summary>A real explosion with damage, as a shell that got through the armour would make it.</summary>
        private void Hit(Vector3i cell, float radius)
        {
            var at = ship.myTransform.TransformPoint(cell); var d = new ExplosionDamageDescription(ship.GunnerReward, Mathf.Pow(radius, 1f / 0.3f), radius, at, false, true) { SolidCoordLink = new SolidCoord(ship, cell) };
            ExplosionCreator.Explosion(ship, d);
        }

        /// <summary>An empty cell in the hull, shut in on all six sides, near the side the camera sees. A solid ship gives a block two behind the skin.</summary>
        private Vector3i Room()
        {
            var a = ship.AllBasicsRestricted; var low = a.GetMin(); var high = a.GetMax(); var ways = new[] { new Vector3i(1, 0, 0), new Vector3i(-1, 0, 0), new Vector3i(0, 1, 0), new Vector3i(0, -1, 0), new Vector3i(0, 0, 1), new Vector3i(0, 0, -1) };
            int midZ = (low.z + high.z) / 2; float best = float.MaxValue; var room = new Vector3i(high.x, 0, midZ); while (room.x > low.x && a.GetAliveBlockViaLocalPosition(room.x, room.y, room.z) == null) room.x--; room.x -= 2;
            for (int z = midZ - 15; z <= midZ + 15; z++) for (int y = low.y; y <= high.y; y++) for (int x = 0; x <= high.x; x++)
            {
                if (a.GetBlockViaLocalPosition(x, y, z) != null || ship.myTransform.TransformPoint(new Vector3(x, y, z)).y < 0.5f) continue; int wall = 0, side = 99;
                foreach (var d in ways) for (int i = 1; i < 14; i++) if (a.GetAliveBlockViaLocalPosition(x + d.x * i, y + d.y * i, z + d.z * i) != null) { wall++; if (d.x == 1) side = i; break; }
                float cost = Mathf.Abs(side - 2) * 4f + Mathf.Abs(z - midZ); if (wall == 6 && cost < best) { best = cost; room = new Vector3i(x, y, z); }
            }
            Say($"blast inside the ship at cell {room.x} {room.y} {room.z}, {(best < float.MaxValue ? "a closed room" : "no closed room found, so in the armour")}"); return room;
        }

        /// <summary>Metres from a cell to the last block of the ship in this direction. What is further up is the skin there.</summary>
        private int Way(Vector3i at, int x, int y, int z)
        {
            var a = ship.AllBasicsRestricted; int last = 0; for (int i = 1; i < 200; i++) if (a.GetAliveBlockViaLocalPosition(at.x + x * i, at.y + y * i, at.z + z * i) != null) last = i; return last;
        }
        private int Deep(Vector3i at) => Mathf.Min(Way(at, 0, 1, 0), Mathf.Min(Way(at, 1, 0, 0), Way(at, -1, 0, 0)));

        /// <summary>The block that makes the largest explosion when it dies, and of those the one nearest to the skin, but not in the open.</summary>
        private Block Magazine()
        {
            var alive = ship.AllBasicsRestricted.AliveAndDead.Blocks.Where(b => b != null && b.IsAlive && (int)b.item.ExtraSettings.ExplosionOnDeath > 0).ToList(); if (alive.Count == 0) return null;
            foreach (var g in alive.GroupBy(b => $"{b.GetType().Name} {b.item.ExtraSettings.ExplosionOnDeath}")) Say($"explodes when it dies: {g.Count()} {g.Key}");
            var best = alive.Where(b => Deep(b.LocalPosition) > 1).OrderByDescending(b => (int)b.item.ExtraSettings.ExplosionOnDeath).ThenBy(b => Deep(b.LocalPosition)).FirstOrDefault() ?? alive.OrderByDescending(b => (int)b.item.ExtraSettings.ExplosionOnDeath).First();
            var at = best.LocalPosition; Say($"the one that goes off: {best.GetType().Name} at {at.x} {at.y} {at.z}, metres to the last block up {Way(at, 0, 1, 0)}, right {Way(at, 1, 0, 0)}, left {Way(at, -1, 0, 0)}, ahead {Way(at, 0, 0, 1)}, back {Way(at, 0, 0, -1)}"); return best;
        }

        // ---- the programme ----

        private void Weather(float badness)
        {
            UnityEngine.Random.InitState(7); var env = FtdEnvironmentManager.Instance; // the same weather every run
            var pick = env.GetType().GetMethod("SelectWeatherBasedOnBadnessMetric", Any).Invoke(env, new object[] { badness }); env.GetType().GetMethod("ApplyNewWeather", Any).Invoke(env, new[] { pick, 0.01f });
        }

        private void AtSpot(Vector3 from, Vector3 at) { onShip = false; eye = from; look = at; }
        private void AtShip(Vector3 from, Vector3 at) { onShip = true; eye = from; look = at; }
        private void NextSpot() => spot = spot + new Vector3d(0, 0, 260); // clear air, away from the last smoke

        private IEnumerator Sunny()
        {
            var wish = BrilliantSkies.PlayerProfiles.ProfileManager.Instance.GetModule<BrilliantSkies.PlayerProfiles.MEnvironmentOptions>(); wish.IsWeatherFixed = true; wish.FixedWeather = 0.01f; Weather(0.01f); // the game goes back to the weather of the area unless the player fixes one, and this player is a throwaway
            SetMod(true); AtSpot(new Vector3(48f, 9f, -14f), new Vector3(0f, 9f, 0f)); yield return Pause(5f); Boom(2f, Spot(120f)); yield return Pause(1.5f); /* our mod reads the sun only while something goes on */ object a = Pull(mod, "around"); string Of(string name) { object v = Pull(a, name); return $"{Pull(v, "X"):F3} {Pull(v, "Y"):F3} {Pull(v, "Z"):F3}"; } Say($"sun {Of("sunLight")} from {Of("toSun")}, sky {Of("ambient")}, fog {RenderSettings.fogColor} {RenderSettings.fogDensity}");
            yield return Film("sunny-sea", () => Boom(12f, Spot(1f))); float calm = waves; waves = 3f; NextSpot(); AtSpot(new Vector3(24f, 11f, -10f), new Vector3(0f, 4f, 0f)); yield return Pause(3f); yield return Sea(); yield return Film("sunny-storm", () => Boom(12f, Spot(Water(Spot(0f)) + 1f))); waves = calm;
            NextSpot(); AtSpot(new Vector3(26f, 9f, -10f), new Vector3(0f, 8f, 0f)); yield return Film("sunny-wet", () => Boom(12f, Spot(-5f)));
            NextSpot(); AtSpot(new Vector3(33f, 32f, -12f), new Vector3(0f, 40f, 0f)); yield return Film("sunny-air", () => Boom(8f, Spot(40f)));
        }

        private static float Water(Vector3 at, BrilliantSkies.Core.Enumerations.QueryType how = BrilliantSkies.Core.Enumerations.QueryType.AsPerCamera) => BrilliantSkies.Core.UniverseRepresentation.UniMath.MainFrame.GetWaterHeightAtFramePoint(FtdEnvironmentManager.Instance.GetCurrentWaveSettings(), at, how);

        /// <summary>What the waves are like here and what it costs to ask for them. A square of heights, 1 m apart, goes into a file, three times a quarter of a second apart.</summary>
        private IEnumerator Sea()
        {
            var w = FtdEnvironmentManager.Instance.GetCurrentWaveSettings(); Say($"waves: amplitude {w.Amplitude} frequency {w.Frequency} speed {w.Speed} chop {w.Chop} smooth {w.Smooth} octaves {w.VertComplexity} opposing {w.OpposingWaves}");
            var middle = Spot(0f); var clock = System.Diagnostics.Stopwatch.StartNew(); float sum = 0f; for (int i = 0; i < 4000; i++) sum += Water(middle + new Vector3(i % 63, 0f, i % 61)); Say($"one question to the sea takes {clock.Elapsed.TotalMilliseconds / 4:F3} us (mean height {sum / 4000f:F2}), at the camera {Water(middle):F2}, in full {Water(middle, BrilliantSkies.Core.Enumerations.QueryType.Full):F2}");
            using (var to = new StreamWriter(Path.Combine(Folder, "sea.txt")))
                for (int k = 0; k < 3; k++) { middle = Spot(0f); to.WriteLine($"time {Time.time:F4}"); for (int z = -60; z <= 60; z++) to.WriteLine(string.Join(" ", Enumerable.Range(-60, 121).Select(x => Water(middle + new Vector3(x, 0f, z)).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))); yield return Pause(0.25f); }
        }

        private IEnumerator Blasts(bool quick)
        {
            void Air(float size) => AtSpot(new Vector3(size * 3.4f + 6f, 32f, -size * 1.5f), new Vector3(0f, 40f, 0f));
            Air(8f); SetMod(true); yield return Pause(3f); Stats("quiet"); yield return Film("air-08", () => Boom(8f, Spot(40f)));
            if (!quick)
            {
                yield return Film("air-08-stock", () => Boom(8f, Spot(40f)), false);
                foreach (float size in new[] { 3f, 20f }) { NextSpot(); Air(size); yield return Film($"air-{size:00}", () => Boom(size, Spot(40f))); }
            }
            NextSpot(); AtSpot(new Vector3(48f, 9f, -14f), new Vector3(0f, 9f, 0f)); yield return Film("sea-12-on", () => Boom(12f, Spot(1f)));
            if (!quick)
            {
                yield return Film("sea-12-on-stock", () => Boom(12f, Spot(1f)), false);
                NextSpot(); yield return Film("sea-12-shallow", () => Boom(12f, Spot(-5f)));
                NextSpot(); yield return Film("sea-12-deep", () => Boom(12f, Spot(-20f)));
                NextSpot(); hour = 23f; yield return Pause(1f); Air(10f); yield return Film("night-10", () => Boom(10f, Spot(40f))); hour = 10.5f;
                NextSpot(); AtSpot(new Vector3(260f, 60f, 0f), new Vector3(0f, 30f, 0f)); yield return Film("nuke", () => R_MuzzleFlashExplosion.NuclearExplosion.InstantiateACopy(Spot(15f), Quaternion.identity));
            }
            var room = Room(); var side = (Vector3)room; AtShip(side + new Vector3(34f, 9f, -12f), side); yield return Film("hull-10", () => Hit(room, 10f)); yield return Awash();
            if (quick) yield break;
            // What the hole looks like to the next blast in the same place, and the same with the game's own picture.
            yield return Film("hull-10-again", () => Hit(room, 10f)); yield return Film("hull-10-stock", () => Hit(room, 10f), false);
            var high = ship.AllBasicsRestricted.GetMax(); var deck = new Vector3i(0, high.y, room.z + 12); while (deck.y > 0 && ship.AllBasicsRestricted.GetAliveBlockViaLocalPosition(deck.x, deck.y, deck.z) == null) deck.y--;
            AtShip((Vector3)deck + new Vector3(24f, 12f, 16f), deck); yield return Film("deck-06", () => Hit(new Vector3i(deck.x, deck.y + 1, deck.z), 6f));
            var barrel = Magazine(); if (barrel == null) { Say("nothing on this ship explodes when it dies, so no cook-off"); yield break; }
            var place = (Vector3)barrel.LocalPosition; AtShip(place + new Vector3(45f, 22f, -20f), place); yield return Film("cook-off", () => barrel.ExplodeBlock(ship.GunnerReward));
        }

        private IEnumerator Checks()
        {
            AtSpot(new Vector3(40f, 34f, -12f), new Vector3(0f, 42f, 0f)); SetMod(true); yield return Pause(1f);
            // Pause, then the origin moves, in the middle of one blast.
            Boom(14f, Spot(40f)); yield return Pause(0.6f); frozen = true; for (int i = 0; i < 6; i++) yield return null;
            Texture2D Take() { var p = new Texture2D(half.width, half.height, TextureFormat.RGB24, false); Grab(p, 0, 0); return p; }
            var a = Take(); yield return Pause(1f); var b = Take(); Say($"paused, a frame lasts {Time.deltaTime} s: pictures 1 s apart differ {Difference(a, b)}"); Destroy(b);
            shifts = 0; var frame = PlanetList.MainFrame; frame.MoveFrame(new UniversalTransform(frame.Coords.UniversalPosition + new Vector3d(700, 0, 900), frame.Coords.UniversalRotation)); yield return null; yield return null; yield return null;
            b = Take(); Say($"origin moved ({shifts} shifts): pictures before and after differ {Difference(a, b)}"); Save(a, "shift-0-before"); Save(b, "shift-1-after");
            frozen = false; Time.timeScale = 1f; yield return Pause(0.5f); Say($"running again: a frame lasts {Time.deltaTime} s"); Shoot("shift-2-later"); Stats("after pause and shift");

            // Off and on again in the middle of a blast: the game's own picture must come back, then ours.
            Boom(14f, Spot(40f)); yield return Pause(0.5f); SetMod(false); yield return null; yield return null; Shoot("toggle-0-off"); Boom(10f, Spot(40f)); yield return Pause(0.3f); Shoot("toggle-1-stock"); Say($"off: {Pull(mod, "Status")}, visualiser {ExplosionVisualiser.Instance.GetType().FullName}");
            SetMod(true); yield return Pause(0.6f); Boom(14f, Spot(40f)); yield return Pause(0.5f); Shoot("toggle-2-on"); Say($"on: {Pull(mod, "Status")}, visualiser {ExplosionVisualiser.Instance.GetType().FullName}");

            // Every quality, changed while a blast is showing, by the way the key does it.
            var settings = Pull(mod, "Settings"); var quality = settings.GetType().GetField("Quality", Any); var stop = mod.GetType().GetMethod("Stop", Any, null, Type.EmptyTypes, null);
            foreach (var q in Enum.GetValues(quality.FieldType))
            {
                NextSpot(); Boom(14f, Spot(40f)); yield return Pause(0.4f); quality.SetValue(settings, q);
                if (stop != null) stop.Invoke(mod, null); else { SetMod(false); yield return null; yield return null; SetMod(true); }
                yield return Pause(0.4f); Stats("start"); Boom(14f, Spot(40f)); yield return Pause(1.2f); Shoot($"quality-{q}"); Stats($"quality {q}");
            }

            // The camera in the smoke, then more blasts than the game lets through.
            NextSpot(); AtSpot(new Vector3(0f, 44f, -4f), new Vector3(0f, 44f, 20f)); yield return null; Boom(14f, Spot(40f)); yield return Pause(1.5f); Shoot("in-smoke"); Stats("camera in smoke");
            NextSpot(); AtSpot(new Vector3(70f, 45f, -70f), new Vector3(0f, 25f, 0f)); yield return Pause(0.3f); UnityEngine.Random.InitState(3); int told = ApiCount(), asked = 0; float from = Time.time, worst = 0f;
            for (; Time.time - from < 6f; asked++) { Boom(UnityEngine.Random.Range(2f, 12f), Spot(0f) + new Vector3(UnityEngine.Random.Range(-40f, 40f), UnityEngine.Random.Range(0f, 40f), UnityEngine.Random.Range(-40f, 40f))); yield return null; worst = Mathf.Max(worst, Time.unscaledDeltaTime); }
            Shoot("fight"); Stats("fight"); float took = Time.time - from; Say($"fight: asked for {asked / took:F1} blasts per second, told {(ApiCount() - told) / took:F1} per second, longest frame {worst * 1000f:F0} ms");
            yield return Pause(12f); Stats("12 s after the fight");
        }

        /// <summary>The same fire with the mod on and off, in turns, because the speed of the card drifts. First with nothing going on: that must cost nothing.</summary>
        private IEnumerator Times()
        {
            FullSize();
            AtSpot(new Vector3(70f, 30f, -40f), new Vector3(0f, 22f, 0f));
            foreach (var (name, every, size, turns) in new[] { ("nothing going on", 0f, 0f, 2), ("one 12 m blast", 99f, 12f, 3), ("a fight, 5 blasts a second", 0.2f, 6f, 2), ("a heavy fight, 5 blasts of 14 m a second", 0.2f, 14f, 2) })
                for (int i = 0; i < turns * 2; i++)
                {
                    bool on = i % 2 == 0; SetMod(on); yield return Pause(0.8f); if (on) Stats("start"); NextSpot(); UnityEngine.Random.InitState(5); yield return Pause(0.2f);
                    var list = timings = new List<float>(); float from = Time.realtimeSinceStartup, next = 0f;
                    for (float t = 0f; t < 3f; t = Time.realtimeSinceStartup - from) { if (every > 0f && t >= next) { next += every; Boom(size, Spot(12f) + UnityEngine.Random.insideUnitSphere * (every < 9f ? 25f : 0f)); } yield return null; }
                    timings = null; Tell($"{name}, mod {(on ? "on " : "off")}", list); if (on) Stats(name);
                }
            // Hits all over the ship: vents, broken pieces and smoke at the same time.
            var a = ship.AllBasicsRestricted; var low = a.GetMin(); var high = a.GetMax(); AtShip(new Vector3(high.x + 55f, 30f, (low.z + high.z) / 2 - 40f), new Vector3(0f, 6f, (low.z + high.z) / 2));
            for (int i = 0; i < 4; i++)
            {
                bool on = i % 2 == 0; yield return Mend(); SetMod(on); yield return Pause(1f); if (on) Stats("start"); UnityEngine.Random.InitState(5);
                var list = timings = new List<float>(); float from = Time.realtimeSinceStartup, next = 0f;
                for (float t = 0f; t < 4f; t = Time.realtimeSinceStartup - from)
                {
                    if (t >= next) { next += 0.4f; int x = UnityEngine.Random.Range(low.x / 2, high.x / 2 + 1), z = UnityEngine.Random.Range(low.z * 3 / 4, high.z * 3 / 4), y = high.y; while (y > low.y && a.GetAliveBlockViaLocalPosition(x, y, z) == null) y--; Hit(new Vector3i(x, y, z), 6f); }
                    yield return null;
                }
                timings = null; Tell($"hits on the ship, mod {(on ? "on " : "off")}", list); if (on) Stats("hits on the ship");
            }
            // As many blocks as possible at once: the most that pieces can cost.
            for (int i = 0; i < 4; i++)
            {
                bool on = i % 2 == 0; yield return Mend(); SetMod(on); yield return Pause(1f); var skin = new List<Block>();
                for (int z = high.z * 3 / 4; z > low.z * 3 / 4 && skin.Count < 90; z--) for (int y = 1; y <= 6 && skin.Count < 90; y++) { var b = FromSide(new Vector3i(0, y, z)); if (b != null && !skin.Contains(b)) skin.Add(b); }
                var list = timings = new List<float>(); float from = Time.realtimeSinceStartup; int done = 0; bool told = false;
                for (float t = 0f; t < 4f; t = Time.realtimeSinceStartup - from) { for (int k = 0; k < 6 && done < skin.Count; k++) { var b = skin[done++]; if (b.IsAlive) Strike(b); } if (!told && t > 1.2f) { told = true; if (on) Stats("90 blocks at once, 1 s later"); } yield return null; }
                timings = null; Tell($"90 blocks at once, mod {(on ? "on " : "off")}", list); if (on) Stats("90 blocks at once");
            }
        }

        private void FullSize() { large = new RenderTexture(2560, 1440, 24, RenderTextureFormat.ARGB32); large.Create(); pixel = new Texture2D(1, 1, TextureFormat.RGB24, false); Application.targetFrameRate = -1; } // below full load the card lowers its clock

        private void Tell(string what, List<float> list)
        {
            list.RemoveRange(0, Math.Min(5, list.Count)); if (list.Count == 0) { Say("no picture was timed"); return; } list.Sort();
            Say($"{what}: {list.Count} pictures at 2560x1440, median {list[list.Count / 2]:F2} ms, 95 of 100 below {list[(int)(list.Count * 0.95f)]:F2} ms, longest {list[list.Count - 1]:F2} ms");
        }

        // ---- pieces of killed blocks ----

        /// <summary>All blocks back, so that every scene starts from the same ship.</summary>
        private IEnumerator Mend() { yield return Pause(1f); ship.InteractionRestricted.RepairAll(); yield return Pause(1.5f); Say($"repaired: {ship.AllBasicsRestricted.GetNumberAliveBlocks()} blocks alive, {Dead()} dead"); }

        /// <summary>Damage as from a solid shell, enough for any block.</summary>
        private void Strike(Block b) => b.ApplyDamage(new KineticDamageDescription(ship.GunnerReward, 1e6f, 100f, true, false, false));

        /// <summary>The end of a fire: its last damage, with the mark a fire leaves on what it burns.</summary>
        private void Scorch(Block b) { b.LastFireIteration = 1; b.ApplyDamage(new FireDamageDescription(ship.GunnerReward, 1e7f, 1e7f)); }

        /// <summary>Whether this cell lies open to the sky and to the side of the camera, so that the picture shows what happens there.</summary>
        private bool Seen(Vector3i at)
        {
            var a = ship.AllBasicsRestricted; var high = a.GetMax(); bool up = true, side = true;
            for (int y = at.y + 1; y <= high.y && up; y++) up = a.GetAliveBlockViaLocalPosition(at.x, y, at.z) == null;
            for (int x = at.x + 1; x <= high.x && side; x++) side = a.GetAliveBlockViaLocalPosition(x, at.y, at.z) == null; return up && side;
        }

        /// <summary>The place with the most plain blocks of a material close together that the camera sees, well above the water.</summary>
        private List<Block> Patch(Guid material, int most)
        {
            var open = ship.AllBasicsRestricted.AliveAndDead.Blocks.Where(x => x != null && x.IsAlive && x.item?.MaterialReference?.Reference?.Guid == material && ship.myTransform.TransformPoint(x.LocalPosition).y > 3f && Seen(x.LocalPosition)).ToList(); List<Block> best = new List<Block>();
            foreach (var b in open) { var near = open.Where(o => (o.LocalPosition - b.LocalPosition).ToVector3().sqrMagnitude < 7f).ToList(); if (near.Count > best.Count) best = near; }
            return best.Take(most).ToList();
        }

        private Block FromSide(Vector3i at) { var a = ship.AllBasicsRestricted; for (int x = a.GetMax().x; x >= a.GetMin().x; x--) { var b = a.GetAliveBlockViaLocalPosition(x, at.y, at.z); if (b != null) return b; } return null; }

        /// <summary>The highest block of wood, or of alloy if there is none, well above the water.</summary>
        private Block Fuel()
        {
            foreach (var (name, id) in new[] { ("wood", new Guid("76ce8df4-c475-4311-9701-947f1d5e88ae")), ("alloy", new Guid("1964fbbf-bdc4-419f-b6cf-a9788086e8d6")) })
            {
                var b = ship.AllBasicsRestricted.AliveAndDead.Blocks.Where(x => x != null && x.IsAlive && x.item?.MaterialReference?.Reference?.Guid == id && ship.myTransform.TransformPoint(x.LocalPosition).y > 2f).OrderByDescending(x => x.LocalPosition.y).FirstOrDefault();
                if (b != null) { Say($"fire on {name}: {b.item.ComponentId.Name} at {b.LocalPosition.x} {b.LocalPosition.y} {b.LocalPosition.z}"); return b; }
            }
            return null;
        }

        /// <summary>
        /// A real fire, left alone. Nobody knows when a block gives way, so the pictures wait for it: before, then 0.1, 0.4 and 1 s after a death, twice, and the end.
        /// Says something every 10 s, because Probe.ps1 ends a run that is silent for 25 s.
        /// </summary>
        private IEnumerator Burn(string name, Block at, float most)
        {
            yield return Pause(0.6f); int w = half.width, h = half.height, cell = 0, before = Dead(); var strip = new Texture2D(w * Columns, h * 2, TextureFormat.RGB24, false); strip.SetPixels32(new Color32[strip.width * strip.height]);
            void Next() { Grab(strip, cell % Columns * w, (1 - cell / Columns) * h); cell++; }
            Next(); Say($"--- {name}"); float began = Time.time, told = 0f; int id = ship.FireRestricted.CreateFire(ship.GunnerReward, ship, at.LocalPosition, 10000f, 10f, 0f); Say($"fire {id}");
            while (Time.time - began < most && cell < 7)
            {
                int dead = Dead(); while (Dead() <= dead && Time.time - began < most) { yield return null; if (Time.time - began - told > 10f) { told = Time.time - began; Stats($"{name} at {told:F0} s, {Dead() - before} dead"); } }
                if (Dead() <= dead) break; float died = Time.time; Say($"{name}: {Dead() - dead} died at {died - began:F1} s");
                foreach (float later in new[] { 0.1f, 0.4f, 1f }) { while (Time.time - died < later) yield return null; yield return null; Next(); }
                Stats(name); yield return Pause(3f);
            }
            if (cell < 8) Next(); Save(strip, name); Say($"{name}: {Dead() - before} dead after {Time.time - began:F0} s");
        }

        /// <summary>Ammunition that dies as in battle, not told to explode. With our pictures and with those of the game.</summary>
        private IEnumerator CookOff()
        {
            var barrel = Magazine();
            if (barrel == null) Say("nothing on this ship explodes when it dies, so no cook-off");
            else { var p = (Vector3)barrel.LocalPosition; AtShip(p + new Vector3(26f, 13f, -12f), p); AtShip(p + new Vector3(34f, 20f, -16f), p + new Vector3(0f, 5f, 0f)); yield return Film("pieces-cook-off", () => Strike(barrel)); Stats("cook-off"); yield return Mend(); yield return Film("pieces-cook-off-stock", () => Strike(barrel), false); SetMod(true); yield return Mend(); } // killed as in battle, not told to explode
        }

        private IEnumerator PieceScenes()
        {
            var room = Room(); var side = (Vector3)room; SetPieces(true); AtShip(side + new Vector3(17f, 5f, -7f), side); // close, on the side where it opens
            yield return Film("pieces-blown", () => Hit(room, 10f)); yield return Mend(); SetPieces(false); yield return Film("pieces-blown-stock-debris", () => Hit(room, 10f)); SetPieces(true); yield return Mend();

            var plates = Patch(new Guid("db8a891d-1ab0-4665-b643-0ab458289332"), 4); if (plates.Count == 0) plates = Patch(new Guid("1964fbbf-bdc4-419f-b6cf-a9788086e8d6"), 4); if (plates.Count > 0) Say($"shot at: {plates.Count} blocks around {plates[0].LocalPosition.x} {plates[0].LocalPosition.y} {plates[0].LocalPosition.z}");
            if (plates.Count == 0) Say("no plate to shoot at");
            else { var p = (Vector3)plates[0].LocalPosition; AtShip(p + new Vector3(9f, 3f, -5f), p); yield return Film("pieces-shell", () => { foreach (var b in plates) Strike(b); }); yield return Mend(); }

            yield return CookOff();

            var fuel = Fuel();
            if (fuel == null) Say("neither wood nor alloy above the water, so no fire");
            else { var p = (Vector3)fuel.LocalPosition; AtShip(p + new Vector3(10f, 4f, -6f), p); SetMod(true); yield return Burn("pieces-burned", fuel, 60f); yield return Mend(); }

            // The same end for a whole patch of wood in view: what burns the game's fires do to blocks, at once, so that the crumbling itself is seen.
            var wood = Patch(new Guid("76ce8df4-c475-4311-9701-947f1d5e88ae"), 10);
            if (wood.Count == 0) Say("no wood in view, so nothing to burn at once");
            else { var p = (Vector3)wood[0].LocalPosition; Say($"burning {wood.Count} blocks of wood around {p.x} {p.y} {p.z}"); AtShip(p + new Vector3(8f, 3.5f, -5f), p); yield return Film("pieces-crumble", () => { foreach (var b in wood) Scorch(b); }); Stats("crumble"); yield return Mend(); }

            // The same four hits with and without pieces, in turns, each on a whole ship.
            FullSize(); AtShip(side + new Vector3(26f, 8f, -10f), side);
            for (int i = 0; i < 6; i++)
            {
                bool on = i % 2 == 0; SetPieces(on); yield return Mend(); var list = timings = new List<float>(); float from = Time.realtimeSinceStartup; int hits = 0;
                for (float t = 0f; t < 5f; t = Time.realtimeSinceStartup - from) { if (hits < 4 && t >= hits * 0.8f) Hit(new Vector3i(room.x, room.y, room.z - 6 + 4 * hits++), 8f); yield return null; }
                timings = null; Tell($"four hits, pieces {(on ? "on " : "off")}", list); Stats("four hits");
            }
            SetPieces(true); yield return Pause(10f); Stats("10 s later"); yield return Pause(10f); Stats("20 s later"); // most must be gone
        }

        // ---- smoke: motors of missiles, jets, engines ----

        private static string Curve(ParticleSystem.MinMaxCurve c) => c.mode == ParticleSystemCurveMode.Constant ? c.constant.ToString("0.###") : c.mode == ParticleSystemCurveMode.TwoConstants ? $"{c.constantMin:0.###}..{c.constantMax:0.###}" : $"{c.mode} x{c.curveMultiplier:0.###} [{string.Join(" ", new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }.Select(t => c.Evaluate(t, 0.5f).ToString("0.##")))}]";
        private static string Hue(ParticleSystem.MinMaxGradient g) { string One(Color c) => $"({c.r:0.##} {c.g:0.##} {c.b:0.##} {c.a:0.##})"; return g.mode == ParticleSystemGradientMode.Color ? One(g.color) : $"{g.mode} " + string.Join(" ", new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }.Select(t => One(g.Evaluate(t, 0.5f)))); }

        private void Describe(string name, Transform top)
        {
            foreach (var s in top.GetComponentsInChildren<ParticleSystem>(true))
            {
                var m = s.main; var e = s.emission; var r = s.GetComponent<ParticleSystemRenderer>(); string path = s.name; for (var t = s.transform; t != top && t.parent != null; t = t.parent) path = t.parent.name + "/" + path;
                Say($"{name}: {path} on={s.gameObject.activeInHierarchy} playing={s.isPlaying} count={s.particleCount}/{m.maxParticles} emits={e.enabled} rate={Curve(e.rateOverTime)} byWay={Curve(e.rateOverDistance)} size={Curve(m.startSize)} life={Curve(m.startLifetime)} speed={Curve(m.startSpeed)} gravity={Curve(m.gravityModifier)} colour={Hue(m.startColor)} space={m.simulationSpace} scaling={m.scalingMode} scale={s.transform.lossyScale.x:0.##}" +
                    (s.sizeOverLifetime.enabled ? $" grows={Curve(s.sizeOverLifetime.size)}" : "") + (s.colorOverLifetime.enabled ? $" fades={Hue(s.colorOverLifetime.color)}" : "") + (s.inheritVelocity.enabled ? $" inherits={Curve(s.inheritVelocity.curve)}" : "") + (s.limitVelocityOverLifetime.enabled ? $" drag={Curve(s.limitVelocityOverLifetime.drag)} limit={Curve(s.limitVelocityOverLifetime.limit)}" : "") + (s.shape.enabled ? $" shape={s.shape.shapeType} r={s.shape.radius:0.##} angle={s.shape.angle:0.#}" : "") +
                    (r != null ? $" drawn={r.enabled} {r.renderMode} {(r.sharedMaterial == null ? "nothing" : r.sharedMaterial.name + " " + r.sharedMaterial.shader.name)}" : "") + $" forward=({s.transform.forward.x:0.#} {s.transform.forward.y:0.#} {s.transform.forward.z:0.#})");
            }
            foreach (var t in top.GetComponentsInChildren<TrailRenderer>(true)) Say($"{name}: trail {t.transform.parent?.name}/{t.name} drawn={t.enabled} time={t.time:0.##} width={t.widthMultiplier:0.##}*{t.startWidth:0.##}..{t.endWidth:0.##} points={t.positionCount} colour={t.startColor} {(t.sharedMaterial == null ? "nothing" : t.sharedMaterial.name + " " + t.sharedMaterial.shader.name)}");
        }

        private static ObjectStorage<BrilliantSkies.Ftd.Missiles.Missile> Flying => global::Objects.Instance.Missiles; private float throttle;
        // Every tube full, as the game's own refill in the designer does it.
        private List<LaunchpadAbstract> Pads() => ship.iBlockTypeStorage.MissileLaunchPadStore.Blocks.Where(b => b.IsAlive).ToList();
        private void Refill() { foreach (var p in Pads()) foreach (var t in p.MissileTubes) t.InstantReload(); }
        private void Salvo()
        {
            Refill(); int all = 0, fired = 0; foreach (var w in ship.MainWeaponsRestricted.GetAllWeapons()) if (w is MissileControl && w.IsAlive) { all++; var f = new FiredMunitionReturn { ForceFire = true }; f.Setup(0, ship.GunnerReward); w.Fire(f); if (f.GetFiredAny()) fired++; }
            Say($"salvo: {fired} of {all} missile controllers fired, {Flying.Objects.Count} missiles fly"); if (salvo.Count > 0) StartCoroutine(Ripple());
        }

        // A controller fires one tube and waits. These go off one after another, whatever it thinks.
        private readonly List<LaunchpadAbstract> salvo = new List<LaunchpadAbstract>();
        private IEnumerator Ripple()
        {
            int gone = 0; var why = new Dictionary<CantFireReason, int>();
            foreach (var p in salvo.Take(14)) foreach (var t in p.MissileTubes.Take(1)) { var f = new ManualFiredMunitionReturn { ForceFire = true }; f.Setup(0, ship.GunnerReward); if (t.TryFiring(f, ship.GunnerReward)) gone++; else foreach (var r in f.GetAllErrorCodes(out _)) { why.TryGetValue(r, out int n); why[r] = n + 1; } float until = Time.time + 0.11f; while (Time.time < until) yield return null; }
            Say($"ripple: {gone} of {Mathf.Min(14, salvo.Count)} tubes fired{string.Concat(why.Select(w => $", {w.Value} x {w.Key}"))}, {Flying.Objects.Count} missiles fly");
        }

        private IEnumerator Smoke()
        {
            foreach (var kind in new[] { typeof(BrilliantSkies.Effects.R_Effects), typeof(BrilliantSkies.Effects.Regulation.ReusableParticleSystems).Assembly.GetTypes().FirstOrDefault(t => t.Name == "R_Missiles"), typeof(MainConstruct).Assembly.GetTypes().FirstOrDefault(t => t.Name == "R_Missiles"), typeof(MainConstruct).Assembly.GetTypes().FirstOrDefault(t => t.Name == "R_Particles"), typeof(BrilliantSkies.Effects.R_Effects).Assembly.GetTypes().FirstOrDefault(t => t.Name == "R_Particles") }.Where(t => t != null).Distinct())
                foreach (var f in kind.GetFields(Any).Where(f => f.IsStatic && new[] { "AdvancedMissileThruster", "AdvancedJetEffect", "AdvancedCustomJetEffect", "FuelEngineSmoke", "SteamVenting", "GenSmoke", "SteamSmoke" }.Contains(f.Name)))
                {
                    GameObject made = null; try { var how = f.FieldType.GetMethod("InstantiateACopy", Type.EmptyTypes); var o = how?.Invoke(f.GetValue(null), null); made = o as GameObject ?? (o as Component)?.gameObject; } catch (Exception e) { Say($"{f.Name}: {e.GetBaseException().Message}"); }
                    if (made == null) { Say($"{f.Name}: could not be made ({f.FieldType.Name})"); continue; } Describe(f.Name, made.transform); Destroy(made);
                }
            var size = ship.AllBasicsRestricted.GetSizeOfUsedSpace(); float far = Mathf.Max(size.x, Mathf.Max(size.y, size.z)); throttle = 1f; AtShip(new Vector3(far * 0.75f + 6f, far * 0.12f, -far * 0.75f - 6f), new Vector3(0f, 0f, -far * 0.1f)); yield return Pause(4f);
            Salvo(); yield return Pause(1.2f); int told = 0;
            var list = (IEnumerable)Pull(BrilliantSkies.Effects.Regulation.ProcessorLoadingParticleSystemManager.Instance, "_particles"); var kinds = new Dictionary<string, int>();
            foreach (var w in list) { var s = (ParticleSystem)w.GetType().GetMethod("GetSystem").Invoke(w, null); if (s == null) continue; string full = s.name; for (var t = s.transform.parent; t != null; t = t.parent) full = t.name + "/" + full; string key = s.name + " of " + s.transform.root.name; kinds.TryGetValue(key, out int n); kinds[key] = n + 1; if (n == 0 && told++ < 40) Describe("live " + full, s.transform); }
            foreach (var k in kinds) Say($"live: {k.Value} x {k.Key}"); foreach (var m in Flying.Objects.Take(1)) Describe("a missile", m.transform);
            yield return Pause(2f);
            SetMod(true); yield return Pause(6f); Shoot("engines-ours"); Stats("engines"); Say($"engines near by: {Engines()}");
            var (was, saw) = (eye, look); AtShip(new Vector3(0f, 900f, -7500f), Vector3.zero); yield return Pause(6f); Say($"engines from 7.5 km, where they are the game's: {Engines()}"); AtShip(was, saw); yield return Pause(6f); Say($"near by again: {Engines()}"); SetMod(false); yield return Pause(4f); Shoot("engines-stock"); // the same view
            var pads = Pads(); var first = pads.Count == 0 ? Vector3.zero : (Vector3)pads[0].LocalPosition; var near = pads.Where(p => ((Vector3)p.LocalPosition - first).magnitude < 25f).ToList(); // the launchers around the first one, seen from close by
            salvo.AddRange(near); if (near.Count > 0) { var c = Vector3.zero; foreach (var p in near) c += (Vector3)p.LocalPosition / near.Count; Say($"{pads.Count} launchers, {near.Count} around {c}"); AtShip(c + new Vector3(38f, 24f, -30f), c + new Vector3(0f, 10f, 4f)); }
            else AtShip(new Vector3(far * 2f + 20f, far * 0.5f + 6f, -far * 1.2f - 10f), new Vector3(0f, far * 0.5f + 6f, far * 0.3f));
            yield return Film("smoke-stock", Salvo, false); SetMod(true); yield return Pause(8f); yield return Film("smoke-ours", Salvo); Stats("smoke"); yield return Pause(4f); yield return SmokeChecks();
            FullSize();
            for (int i = 0; i < 6; i++)
            {
                bool on = i % 2 == 0; SetMod(on); yield return Pause(on ? 5f : 1f); Salvo(); yield return Pause(1.8f); if (on) Stats("start"); // by now motors burn and plumes hang
                var times = timings = new List<float>(); float from = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - from < 3f) yield return null;
                timings = null; Tell($"smoke of engines and a salvo, mod {(on ? "on " : "off")}", times); if (on) Stats("smoke of engines and a salvo");
            }
            SetMod(true); throttle = 0f; yield return Pause(6f); Stats("engines off");
        }

        // ---- fires on a ship ----

        private string Fires() { var f = Pull(mod, "Fires"); var s = Stage; return $"fires: {Pull(f, "Craft")} craft, {Pull(f, "Cells")} blocks, {Pull(s, "FiresShown")} of {Pull(s, "FiresKnown")} shown, {Hidden()} of the game's hidden"; }

        /// <summary>Real fires on places that the camera sees, around one of them. The game's flames and ours in the same view, then all that has to hold while it burns.</summary>
        private IEnumerator Fire()
        {
            Texture2D Take() { var q = new Texture2D(half.width, half.height, TextureFormat.RGB24, false); Grab(q, 0, 0); return q; }
            var wood = Patch(new Guid("76ce8df4-c475-4311-9701-947f1d5e88ae"), 10); var middle = wood.Count > 0 ? wood[0] : Fuel(); if (middle == null) { Say("nothing here burns"); yield break; } var p = (Vector3)middle.LocalPosition; var spots = new List<Block> { middle };
            foreach (var b in ship.AllBasicsRestricted.AliveAndDead.Blocks.Where(b => b != null && b.IsAlive && ((Vector3)b.LocalPosition - p).magnitude < 22f && ship.myTransform.TransformPoint(b.LocalPosition).y > 2f && Seen(b.LocalPosition)).OrderBy(b => ((Vector3)b.LocalPosition - p).sqrMagnitude)) if (spots.Count < 7 && spots.All(o => (o.LocalPosition - b.LocalPosition).ToVector3().magnitude > 5f)) spots.Add(b);
            AtShip(p + new Vector3(24f, 11f, -16f), p + new Vector3(0f, 3f, 0f)); SetMod(false); yield return Pause(0.5f); Shoot("fire-before"); foreach (var b in spots) ship.FireRestricted.CreateFire(ship.GunnerReward, ship, b.LocalPosition, 60000f, 10f, 0f); Say($"{spots.Count} fires around {p.x} {p.y} {p.z}"); yield return Pause(7f);
            foreach (var r in Resources.FindObjectsOfTypeAll<ParticleSystem>().Where(s => s.gameObject.activeInHierarchy && s.name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0).Take(2)) Describe("the game's fire", r.transform);
            yield return Film("fire-stock", () => { }, false); Say(Fires()); SetMod(true); yield return Pause(4f); Say(Fires()); yield return Film("fire-ours", () => { }); Say(Fires()); Stats("fire");
            AtShip(p + new Vector3(9f, 4f, -7f), p + new Vector3(0f, 1.5f, 0f)); yield return Pause(1f); Shoot("fire-close-ours"); SetMod(false); yield return Pause(0.5f); Shoot("fire-close-stock"); SetMod(true); yield return Pause(3f);
            frozen = true; for (int i = 0; i < 6; i++) yield return null; var a = Take(); yield return Pause(1f); var c = Take(); Say($"fire paused: pictures 1 s apart differ {Difference(a, c)}"); Destroy(c);
            shifts = 0; var frame = PlanetList.MainFrame; frame.MoveFrame(new UniversalTransform(frame.Coords.UniversalPosition + new Vector3d(700, 0, 900), frame.Coords.UniversalRotation)); yield return null; yield return null; yield return null; c = Take(); Say($"fire, origin moved ({shifts} shifts): differ {Difference(a, c)}"); Save(a, "fire-shift-0"); Save(c, "fire-shift-1"); frozen = false; Time.timeScale = 1f; yield return Pause(1f);
            var settings = Pull(mod, "Settings"); var fires = settings.GetType().GetField("Fires", Any); fires.SetValue(settings, false); yield return null; yield return null; Say($"switched off in the settings: {Fires()}"); fires.SetValue(settings, true); yield return Pause(1f); Say($"and on again: {Fires()}"); SetMod(false); yield return null; yield return null; Say($"mod off: {Fires()}"); SetMod(true); yield return Pause(2f); Say($"mod on: {Fires()}");
            var room = Room(); var side = (Vector3)room; AtShip(side + new Vector3(34f, 9f, -12f), side); yield return Pause(1f); yield return Film("fire-breach", () => Hit(room, 10f)); Say(Fires()); // the blast must still come out through the hole, fires or not
            FullSize(); AtShip(p + new Vector3(24f, 11f, -16f), p + new Vector3(0f, 3f, 0f));
            for (int i = 0; i < 9; i++) // with all, without our lamps, without the mod
            {
                bool on = i % 3 < 2; SetMod(on); yield return Pause(i % 3 == 0 ? 3f : 1f); foreach (var l in Resources.FindObjectsOfTypeAll<Light>()) if (l.name == "ftd-explosion-realism light") l.cullingMask = i % 3 == 1 ? 0 : -1; if (on) Stats("start"); var times = timings = new List<float>(); float from = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - from < 3f) yield return null;
                timings = null; Tell($"burning ship, {(i % 3 == 0 ? "mod on" : on ? "no lamps" : "mod off")}", times); if (on) { Stats("burning ship"); Say(Fires()); }
            }
            SetMod(true);
        }

        // How many of the game's particle systems and ribbons are hidden now. Without the mod it must be none.
        private static int Hidden() { int n = 0; foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>()) if ((r is ParticleSystemRenderer || r is TrailRenderer) && r.forceRenderingOff) n++; return n; }

        /// <summary>The two systems that all engines and all steam vents share. Those of our vents are shrunk, the others have their full size and must be drawn.</summary>
        private static string Engines() { string s = ""; foreach (var p in Resources.FindObjectsOfTypeAll<ParticleSystem>()) { if (!p.gameObject.activeInHierarchy || !p.name.StartsWith("FuelEngineSmoke") && !p.name.StartsWith("SteamVenting")) continue; var all = new ParticleSystem.Particle[Mathf.Max(p.particleCount, 1)]; int n = p.GetParticles(all); s += $"{p.name} {n} particles, {all.Take(n).Count(q => q.startSize > 1e-3f)} at full size, drawn={!p.GetComponent<Renderer>().forceRenderingOff}  "; } return s.Length > 0 ? s : "none"; }

        // The game's smoke must come back whenever ours goes, and ours must stand still in a pause and stay in place when the origin moves.
        private IEnumerator SmokeChecks()
        {
            Texture2D Take() { var p = new Texture2D(half.width, half.height, TextureFormat.RGB24, false); Grab(p, 0, 0); return p; }
            var settings = Pull(mod, "Settings"); var smoke = settings.GetType().GetField("Smoke", Any); Say($"smoke on: {Hidden()} of the game's hidden");
            frozen = true; for (int i = 0; i < 6; i++) yield return null; var a = Take(); yield return Pause(1f); var b = Take(); Say($"smoke paused: pictures 1 s apart differ {Difference(a, b)}"); Destroy(b);
            shifts = 0; var frame = PlanetList.MainFrame; frame.MoveFrame(new UniversalTransform(frame.Coords.UniversalPosition + new Vector3d(700, 0, 900), frame.Coords.UniversalRotation)); yield return null; yield return null; yield return null;
            b = Take(); Say($"smoke, origin moved ({shifts} shifts): pictures before and after differ {Difference(a, b)}"); Save(a, "smoke-shift-0"); Save(b, "smoke-shift-1"); frozen = false; Time.timeScale = 1f; yield return Pause(1.5f); Shoot("smoke-shift-2-later"); Stats("smoke after the shift");
            smoke.SetValue(settings, false); yield return null; yield return null; Say($"smoke switched off in the settings: {Hidden()} hidden, {Engines()}"); yield return Pause(1.5f); Shoot("smoke-switch-off"); smoke.SetValue(settings, true); yield return Pause(1f); Say($"and on again: {Hidden()} hidden"); Stats("smoke on again");
            SetMod(false); yield return null; yield return null; Say($"mod off: {Hidden()} hidden"); SetMod(true); yield return Pause(1.5f); Say($"mod on: {Hidden()} hidden"); Stats("mod on again");
        }

        private bool Built() { try { return ship.AllBasicsRestricted.GetSizeOfUsedSpace().z > 0f; } catch (NullReferenceException) { return false; } }

        private IEnumerator Run()
        {
            Say($"device {SystemInfo.graphicsDeviceType} {SystemInfo.graphicsDeviceName}, {SystemInfo.renderingThreadingMode}");
            bool asked = false; float menuAt = 0f;
            for (int tries = 0; ship == null; tries++)
            {
                yield return Pause(0.5f); if (tries % 10 == 9) Say($"waiting: environment={FtdEnvironmentManager.Exists} camera={Eye != null}");
                PressPlay();
                // Leave the main menu first: it fights demo battles that would share the scene.
                if (!FtdEnvironmentManager.Exists || Eye == null) continue;
                if (menuAt == 0f) menuAt = Time.realtimeSinceStartup;
                float waited = Time.realtimeSinceStartup - menuAt;
                if (!asked && waited > 1.5f) { asked = true; Say("going to the designer"); BrilliantSkies.FromTheDepths.Game.AutoBattle.EndBattle(); new BootInstruction_GoToDesigner().Run(null); continue; }
                if (waited > 22f) { Say("the designer never became ready"); yield break; }
                if (!asked || waited < 3.5f || ModeChanger.Instance.IsChanging) continue;
                yield return Pause(1f); ship = Load(); if (ship == null) { Say("the ship did not load"); yield break; }
                yield return Pause(2f);
            }
            for (int i = 0; i < 100 && !Built(); i++) // the blocks arrive some frames after the ship
            {
                yield return Pause(0.25f); if (i % 24 != 23) continue;
                // On a busy machine the designer can clear a ship that came too early. One that is only slow must not get a twin: they would sit in each other and explode.
                bool there; lock (StaticConstructablesManager.LOCK) there = StaticConstructablesManager.Constructables.Contains(ship); if (there) continue;
                Say("loading the ship again"); ship = Load() ?? ship;
            }
            if (!Built()) { Say("the ship has no blocks"); yield break; }
            foreach (var m in Resources.FindObjectsOfTypeAll<MonoBehaviour>()) { var t = m.GetType(); if (t.FullName == "FtdExplosionRealism.Game.Director") mod = m; if (t.Name == "WaterDirector") Say($"ftd-water-realism is loaded: {Pull(m, "Status")}"); }
            if (mod == null) { Say("ftd-explosion-realism is not loaded"); yield break; }
            Say($"ship {ship.GetName()} blocks={ship.AllBasicsRestricted.GetNumberAliveBlocks()} size={ship.AllBasicsRestricted.GetSizeOfUsedSpace()} timeScale={Time.timeScale}");
            target = new RenderTexture(Wide, High, 24, RenderTextureFormat.ARGB32); target.Create(); half = new RenderTexture(Wide / 2, High / 2, 0, RenderTextureFormat.ARGB32); half.Create();
            spot = ToUniverse(ship.myTransform.position) + new Vector3d(220, 0, 0); spot = new Vector3d(spot.x, 0, spot.z); AtSpot(new Vector3(40f, 34f, 0f), new Vector3(0f, 40f, 0f));
            foreach (var fight in Resources.FindObjectsOfTypeAll<BrilliantSkies.FromTheDepths.Game.AutoBattle>()) { Say("ending the demo fight of the main menu"); fight.enabled = false; } // it sends a new craft every ten seconds, here too
            filming = true; Application.targetFrameRate = 60; Weather(0.2f); yield return Pause(3f);

            string mode = Environment.GetEnvironmentVariable("FTD_EXPLOSION_PROBE_MODE");
            if (mode == "timing") yield return Times(); else if (mode == "checks") yield return Checks(); else if (mode == "pieces") yield return PieceScenes(); else if (mode == "cook-off") yield return CookOff(); else if (mode == "smoke") yield return Smoke(); else if (mode == "fire") yield return Fire(); else if (mode == "sunny") yield return Sunny(); else if (mode == "options") yield return Options(); else yield return Blasts(mode == "quick");
            Stats("end");
        }

        private MainConstruct Load() { var i = new BootInstruction_LoadVehicle { FileToLoad = Path.Combine(Folder, "ship.blueprint") }; i.Run(null); return i.C; }

        // The launcher waits for a click before the game loads.
        private bool played;
        private void PressPlay()
        {
            if (played) return;
            foreach (var m in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (m.GetType().Name != "BootMenu" || !(bool)m.GetType().GetProperty("WaitingAtLauncher", Any).GetValue(null)) continue;
                var owner = m.GetType().GetInterfaces().First(i => i.Name == "ILauncherOwner");
                if (!(bool)owner.GetProperty("PathsReady").GetValue(m) || !(bool)owner.GetProperty("LocalisationReady").GetValue(m)) return;
                played = true; Say("pressing Play"); owner.GetMethod("Play").Invoke(m, new object[] { false }); return;
            }
        }
    }
}
