using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Core.Enumerations;
using BrilliantSkies.Core.SeaSurface;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames.Points;
using BrilliantSkies.Environments;
using BrilliantSkies.PlayerProfiles;
using FtdWaterRealism.Core;
using FtdWaterRealism.Gpu;
using UnityEngine;
using UnityEngine.Rendering;
using Pose = FtdWaterRealism.Core.Pose;

namespace FtdWaterRealism.Game
{
    /// <summary>
    /// Runs the mod. Each frame it notes where the ships, the waves, the light and the camera are, and hands that
    /// to the GPU, where all water is simulated and drawn.
    /// </summary>
    internal sealed class WaterDirector : MonoBehaviour
    {
        private sealed class Craft
        {
            public MainConstruct Of = null!; public CraftBody? Body; public DeckView? View; public float Distance, NextScan, NextView; public int BlocksAtScan = -1; public bool Wanted;
            // Where the sea stands on the hull at rest, in its own space, and what stays dry with it standing there.
            public ulong[]? Inside, Solid; public float Waterline = float.NaN, FloodedAt, Floor, NextFlood; public volatile int Flooded;
        }

        private Settings settings = null!;
        private WaterOptions options = null!;
        private readonly StockSea stock = new StockSea();
        private readonly HullScanner scanner = new HullScanner();
        private readonly LandScan land = new LandScan();
        private readonly Dictionary<MainConstruct, Craft> crafts = new Dictionary<MainConstruct, Craft>();
        private readonly List<Craft> active = new List<Craft>(), stale = new List<Craft>();
        private readonly List<MainConstruct> present = new List<MainConstruct>();
        private readonly Stopwatch clock = new Stopwatch();
        private static readonly Comparison<Craft> Nearest = (a, b) => a.Distance.CompareTo(b.Distance);

        private GpuHost? host; private readonly List<(GpuHost host, int since)> leaving = new List<(GpuHost, int)>();
        private WaveField? field;
        private Craft? scanning, seen; private Craft? flooding; private System.Threading.Tasks.Task<ulong[]>? enclosing;
        private Light? sun;
        private Cubemap? sky;
        private float nextSurvey, nextLight, nextSky, seconds, waveTime;
        private F4 sunDirection, sunLight, ambient;
        private int verified; // 0 not yet, 1 wave maths agrees with the game, -1 it does not
        private bool running, shifted, above, taken; private float sunk; // how far under the waves the eye is
        private Vector3 lastEye;
        private float pending;
        private Camera? view;
        private BrilliantSkies.Environments.Oceans.Hydrofoam.HydroformComponent? shown;
        private string? stopped;
        private StatsOverlay overlay = null!;
        private volatile bool prepared; // Awake is done. If the game's queue is full, it runs on a worker thread beside LateUpdate

        internal double MainMs { get; private set; }
        internal double RenderMs => host?.CpuMs ?? 0;
        internal double GpuMs => host?.GpuMs ?? 0;
        internal GpuHost? Host => host;
        internal double ViewMs => DeckView.Ms;
        internal int ActiveCrafts => active.Count;
        internal DeckMap? Map => active.Count > 0 ? active[0].Body?.Map : null;
        internal Settings Settings => settings;
        internal string Status => stopped ?? (verified < 0 ? "wave check failed, see log" : running ? "running" : "idle");

        private void Awake()
        {
            settings = Settings.Load();
            overlay = gameObject.AddComponent<StatsOverlay>();
            overlay.Director = this; overlay.enabled = false;
            GameEvents.FrameShifted += OnFrameShifted; Camera.onPreRender += BeforePicture;
            prepared = true;
        }

        private void OnDestroy()
        {
            DeckView.Close(); GameEvents.FrameShifted -= OnFrameShifted; Camera.onPreRender -= BeforePicture;
            Stop();
        }

        // World coordinates jumped, so everything the GPU stored in them is void.
        // GameEvents.OriginMoved sounds like the event for this, but the game raises it every frame.
        private void OnFrameShifted(UniversalFrame frame, UniversalTransform from, UniversalTransform to, Vector3d delta)
        {
            shifted = true; taken = false; land.Forget();
            foreach (var c in crafts.Values) if (c.Body != null) c.Body.Jumped = true;
        }

        private void LateUpdate()
        {
            if (!prepared) return;
            clock.Restart();
            try { Keys(); Frame(); }
            catch (Exception e) { Quit(e); }
            for (int i = leaving.Count - 1; i >= 0; i--) if (leaving[i].host.TryDispose(leaving[i].since)) leaving.RemoveAt(i);
            MainMs += (clock.Elapsed.TotalMilliseconds - MainMs) * 0.05;
        }

        /// <summary>Hand everything back to the game.</summary>
        private void Stop()
        {
            stock.Show(); shown = null; view = null; above = taken = false; scanner.Cancel(); scanning = flooding = null; enclosing = null;
            foreach (var c in crafts.Values) { host?.Retire(c.Body); host?.Retire(c.View); } seen = null;
            crafts.Clear(); active.Clear(); sky = null;
            if (host != null) { host.Detach(); leaving.Add((host, Time.frameCount)); host = null; }
        }

        private void Keys()
        {
            if (!Input.GetKeyDown(KeyCode.F7)) return;
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (control && shift)
            {
                settings.Quality = (Quality)(((int)settings.Quality + 1) % 4);
                Stop(); nextSurvey = 0f;
                settings.Save();
            }
            else if (control) { settings.Enabled = !settings.Enabled; nextSurvey = 0f; settings.Save(); }
            else if (shift) { overlay.enabled = !overlay.enabled; if (host != null) host.Timing = overlay.enabled; return; }
            else return;
            overlay.Flash();
        }

        private void Frame()
        {
            if (!FtdEnvironmentManager.Exists) { if (running) Stop(); running = false; return; }
            var env = FtdEnvironmentManager.Instance;
            var inputs = env?.Inputs;
            var camera = Get.CamData.IsValid ? Get.CamData.Main : null;
            var sea = env?.Ocean?.Hydrofoam;
            running = settings.Enabled && verified >= 0 && sea != null && inputs != null && camera != null && inputs.RenderOcean && !inputs.IsMapView && !inputs.IsOrthographic &&
                !ProfileManager.Instance.GetModule<MAdvGraphics>().ForceCpuOcean;
            if (!running || camera is null) { if (host != null) Stop(); return; }

            var waves = env!.GetCurrentWaveSettings();
            // The game may leave the camera elsewhere until just before the picture, so go by the last one taken.
            Vector3 eye = ReferenceEquals(camera, view) && taken ? lastEye : camera.transform.position;
            if (field == null) field = new WaveField(GameHash());
            if (verified == 0) { Verify(waves, eye); if (verified < 0) return; }
            if (host == null)
            {
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !StockSea.Possible) { stopped = "needs Direct3D 11"; Log.Warn("needs Direct3D 11 and this game version. The game's own water stays."); enabled = false; return; }
                options = settings.Gpu; host = new GpuHost(options, field.Table) { Timing = overlay.enabled }; nextSky = 0f;
            }
            if (host.Failure != null) throw new InvalidOperationException(host.Failure);
            if (host.Note != null) { Log.Info(host.Note); host.Note = null; }

            float now = Time.unscaledTime;
            if (now >= nextLight) { nextLight = now + 0.2f; ReadLight(); }
            if (now >= nextSurvey) { nextSurvey = now + 0.5f; Survey(waves, eye); }
            Settle(waves); Scan(); Look(now);
            var middle = active.Count > 0 && active[0].Of.myTransform is { } lead && host.Covers(lead.position, eye) ? lead.position : eye; land.Follow(middle, host.Reach, clock);

            // Seen from below, the game's surface and its underwater filter belong together.
            if (settings.Sea && above) stock.Hide(sea!); else stock.Show();
            host.Attach(camera); pending += Time.deltaTime; // zero while paused, so the water stops with everything else
            shown = sea; view = camera;
        }

        /// <summary>At most one craft per frame. Soon again after the first time, because the game builds new hull meshes little by little.</summary>
        private void Look(float now)
        {
            for (int i = 0; i < active.Count; i++)
            {
                var c = active[i]; var t = c.Of.myTransform; if (c.Body == null || t == null || now < c.NextView) continue;
                c.NextView = now + (c.View == null ? 2f : 20f);
                if (c.View == null) c.View = new DeckView(c.Body.CellsX, c.Body.CellsZ);
                c.View.Take(c.Of, t, c.Body.Map, c.Body.Low, c.Body.High); seen = c; return;
            }
        }

        /// <summary>
        /// The camera is about to take a picture. Only now is it certain where it stands: the game and other
        /// mods may still move it after our LateUpdate.
        /// </summary>
        private void BeforePicture(Camera camera)
        {
            if (host == null || shown == null || !ReferenceEquals(camera, view)) return;
            try
            {
                var waves = FtdEnvironmentManager.Instance.GetCurrentWaveSettings(); Vector3 eye = lastEye = camera.transform.position; taken = true;
                sunk = UniMath.MainFrame.GetWaterHeightAtFramePoint(waves, eye, QueryType.Full) + 0.15f - eye.y;
                above = sunk < 0f || Aboard(eye); if (above) sunk = 0f; // or water comes and goes in a dry room with every wave outside
                var frame = host.Next();
                Fill(frame, camera, eye, waves, shown);
                frame.DrawSea = stock.Hidden;
                host.Submit();
            }
            catch (Exception e) { Quit(e); }
        }

        /// <summary>Whether a point lies in a part of a ship that the sea does not reach.</summary>
        private bool Aboard(Vector3 at)
        {
            foreach (var c in active)
            {
                var t = c.Of.myTransform; if (c.Body == null || t == null) continue;
                var p = t.InverseTransformPoint(at); if (c.Body.Room(p.x, p.y, p.z) > 0) return true;
            }
            return false;
        }

        private void Quit(Exception e)
        {
            Log.Error("stopped after an error. The game's own water is back.", e);
            stopped = "stopped, see log"; enabled = false; overlay.enabled = false;
            Stop();
        }


        private void Fill(FrameInput f, Camera camera, Vector3 eye, WaveSettings waves, BrilliantSkies.Environments.Oceans.Hydrofoam.HydroformComponent sea)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear; float dt = pending; pending = 0f;
            seconds = (seconds + dt) % 3000f;
            f.Linear = linear; f.Seconds = dt; f.DrawDeck = settings.DeckWater && above; f.DrawSpray = settings.Spray; f.NewOrigin = shifted; shifted = false;
            ref var d = ref f.Data;
            // The game renders into a texture, which Unity stores upside down compared with the screen.
            var m = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix; d.ViewProj = Matrix(m); d.InvViewProj = Matrix(m.inverse);
            float level = SeaLevel(waves, eye), away = SeaLevel(waves, eye + new Vector3(1000f, 0f, 0f)), angle = waves.direction * Mathf.Deg2Rad;
            d.Eye = new F4(eye.x, eye.y, eye.z, seconds);
            d.Sun = sunDirection; d.Light(sunLight, ambient); d.SunLight.W = above ? 0f : Mathf.Max(sunk, 0.001f);
            var fog = Light(RenderSettings.fogColor, 1f, linear);
            d.Fog = new F4(fog.X, fog.Y, fog.Z, !RenderSettings.fog ? 0f : RenderSettings.fogMode == FogMode.ExponentialSquared ? -RenderSettings.fogDensity * (above && GpuHost.Fogged ? 1.2011224f : 1f) : RenderSettings.fogDensity); // the factor by which the game's fog bank takes solid things to be fogged already
            float jump = waves.Time - waveTime; f.WaveTimeOld = Mathf.Abs(jump) > 1f ? waves.Time : waveTime; waveTime = waves.Time;
            d.Wave = new F4(waves.Amplitude, waves.frequency, waves.chop, waves.Time);
            d.WaveB = new F4(waves.Smooth, waves.speed, waves.VertComplexity, waves.opposingWaves ? 1f : 0f);
            d.WaveDir = new F4(Mathf.Cos(angle), Mathf.Sin(angle), WaveSettings.Shift.x, WaveSettings.Shift.z);
            d.SeaPlane = new F4(level, (level - away) / 1e6f, 5f / 1200f, Mathf.Clamp01((waves.Amplitude - 1f) * 0.3f));
            var body = Light(sea.surfaceFX.WaterColor, 1f, linear);
            d.Body = new F4(body.X * 0.8f, body.Y * 0.8f, body.Z * 0.8f, 7f);
            d.DryPos = Vector(Shader.GetGlobalVector("_Pos")); d.DrySize = Vector(Shader.GetGlobalVector("_Size")); d.DrySize.W = 0f; d.DryTurn = Matrix(Shader.GetGlobalMatrix("_Matrix").transpose);
            f.Land = land.Heights; f.LandCells = LandScan.Cells; f.LandSize = LandScan.Size; f.LandVersion = land.Version; f.LandX = land.X; f.LandZ = land.Z;
            for (int i = 0; i < WaterGpu.MaxCrafts; i++) f.Crafts[i] = null;
            int n = 0; d.Hull = default; d.Berth = default; f.Seen = -1;
            foreach (var c in active)
            {
                var t = c.Of.myTransform; if (c.Body == null || t == null || n >= MostCrafts) continue;
                Vector3 p = t.position, r = t.right, u = t.up, a = t.forward;
                if (ReferenceEquals(c, seen) && c.View != null) { f.Seen = n; f.Above = c.View.Native; f.AboveFar = c.View.FarHeight; f.AboveNear = c.View.NearHeight; seen = null; }
                // The game's box is as large as the whole ship, and would take the sea beside a hull that is narrower below. It is needed only for water that got in.
                if (c.Body.Inside != null) { var shape = c.Body.Map; var q = t.InverseTransformPoint(new Vector3(d.DryPos.X, d.DryPos.Y, d.DryPos.Z)); if (q.x > shape.OriginX && q.z > shape.OriginZ && q.x < shape.OriginX + shape.Width * shape.Size && q.z < shape.OriginZ + shape.Length * shape.Size) d.DrySize = c.Flooded < 8 ? default : new F4(d.DrySize.X, d.DrySize.Y, d.DrySize.Z, 1f); }
                f.Crafts[n] = c.Body; f.Speeds[n] = c.Of.VelocityVector.magnitude; f.Poses[n] = new Pose { Px = p.x, Py = p.y, Pz = p.z, Rx = r.x, Ry = r.y, Rz = r.z, Ux = u.x, Uy = u.y, Uz = u.z, Fx = a.x, Fy = a.y, Fz = a.z };
                if (n++ == 0) { var map = c.Body.Map; var mid = t.TransformPoint(map.OriginX + map.Width * map.Size * 0.5f, 0f, map.OriginZ + map.Length * map.Size * 0.5f); d.Hull = new F4(mid.x, mid.y, mid.z, Mathf.Max(map.Width, map.Length) * map.Size * 0.9f); d.Berth = Berth(a, map.Width * map.Size, map.Length * map.Size); }
            }
            f.SkyCube = IntPtr.Zero;
            var cube = StockSea.SkyOf(sea);
            if (cube != null && (!ReferenceEquals(cube, sky) || Time.unscaledTime > nextSky)) { if (!ReferenceEquals(cube, sky)) Log.Info($"sky {cube.name} {cube.width} {cube.graphicsFormat}, water {sea.surfaceFX.WaterColor}, fog {RenderSettings.fogMode} {RenderSettings.fogDensity} {RenderSettings.fogColor}, planet curve {d.SeaPlane.Y}"); sky = cube; nextSky = Time.unscaledTime + 5f; f.SkyCube = cube.GetNativeTexturePtr(); }
        }

        private static F4 Berth(Vector3 ahead, float width, float length) { float n = Mathf.Max(Mathf.Sqrt(ahead.x * ahead.x + ahead.z * ahead.z), 0.01f); return new F4(ahead.x / n, ahead.z / n, width * 0.5f, length * 0.5f * Mathf.Min(n, 1f)); }
        private int MostCrafts => settings.Crafts;
        private static F44 Matrix(in Matrix4x4 m) => new F44 { A = new F4(m.m00, m.m10, m.m20, m.m30), B = new F4(m.m01, m.m11, m.m21, m.m31), C = new F4(m.m02, m.m12, m.m22, m.m32), D = new F4(m.m03, m.m13, m.m23, m.m33) };
        private static F4 Vector(Vector4 v) => new F4(v.x, v.y, v.z, v.w);
        /// <summary>Linear light, whichever colour space the game uses.</summary>
        private static F4 Light(Color c, float k, bool linear)
        {
            if (linear) { c = c.linear; return new F4(c.r * k, c.g * k, c.b * k, 0f); }
            return new F4(Mathf.Pow(Mathf.Max(c.r * k, 0f), 2.2f), Mathf.Pow(Mathf.Max(c.g * k, 0f), 2.2f), Mathf.Pow(Mathf.Max(c.b * k, 0f), 2.2f), 0f);
        }

        /// <summary>Choose which craft get water: near the camera, near the sea, closest first.</summary>
        private void Survey(WaveSettings waves, Vector3 eye)
        {
            present.Clear();
            lock (StaticConstructablesManager.LOCK) present.AddRange(StaticConstructablesManager.Constructables);
            foreach (var c in crafts.Values) c.Wanted = false;
            var lead = active.Count > 0 ? active[0] : null;
            active.Clear();
            float reach = waves.Amplitude * 2.25f + 3f;
            foreach (var craft in present)
            {
                if (craft == null || craft.Destroyed || craft.myTransform == null) continue;
                var at = craft.myTransform.position;
                float distance = Vector3.Distance(at, eye);
                if (distance > settings.Range) continue;
                var size = craft.AllBasicsRestricted.GetSizeOfUsedSpace();
                if (at.y - size.magnitude > SeaLevel(waves, at) + reach) continue;
                if (!crafts.TryGetValue(craft, out var water)) crafts.Add(craft, water = new Craft { Of = craft });
                // The craft in the lead keeps it until another is clearly closer, because the sea grid follows it.
                water.Distance = ReferenceEquals(water, lead) ? distance * 0.75f : distance; active.Add(water);
            }
            active.Sort(Nearest);
            int limit = MostCrafts;
            if (active.Count > limit) active.RemoveRange(limit, active.Count - limit);
            foreach (var c in active) c.Wanted = true;

            stale.Clear();
            foreach (var c in crafts.Values) if (!c.Wanted) stale.Add(c);
            foreach (var c in stale)
            {
                if (ReferenceEquals(scanning, c)) { scanning = null; scanner.Cancel(); }
                host!.Retire(c.Body); host.Retire(c.View); if (ReferenceEquals(seen, c)) seen = null; crafts.Remove(c.Of);
            }
        }

        /// <summary>Read hull shapes, at most a quarter of a millisecond per frame.</summary>
        private void Scan()
        {
            float now = Time.unscaledTime;
            if (scanning == null)
                foreach (var c in active)
                {
                    if (now < c.NextScan) continue;
                    int blocks = c.Of.AllBasicsRestricted.GetNumberAliveBlocks();
                    if (blocks == c.BlocksAtScan) continue;
                    c.NextScan = now + 2f;
                    if (blocks == 0 || !scanner.Begin(c.Of)) continue;
                    c.BlocksAtScan = blocks;
                    scanning = c;
                    break;
                }
            if (scanning == null) { Flood(now); return; }
            if (scanning.Of.Destroyed) { scanner.Cancel(); scanning = null; return; }
            if (scanner.Busy) { if (scanner.Continue(clock, clock.Elapsed.TotalMilliseconds + 0.25)) { flooding = null; scanning.Solid = scanner.Solid; scanning.Floor = scanner.Floor; enclosing = Enclose(scanning, scanner.Width, scanner.Length); } return; }
            if (enclosing == null || !enclosing.IsCompleted) return;
            var inside = enclosing.Result; enclosing = null; // throws what went wrong there, and the mod stands down
            var map = scanner.Result(scanning.Body?.Map);
            if (map != null) { var old = scanning.Body; scanning.Body = host!.Body(map, options); if (old != null) scanning.Body.Inherit(old); host.Retire(old); host.Retire(scanning.View); scanning.View = null; scanning.NextView = 0f; if (ReferenceEquals(seen, scanning)) seen = null; }
            if (scanning.Body != null && (map != null || !Same(scanning.Inside, inside))) { host!.Enclose(scanning.Body, inside, scanner.Floor); scanning.Inside = inside; }
            scanning = null;
        }

        /// <summary>Find what stays dry in a hull, on a worker.</summary>
        private static System.Threading.Tasks.Task<ulong[]> Enclose(Craft c, int width, int length)
        {
            var solid = c.Solid!; c.FloodedAt = c.Waterline; int water = float.IsNaN(c.Waterline) ? -1 : (int)Mathf.Clamp(Mathf.Floor(c.Waterline - c.Floor - 0.5f), -1f, Enclosure.Layers);
            return System.Threading.Tasks.Task.Run(() => { var inside = Enclosure.Find(width, length, solid, water); c.Flooded = Enclosure.Flooded(width, length, solid, inside, water); return inside; });
        }

        /// <summary>A ship that settles, rises or turns over floods through other openings.</summary>
        private void Flood(float now)
        {
            if (flooding != null)
            {
                if (enclosing == null || !crafts.ContainsValue(flooding)) { flooding = null; return; }
                if (!enclosing.IsCompleted) return;
                var c = flooding; var inside = enclosing.Result; enclosing = null; flooding = null;
                if (c.Body != null && !Same(c.Inside, inside)) { host!.Enclose(c.Body, inside, c.Floor); c.Inside = inside; }
                return;
            }
            foreach (var c in active)
            {
                if (c.Body == null || c.Solid == null || c.Solid.Length != c.Body.Map.Width * c.Body.Map.Length || now < c.NextFlood || Mathf.Abs(c.Waterline - c.FloodedAt) < 1f) continue;
                c.NextFlood = now + 2f; flooding = c; enclosing = Enclose(c, c.Body.Map.Width, c.Body.Map.Length); return;
            }
        }

        /// <summary>Follow where the sea stands on each hull, without the ups and downs of single waves.</summary>
        private void Settle(WaveSettings waves)
        {
            float dt = Time.deltaTime;
            foreach (var c in active)
            {
                var t = c.Of.myTransform; if (t == null) continue; var at = t.position; at.y = SeaLevel(waves, at);
                float line = t.up.y < 0.4f ? 500f : Mathf.Clamp(t.InverseTransformPoint(at).y, -500f, 500f); // on its side or upside down, only sealed rooms stay dry
                c.Waterline = float.IsNaN(c.Waterline) || Mathf.Abs(line - c.Waterline) > 20f ? line : c.Waterline;
                // Far off, as when a ship has just been put into the water, it catches up within a second.
                float off = line - c.Waterline, far = off / (1f + waves.amplitude); c.Waterline += off * (1f - Mathf.Exp(-dt * 0.25f * (1f + far * far)));
            }
        }

        private static bool Same(ulong[]? a, ulong[] b) { if (a == null || a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

        private static WaveState Snapshot(WaveSettings w, float angle) => new WaveState
        {
            Amplitude = w.Amplitude, Frequency = w.frequency, Chop = w.chop, Time = w.Time, Smooth = w.Smooth, Speed = w.speed,
            Octaves = w.VertComplexity, Opposing = w.opposingWaves, Cos = Mathf.Cos(angle), Sin = Mathf.Sin(angle),
            ShiftX = WaveSettings.Shift.x, ShiftZ = WaveSettings.Shift.z, Scale = 1f
        };

        private static float SeaLevel(WaveSettings waves, Vector3 at) =>
            UniMath.MainFrame.GetWaterHeightAtFramePoint(waves, at, QueryType.Waveless);

        private static Func<int, int, float> GameHash()
        {
            var m = typeof(WaveQuery).GetMethod("Hash", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException("WaveQuery", "Hash");
            var hash = (Func<Vector2, float, float>)Delegate.CreateDelegate(typeof(Func<Vector2, float, float>), m);
            return (x, y) => hash(new Vector2(x, y), 16f);
        }

        /// <summary>
        /// A game update could change the wave function. Compare against it once, and stand down
        /// instead of flooding decks with waves that are not there.
        /// </summary>
        private void Verify(WaveSettings waves, Vector3 eye)
        {
            var sea = Snapshot(waves, waves.direction * Mathf.Deg2Rad);
            float worst = 0f;
            for (int i = 0; i < 64; i++)
            {
                var p = eye + new Vector3((i % 8 - 4) * 37.3f, 0f, (i / 8 - 4) * 41.9f);
                sea.SeaLevel = SeaLevel(waves, p);
                worst = Mathf.Max(worst, Mathf.Abs(field!.Height(sea, p.x, p.z) - UniMath.MainFrame.GetWaterHeightAtFramePoint(waves, p, QueryType.Full)));
            }
            float limit = 0.02f + 0.005f * waves.Amplitude;
            verified = worst <= limit ? 1 : -1;
            string result = $"wave check: worst difference {worst * 1000f:F1} mm, amplitude {waves.Amplitude:F1} m";
            if (verified > 0) Log.Info(result);
            else Log.Warn(result + ". The game's waves have changed, so the mod is off until the mod is updated.");
        }

        private void ReadLight()
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (sun == null || !sun.isActiveAndEnabled)
            {
                sun = RenderSettings.sun;
                if (sun == null)
                    foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                        if (l.type == LightType.Directional && l.isActiveAndEnabled && (sun == null || l.intensity > sun.intensity)) sun = l;
            }
            var sky = RenderSettings.ambientMode == AmbientMode.Trilight ? RenderSettings.ambientSkyColor : RenderSettings.ambientLight;
            ambient = Light(sky, Mathf.Max(RenderSettings.ambientIntensity, 0f), linear);
            ambient.X = Mathf.Max(ambient.X, 0.004f); ambient.Y = Mathf.Max(ambient.Y, 0.005f); ambient.Z = Mathf.Max(ambient.Z, 0.008f);
            if (sun == null) { sunLight = default; sunDirection = new F4(0f, 1f, 0f, 0f); return; }
            var to = -sun.transform.forward; sunDirection = new F4(to.x, to.y, to.z, 0f); sunLight = Light(sun.color, sun.intensity, linear);
        }
    }

    /// <summary>Separate component, because an OnGUI method costs time every frame even when it draws nothing.</summary>
    internal sealed class StatsOverlay : MonoBehaviour
    {
        internal WaterDirector Director = null!;
        private float until;
        private bool flashing;

        internal void Flash()
        {
            until = Time.unscaledTime + 3f;
            if (!enabled) { flashing = true; enabled = true; }
        }

        private void Update() { if (flashing && Time.unscaledTime > until) { flashing = false; enabled = false; } }
        private void OnDisable() => flashing = false;

        private void OnGUI()
        {
            var d = Director; if (d is null) return; // still being added, see WaterDirector.prepared
            var s = d.Settings;
            string text = $"FtD Water Realism {(s.Enabled ? "on" : "off")} | {s.Quality} | {d.Status}";
            if (!flashing)
                text += $"\nmain {d.MainMs:F2} ms   render thread {d.RenderMs:F2} ms   GPU {d.GpuMs:F2} ms   craft {d.ActiveCrafts}" +
                    "\nCtrl+F7 on/off   Ctrl+Shift+F7 quality   Shift+F7 hide";
            GUI.Box(new Rect(12, 12, 430, flashing ? 26 : 64), text);
        }
    }
}
