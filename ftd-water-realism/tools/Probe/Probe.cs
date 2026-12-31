using BrilliantSkies.Core.Types;
using BrilliantSkies.Core.Enumerations;
using BrilliantSkies.Core.SeaSurface;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames;
using BrilliantSkies.Core.UniverseRepresentation.Positioning.Frames.Points;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BrilliantSkies.Core.Constants;
using BrilliantSkies.Environments;
using BrilliantSkies.Modding;
using UnityEngine;
using UnityEngine.LowLevel;

namespace FtdWaterRealismProbe
{
    /// <summary>
    /// Development only. Sails a ship through set weather in a windowless game, and saves pictures and timings.
    /// Does nothing unless FTD_WATER_REALISM_PROBE names an output folder. See Probe.ps1.
    /// </summary>
    public sealed class Plugin : GamePlugin
    {
        public string name => "FtdWaterRealismProbe";
        public Version version => new Version(1, 0, 0);
        public void OnSave() { }
        public void OnLoad()
        {
            string folder = Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE");
            if (string.IsNullOrEmpty(folder)) return;
            var host = new GameObject("FtdWaterRealismProbe") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<Probe>().Folder = folder;
        }
    }

    public sealed class Probe : MonoBehaviour
    {
        public string Folder;
        private static bool Rooms => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_ROOMS") is "1" or "2";
        private static bool Holed => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_ROOMS") == "2";
        private static bool Checks => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_CHECKS") == "1";
        private static bool TimingOnly => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_TIMING") == "1";
        private static bool Tall => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_TALL") == "1";
        private static bool AtLand => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_LAND") == "1";
        private static bool Quick => Environment.GetEnvironmentVariable("FTD_WATER_REALISM_PROBE_QUICK") == "1";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private StreamWriter log;
        private MainConstruct ship;
        private RenderTexture target, large;
        private Texture2D pixel;
        private List<float> timings;
        private Component water;
        private Vector3 offset, look, centre;
        private float speed, waves;
        private bool filming;

        private void Start()
        {
            log = new StreamWriter(Path.Combine(Folder, "probe.txt")) { AutoFlush = true };
            Application.logMessageReceived += (text, stack, type) =>
            { if (type == LogType.Exception || text.Contains("ftd-water-realism")) log.WriteLine($"[{type}] {text}\n{(type == LogType.Exception ? stack : "")}"); };
            Camera.onPreCull += c => { if (filming && c == Eye) Aim(c); };
            BrilliantSkies.Core.Timing.GameEvents.OriginMoved.RegWithEvent(() => { }, true);
            BrilliantSkies.Core.Timing.GameEvents.FrameShifted += (a, b, c, d) => originMoves++;
            // Batch mode never renders cameras by itself, so do it where the player normally would: after every LateUpdate.
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type.Name != "PostLateUpdate") continue;
                var list = loop.subSystemList[i].subSystemList.ToList();
                int at = list.FindIndex(s => s.type.Name == "FinishFrameRendering");
                list.Insert(at < 0 ? list.Count : at, new PlayerLoopSystem { type = typeof(Probe), updateDelegate = RenderNow });
                loop.subSystemList[i].subSystemList = list.ToArray();
            }
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                // The game chooses between its looks above and under water early in the frame, by where the camera is then.
                if (loop.subSystemList[i].type.Name == "Update") { var early = loop.subSystemList[i].subSystemList.ToList(); early.Insert(0, new PlayerLoopSystem { type = typeof(Probe), updateDelegate = () => { if (filming && !stray && Eye != null) Place(Eye); } }); loop.subSystemList[i].subSystemList = early.ToArray(); }
                if (loop.subSystemList[i].type.Name != "PreLateUpdate") continue;
                var list = loop.subSystemList[i].subSystemList.ToList(); list.Insert(0, new PlayerLoopSystem { type = typeof(Probe), updateDelegate = Begin }); loop.subSystemList[i].subSystemList = list.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
            StartCoroutine(Guard(Run()));
        }

        private static Camera Eye => Get.CamData.IsValid ? Get.CamData.Main : null;
        private void Say(string text) => log.WriteLine($"{Time.realtimeSinceStartup,6:F1}s {text}");

        private IEnumerator Guard(IEnumerator body)
        {
            while (true)
            {
                object step;
                try { if (!body.MoveNext()) break; step = body.Current; }
                catch (Exception e) { Say("PROBE FAILED " + e); break; }
                yield return step;
            }
            Say("END");
        }

        // The launcher waits for a click before the game loads.
        private bool played, asked;
        private float menuAt;
        private void PressPlay()
        {
            if (played) return;
            foreach (var m in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (m.GetType().Name != "BootMenu" || !(bool)m.GetType().GetProperty("WaitingAtLauncher", Any).GetValue(null)) continue;
                var owner = m.GetType().GetInterfaces().First(i => i.Name == "ILauncherOwner");
                if (!(bool)owner.GetProperty("PathsReady").GetValue(m) || !(bool)owner.GetProperty("LocalisationReady").GetValue(m)) return;
                played = true; Say("pressing Play");
                owner.GetMethod("Play").Invoke(m, new object[] { false });
                return;
            }
        }

        // Reading a pixel back makes the CPU wait for the GPU. Timing runs from before LateUpdate, where the stock sea
        // renders its reflection, to the finished picture.
        private readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        private void Wait() { var old = RenderTexture.active; RenderTexture.active = large; pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); RenderTexture.active = old; }
        private void Begin() { if (timings == null) return; Wait(); clock.Restart(); }

        private int originMoves, rendered; private bool onScreen;
        private void RenderNow()
        {
            if (!filming || Eye == null) return;
            Aim(Eye); rendered++;
            if (onScreen)
            {
                var copy = new UnityEngine.Rendering.CommandBuffer(); copy.Blit(UnityEngine.Rendering.BuiltinRenderTextureType.CameraTarget, target);
                Eye.targetTexture = null; Eye.AddCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterEverything, copy); Eye.Render(); Eye.RemoveCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterEverything, copy); copy.Release(); return;
            }
            if (timings == null)
            {
                if (room.HasValue && !watching) { watching = true; Camera.onPostRender += c => { if (c != Eye || ours || !room.HasValue) return; others++; if (!Pull<bool>(water, "above")) othersUnder++; }; }
                Eye.targetTexture = target; ours = true; Eye.Render(); ours = false; if (room.HasValue) { shownStock = !StockHidden; shownAbove = Pull<bool>(water, "above"); if (shownStock) stockPictures++; } return;
            }
            Eye.targetTexture = large; Eye.Render(); Wait(); timings.Add((float)clock.Elapsed.TotalMilliseconds);
        }

        /// <summary>Leave the camera to the game until late in the frame, as before.</summary>
        private bool stray; private Vector3 placed; private float strayed;
        private IEnumerator Dive(string name, Vector3 bow, Vector3 under)
        {
            offset = bow; yield return new WaitForSecondsRealtime(1.5f); offset = under;
            for (int i = 0; i < 45; i++)
            {
                yield return null; var e = Eye.transform.position; float sea = UniMath.MainFrame.GetWaterHeightAtFramePoint(FtdEnvironmentManager.Instance.GetCurrentWaveSettings(), e, QueryType.Full);
                if (i < 6 || i % 10 == 0) { Shoot($"{name}-{i:00}"); Say($"{name}-{i:00}: eye {e.y - sea:F2} m above the wave, before LateUpdate {strayed:F1} m from there, clear {Eye.clearFlags}, far {Eye.farClipPlane:F0}, fog {RenderSettings.fogDensity:F4}, game's sea hidden={StockHidden}"); }
            }
        }

        private void Aim(Camera c)
        {
            Place(c); placed = c.transform.position;
            // The stock sea takes the camera's place from here, and only looks once per frame.
            var sea = ((BrilliantSkies.Environments.Oceans.Ocean)FtdEnvironmentManager.Instance.Ocean).Hydrofoam;
            sea?.GetType().GetMethod("UpdateCamData", Any)?.Invoke(sea, null);
        }

        private void Place(Camera c)
        {
            if (ship == null || ship.myTransform == null) return;
            var t = ship.myTransform;
            if (shore.HasValue) { var at = PlanetList.MainFrame.UniversalPositionToFramePosition(shore.Value); at.y = 0f; c.transform.position = at + offset; c.transform.LookAt(at + look); return; }
            if (room.HasValue) { c.transform.position = t.TransformPoint(room.Value); c.transform.LookAt(t.TransformPoint(roomLook), t.up); return; }
            var flat = Quaternion.Euler(0f, t.eulerAngles.y, 0f);
            var mid = t.TransformPoint(centre); mid.y = Mathf.Lerp(mid.y, 0f, 0.7f);
            c.transform.position = mid + flat * offset;
            if (ride >= 0f) { var e = c.transform.position; e.y = UniMath.MainFrame.GetWaterHeightAtFramePoint(FtdEnvironmentManager.Instance.GetCurrentWaveSettings(), e, QueryType.Full) + ride; c.transform.position = e; var to = mid + flat * look; to.y = e.y + look.y; c.transform.LookAt(to); return; }
            c.transform.LookAt(mid + flat * look);
        }

        // The game moves its camera about while the views from inside are taken, as it does when the ship is under fire.
        private void Update() { if (bare && filming && room.HasValue && Eye != null) Eye.transform.position += Vector3.up * 55f; }
        /// <summary>Without the game's own box of dry air around rooms with pumps, as in a ship that has none.</summary>
        private bool bare; private void Bare(bool on) { bare = on; BrilliantSkies.PlayerProfiles.ProfileManager.Instance.GetModule<BrilliantSkies.PlayerProfiles.MGraphicOptions_Ftd>().WaterRemovalEffect = on ? BrilliantSkies.PlayerProfiles.WaterRemovalEffectMode.Off : BrilliantSkies.PlayerProfiles.WaterRemovalEffectMode.On; }

        private void LateUpdate()
        {
            AudioListener.volume = 0f;
            if (filming && Eye != null) { strayed = Vector3.Distance(Eye.transform.position, placed); Aim(Eye); FtdEnvironmentManager.Instance.TimeOfDay = 10.5f; ((BrilliantSkies.Environments.Oceans.Ocean)FtdEnvironmentManager.Instance.Ocean).WaveAmplitude.Set(waves); if (tall.x > 0f) { var o = (BrilliantSkies.Environments.Oceans.Ocean)FtdEnvironmentManager.Instance.Ocean; o.WaveFrequency.Set(tall.x); o.WaveChop.Set(tall.y); } BrilliantSkies.PlayerProfiles.ProfileManager.Instance.GetModule<BrilliantSkies.PlayerProfiles.MEnvironmentOptions>().WaveFactor = 1f; } // the player's own factor would make the scenes differ
        }
        private Vector2 tall; private float ride = -1f; // frequency and chop; height of the eye above the wave under it

        /// <summary>Waves far higher than a ship, from an eye close to the water and from on board: with the fog bank as it should be, as it was, and in the plain game.</summary>
        private IEnumerator Giants(float nose, float beam)
        {
            var host = Host().GetType(); void Flat(bool on) => host.GetField("Flat", Any).SetValue(null, on);
            foreach (var (label, freq, chop, height) in new[] { ("steep", 1f, 2f, 9f), ("gentle", 0.2f, 3f, 9f) })
            {
                Weather(1f); tall = new Vector2(freq, chop); waves = height; speed = 9f; ride = 2f; offset = new Vector3(beam + 42f, 0f, nose + 25f); look = new Vector3(0f, 0f, 0f); SetMod(true); yield return new WaitForSecondsRealtime(6f);
                for (int i = 0; i < 4; i++)
                {
                    offset = i % 2 == 0 ? new Vector3(beam + 42f, 0f, nose + 25f) : new Vector3(-beam - 16f, 0f, nose * 0.3f); look = i % 2 == 0 ? new Vector3(0f, 2f, 0f) : new Vector3(-beam - 6f, 3f, nose + 60f); yield return new WaitForSecondsRealtime(1.2f);
                    Shoot($"{label}-low{i}"); Flat(true); yield return null; yield return null; yield return null; Shoot($"{label}-low{i}-was"); Flat(false); yield return null;
                }
                ride = -1f; offset = new Vector3(0f, 15f, -nose * 0.7f); look = new Vector3(0f, 5f, nose); for (int i = 0; i < 3; i++) { yield return new WaitForSecondsRealtime(1.1f); Shoot($"{label}-aboard{i}"); }
                offset = new Vector3(beam + 17f, 9f, nose * 0.1f); look = new Vector3(0f, 2f, nose * 0.4f); for (int i = 0; i < 4; i++) { yield return new WaitForSecondsRealtime(1f); Shoot($"{label}-side{i}"); }
                offset = new Vector3(60f, 45f, nose + 60f); look = Vector3.zero; yield return new WaitForSecondsRealtime(1f); Shoot($"{label}-high");
                ride = 2f; offset = new Vector3(beam + 42f, 0f, nose + 25f); look = new Vector3(0f, 2f, 0f); yield return new WaitForSecondsRealtime(0.6f); Shoot($"{label}-last"); SetMod(false); yield return null; yield return null; yield return null; Shoot($"{label}-last-stock"); yield return new WaitForSecondsRealtime(1f);
            }
        }

        private void FixedUpdate()
        {
            if (ship == null || speed <= 0f && shore == null || ship.myTransform == null) return;
            var body = ship.MyRigidbody;
            if (body == null) return;
            if (shore != null) { body.linearVelocity = new Vector3(0f, body.linearVelocity.y, 0f); body.angularVelocity = new Vector3(body.angularVelocity.x, 0f, body.angularVelocity.z); return; }
            var ahead = ship.myTransform.forward; ahead.y = 0f; ahead.Normalize();
            body.linearVelocity = ahead * speed + Vector3.up * body.linearVelocity.y;
        }

        private object Read(string property) => water.GetType().GetProperty(property, Any).GetValue(water);
        private bool Built() { try { return ship.AllBasicsRestricted.GetSizeOfUsedSpace().z > 0; } catch (NullReferenceException) { return false; } }

        private void SetMod(bool on)
        {
            var settings = Read("Settings"); var type = settings.GetType();
            var p = type.GetProperty("Enabled", Any);
            if (p != null) p.SetValue(settings, on); else type.GetField("Enabled", Any).SetValue(settings, on);
        }

        private void Weather(float badness)
        {
            UnityEngine.Random.InitState(7); // the same weather every run
            var env = FtdEnvironmentManager.Instance;
            var pick = env.GetType().GetMethod("SelectWeatherBasedOnBadnessMetric", Any).Invoke(env, new object[] { badness });
            env.GetType().GetMethod("ApplyNewWeather", Any).Invoke(env, new[] { pick, 0.01f });
        }

        private void Shoot(string name)
        {
            var old = RenderTexture.active; RenderTexture.active = target;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
            RenderTexture.active = old;
            File.WriteAllBytes(Path.Combine(Folder, name + ".jpg"), ImageConversion.EncodeToJPG(image, 88));
            Destroy(image);
            Stats(name);
        }

        private object Host() => water.GetType().GetProperty("Host", Any).GetValue(water);
        private void Stats(string name)
        {
            var w = FtdEnvironmentManager.Instance.GetCurrentWaveSettings(); var h = Host();
            if (name.EndsWith("off") || name.EndsWith("last")) Say($"waves freq={w.frequency} chop={w.chop} smooth={w.Smooth} speed={w.speed} octaves={w.VertComplexity} opposing={w.opposingWaves} dir={w.direction} time={w.Time} sun={RenderSettings.sun?.color}*{RenderSettings.sun?.intensity} dir={RenderSettings.sun?.transform.forward} ambient={RenderSettings.ambientMode} {RenderSettings.ambientSkyColor}*{RenderSettings.ambientIntensity}");
            // Volume and drops are those of the previous picture: the render thread fills them in after being asked.
            Say($"{name}: {Read("Status")} main={Read("MainMs"):F3} render thread={Read("RenderMs"):F3} gpu={Read("GpuMs"):F3} deck view={Read("ViewMs"):F2} craft={Read("ActiveCrafts")} amp={w.Amplitude:F1} y={ship.myTransform.position.y:F1} speed={ship.VelocityVector.magnitude:F1}" +
                (h == null ? "" : $" deck={Pull<float>(h, "DeckVolume"):F0}m3 drops={Pull<int>(h, "Drops")} deck photo {Pull<string>(h, "DeckSeen")} | {Pull<string>(h, "Timings")}") + $" | frame shifts={originMoves} rendered={rendered} | fog {RenderSettings.fogDensity:F4}, camera {strayed:F0} m away before LateUpdate");
            if (h != null) { h.GetType().GetMethod("Measure").Invoke(h, null); h.GetType().GetProperty("Timing").SetValue(h, true); }
            originMoves = 0;
        }

        private Vector3? room; private Vector3 roomLook; private bool watching, ours, shownStock, shownAbove; private int others, othersUnder, stockPictures;
        /// <summary>Put the eye into the longest dry space of the hull that the sea would cut through, at this height above the sea.</summary>
        private bool Board(float height)
        {
            var craft = ((System.Collections.IDictionary)water.GetType().GetField("crafts", Any).GetValue(water))[ship]; var inside = craft?.GetType().GetField("Inside", Any)?.GetValue(craft) as ulong[]; if (inside == null) { Say("inside of the hull: not known"); return false; }
            var body = craft.GetType().GetField("Body", Any)?.GetValue(craft); if (body == null || ship.Destroyed) { Say("the ship is gone"); return false; } var map = Pull<object>(body, "Map"); int w = Pull<int>(map, "Width"), l = Pull<int>(map, "Length"), all = 0, cut = 0; float size = Pull<float>(map, "Size"), ox = Pull<float>(map, "OriginX"), oz = Pull<float>(map, "OriginZ"), floor = Pull<float>(body, "Floor");
            var blocks = ship.AllBasicsRestricted; var t = ship.myTransform; Vector3 At(int x, int y, int z) => new Vector3(ox + x * size, floor + 0.5f + y, oz + z * size);
            bool Air(int x, int y, int z) { if (x < 0 || z < 0 || x >= w || z >= l || y < 0 || y > 63 || (inside[z * w + x] >> y & 1) == 0) return false; var p = At(x, y, z); return blocks.GetAliveBlockViaLocalPosition(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z)) == null; }
            float best = 0f; room = null;
            for (int z = 0; z < l; z++) for (int x = 0; x < w; x++) for (int y = 0; y < 64; y++)
            {
                if (!Air(x, y, z)) continue; all++; float up = t.TransformPoint(At(x, y, z)).y; if (Mathf.Abs(up) < 0.5f) cut++; if (Mathf.Abs(up - height) > 0.6f) continue;
                int deep = y; while (Air(x, deep - 1, z)) deep--; if (height > 0f && t.TransformPoint(At(x, deep, z)).y > Mathf.Min(-0.3f, height - 1f)) continue; // the sea would show here
                int ahead = 0, back = 0, wide = 0; while (ahead < 25 && Air(x, y, z + ahead + 1)) ahead++; while (back < 3 && Air(x, y, z - back - 1)) back++; while (wide < 4 && Air(x - wide - 1, y, z) && Air(x + wide + 1, y, z)) wide++;
                float score = ahead + back * 2f + wide * 4f; if (score > best) { best = score; room = At(x, y, z); roomLook = At(x, y, z) + new Vector3(1.5f, -2.2f, 9f); }
            }
            Say($"inside of the hull: {all} m3 of dry air, {cut} m2 of it at the height of the sea; eye at {room} for {height} m, score {best}"); return room.HasValue;
        }

        /// <summary>Take away what lies over the hold along this part of the ship.</summary>
        private void Strip(int from, int to)
        {
            var blocks = ship.AllBasicsRestricted; var cut = new System.Collections.Generic.HashSet<Block>(); int before = blocks.GetNumberAliveBlocks();
            for (int z = from; z <= to; z++) for (int x = -5; x <= 5; x++) for (int y = -4; y < 25; y++) { var b = blocks.GetAliveBlockViaLocalPosition(x, y, z); if (b != null) cut.Add(b); }
            foreach (var b in cut) blocks.PermanentlyRemoveBlock(b, true); Say($"deck taken away: {cut.Count} blocks, alive {before} -> {blocks.GetNumberAliveBlocks()}");
        }

        /// <summary>Cut a hole of about 5 by 2 m into the side of the hull, 3 to 7 m ahead of z0, at this height above the sea.</summary>
        private bool Hole(float height, float z0)
        {
            var blocks = ship.AllBasicsRestricted; var t = ship.myTransform; var from = new Vector3(0f, 0f, z0); var cut = new System.Collections.Generic.HashSet<Block>(); int before = blocks.GetNumberAliveBlocks();
            float low = t.InverseTransformPoint(new Vector3(t.position.x, height, t.position.z)).y; int columns = 0;
            for (int z = 3; z < 8; z++) for (int y = 0; y < 2; y++)
            {
                bool any = false; for (int x = Mathf.RoundToInt(from.x) + 1; x < 40; x++) { var b = blocks.GetAliveBlockViaLocalPosition(x, Mathf.RoundToInt(low) + y, Mathf.RoundToInt(from.z) + z); if (b != null) { cut.Add(b); any = true; } }
                if (any) columns++;
            }
            // Blocks may be several metres long, so see how far down the hole will reach.
            int deepest = 99; for (int z = Mathf.RoundToInt(z0) - 4; z < z0 + 12; z++) for (int x = 1; x < 40; x++) for (int y = Mathf.RoundToInt(low) - 14; y < low + 2; y++) if (y < deepest) { var b = blocks.GetAliveBlockViaLocalPosition(x, y, z); if (b != null && cut.Contains(b)) deepest = y; }
            float bottom = t.TransformPoint(new Vector3(0f, deepest - 0.5f, z0)).y; var craft = ((System.Collections.IDictionary)water.GetType().GetField("crafts", Any).GetValue(water))[ship]; float F(string n) => (float)craft.GetType().GetField(n, Any).GetValue(craft);
            Say($"a hole {height} m above the sea at z {z0} would reach down to {bottom:F1} m; the mod has the sea at {F("Waterline"):F1} in the ship, which is {t.TransformPoint(new Vector3(0f, F("Waterline"), 0f)).y:F1} m, floor {F("Floor"):F1}");
            if (height > 0f && bottom < 0.6f) return false;
            foreach (var b in cut) blocks.PermanentlyRemoveBlock(b, true);
            Say($"hole in the side {height} m above the sea: {cut.Count} blocks out of {columns} columns, alive {before} -> {blocks.GetNumberAliveBlocks()}"); return true;
        }

        private static T Pull<T>(object o, string name) => (T)(o.GetType().GetField(name, Any)?.GetValue(o) ?? o.GetType().GetProperty(name, Any).GetValue(o));
        /// <summary>The scanned hull, for the offline lab.</summary>
        private void SaveMap()
        {
            var map = Read("Map"); if (map == null) return;
            using (var o = new BinaryWriter(File.Create(Path.Combine(Folder, "ship.map"))))
            {
                o.Write(Pull<int>(map, "Width")); o.Write(Pull<int>(map, "Length")); o.Write(Pull<float>(map, "Size")); o.Write(Pull<float>(map, "OriginX")); o.Write(Pull<float>(map, "OriginZ"));
                foreach (var v in Pull<float[]>(map, "Top")) o.Write(v); foreach (var v in Pull<float[]>(map, "Bottom")) o.Write(v);
            }
        }

        /// <summary>The sky as the water has learnt it from the pictures.</summary>
        private void SaveSeen()
        {
            var host = water.GetType().GetField("host", Any).GetValue(water); host.GetType().GetMethod("SaveSky", Any)?.Invoke(host, new object[] { Path.Combine(Folder, "seen.sky") });
        }

        /// <summary>The game's sky that reflections start from, six RGBA8 faces, for the lab. The one that was learnt goes with it.</summary>
        private void SaveSky()
        {
            SaveSeen();
            var cube = water.GetType().GetField("sky", Any).GetValue(water) as Texture; if (cube == null) { Say("no sky to save"); return; }
            UnityEngine.Rendering.AsyncGPUReadback.Request(cube, 0, 0, cube.width, 0, cube.height, 0, 6, TextureFormat.RGBA32, done =>
            {
                if (done.hasError) { Say("the sky could not be read"); return; }
                using (var o = new BinaryWriter(File.Create(Path.Combine(Folder, "sky.cube")))) { o.Write(done.width); for (int i = 0; i < 6; i++) o.Write(done.GetData<byte>(i).ToArray()); }
                Say($"sky saved, {done.width} px, {done.layerCount} faces");
            });
        }

        private IEnumerator Times(Vector3 bow, Vector3 at, params int[] limits)
        {
            large = new RenderTexture(2560, 1440, 24, RenderTextureFormat.ARGB32); large.Create();
            pixel = new Texture2D(1, 1, TextureFormat.RGB24, false);
            offset = bow; look = at;
            // Without a frame limit first: below full load the GPU lowers its clock and the numbers drift.
            foreach (int limit in limits)
            {
                Application.targetFrameRate = limit; string rate = limit < 0 ? "no limit" : limit + " fps";
                yield return RenderTime($"render, mod on, {rate}"); SetMod(false); yield return new WaitForSecondsRealtime(0.8f);
                yield return RenderTime($"render, mod off, {rate}"); SetMod(true); yield return new WaitForSecondsRealtime(3.5f);
            }
            Stats("final");
        }

        private Vector3d? shore;
        private static float Ground(Vector3d p) => BrilliantSkies.Ftd.Terrain.StaticTerrainAltitude.AltitudeForUniversalPosition(p);

        /// <summary>Find the steepest shore near the ship, moor the ship beside it and watch the waves arrive.</summary>
        private IEnumerator Shore()
        {
            var here = PlanetList.MainFrame.FramePositionToUniversalPosition(ship.myTransform.position); var best = here; float score = 0f; var clock = System.Diagnostics.Stopwatch.StartNew(); int looked = 0; Vector3 inland = Vector3.forward;
            Say($"terrain missing in this mode: {BrilliantSkies.Ftd.Terrain.TerrainReadiness.NoTerrainInThisMode}, ship at {here}");
            for (float r = 200f; r < 90000f && score < 1f && clock.Elapsed.TotalSeconds < 6; r += 160f)
                for (int i = 0, n = (int)(r / 30f); i < n; i++)
                {
                    float a = i * Mathf.PI * 2f / n; var p = here + new Vector3(Mathf.Sin(a) * r, 0f, Mathf.Cos(a) * r); looked++; float h = Ground(p); if (h < 2f || h > 90f) continue;
                    for (int k = 0; k < 8; k++)
                    {
                        // Walk down to the water and see how deep it is a little further out.
                        var d = new Vector3(Mathf.Sin(k * Mathf.PI / 4f), 0f, Mathf.Cos(k * Mathf.PI / 4f)); float s = 0f; while (s < 160f && Ground(p + d * s) > 0f) s += 8f; if (s >= 160f) continue;
                        float steep = Mathf.Min(-Ground(p + d * (s + 24f)), Ground(p + d * (s - 24f))) / 12f; if (steep > score) { score = steep; best = p + d * s; inland = -d; }
                    }
                }
            Say($"looked at {looked} places in {clock.Elapsed.TotalSeconds:F1} s, best shore {best}, steepness {score:F2}, inland {inland}"); if (score <= 0f) yield break;
            best = new Vector3d(best.x, 0, best.z); PlanetList.MainFrame.MoveFrame(new UniversalTransform(best, PlanetList.MainFrame.Coords.UniversalRotation)); yield return null; yield return null;
            var side = new Vector3(-inland.z, 0f, inland.x); var berth = PlanetList.MainFrame.UniversalPositionToFramePosition(best) - inland * 75f + side * 20f; berth.y = 2f; var turned = Quaternion.LookRotation(side);
            ship.myTransform.SetPositionAndRotation(berth, turned); if (ship.MyRigidbody != null) { ship.MyRigidbody.position = berth; ship.MyRigidbody.rotation = turned; ship.MyRigidbody.linearVelocity = Vector3.zero; }
            shore = best; Weather(1f); waves = 3f; speed = 0f; SetMod(true); offset = -inland * 55f + Vector3.up * 9f + side * 12f; look = inland * 12f + Vector3.up * 3f;
            for (int i = 0; i < 40 && !BrilliantSkies.Ftd.Terrain.TerrainReadiness.IsBuiltAround(best, 200f); i++) yield return new WaitForSecondsRealtime(0.25f);
            yield return new WaitForSecondsRealtime(7f); var scan = water.GetType().GetField("land", Any).GetValue(water); var heights = Pull<float[]>(scan, "Heights"); Say($"land map: {heights.Count(h => h > 0f)} cells of land, {heights.Count(h => h <= -59f)} unknown, terrain built {BrilliantSkies.Ftd.Terrain.TerrainReadiness.IsBuiltAround(best, 200f)}");
            for (int i = 0; i < 4; i++) { Shoot($"land-1-front{i}"); yield return new WaitForSecondsRealtime(0.6f); }
            SetMod(false); yield return null; yield return null; yield return null; Shoot("land-1-stock"); SetMod(true); yield return new WaitForSecondsRealtime(3f);
            offset = -inland * 22f - side * 45f + Vector3.up * 7f; look = side * 10f + Vector3.up * 2f; for (int i = 0; i < 3; i++) { yield return new WaitForSecondsRealtime(0.8f); Shoot($"land-2-along{i}"); }
            offset = -inland * 30f + Vector3.up * 110f; look = -inland * 28f; yield return new WaitForSecondsRealtime(1f); Shoot("land-3-above");
            // The ship half a kilometre away: now the camera leads, and the shore must still work.
            berth -= inland * 500f; ship.myTransform.SetPositionAndRotation(berth, turned); if (ship.MyRigidbody != null) { ship.MyRigidbody.position = berth; ship.MyRigidbody.rotation = turned; }
            offset = -inland * 55f + Vector3.up * 9f + side * 12f; look = inland * 12f + Vector3.up * 3f; yield return new WaitForSecondsRealtime(6f); heights = Pull<float[]>(scan, "Heights");
            Say($"land map with the ship far off: {heights.Count(h => h > 0f)} cells of land"); for (int i = 0; i < 2; i++) { Shoot($"land-4-far{i}"); yield return new WaitForSecondsRealtime(0.8f); }
        }

        private bool FlatSheet { get { var sea = ((BrilliantSkies.Environments.Oceans.Ocean)FtdEnvironmentManager.Instance.Ocean).Hydrofoam; var maker = sea.GetType().GetField("_meshes", Any).GetValue(sea); return maker.GetType().GetProperty("mBrimMesh", Any).GetValue(maker) is Mesh m && m != null; } }
        private bool StockHidden => Pull<bool>(water.GetType().GetField("stock", Any).GetValue(water), "Hidden");

        /// <summary>Everything that makes the mod start over or stand aside.</summary>
        private IEnumerator Switches(Vector3 bow, Vector3 at)
        {
            Weather(1f); speed = 15f; waves = 3f; offset = bow; look = at; SetMod(true); yield return new WaitForSecondsRealtime(5f);
            Shoot("shift-0-before"); yield return null;
            var main = typeof(UniMath).GetProperty("MainFrame").GetValue(null); var frame = (UniversalFrame)main.GetType().GetFields(Any).First(f => f.FieldType == typeof(UniversalFrame)).GetValue(main);
            var old = frame.Coords; frame.MoveFrame(new UniversalTransform(old.UniversalPosition + new Vector3d(700, 0, 900), old.UniversalRotation)); yield return null; yield return null;
            Shoot("shift-1-after"); yield return new WaitForSecondsRealtime(3f); Shoot("shift-2-later");
            string Flat() => $"its flat sheet {(FlatSheet ? "there" : "gone")}";
            Say($"above water: stock sea hidden={StockHidden}, {Flat()}");
            offset = new Vector3(30f, -9f, bow.z - 10f); yield return new WaitForSecondsRealtime(1.5f); Shoot("under"); Say($"under water: stock sea hidden={StockHidden}, {Flat()}");
            offset = bow; yield return new WaitForSecondsRealtime(1.5f); Say($"above again: stock sea hidden={StockHidden}, {Flat()}");
            // The same dive with and without the mod, and with the camera where the game wants it early in the frame.
            var deep = new Vector3(6f, -20f, bow.z - 60f); look = new Vector3(0f, 0f, bow.z - 26f);
            yield return Dive("dive-mod", bow, deep); stray = true; yield return Dive("dive-stray", bow, deep); SetMod(false); yield return Dive("dive-stock-stray", bow, deep); stray = false; yield return Dive("dive-stock", bow, deep); offset = bow; look = at;
            SetMod(false); yield return new WaitForSecondsRealtime(1f); Say($"mod off: stock sea hidden={StockHidden}, {Flat()}");
            var settings = Read("Settings"); var quality = settings.GetType().GetField("Quality", Any);
            for (int i = 0; i < 4; i++)
            {
                SetMod(false); yield return new WaitForSecondsRealtime(0.4f); quality.SetValue(settings, Enum.ToObject(quality.FieldType, i)); SetMod(true); yield return new WaitForSecondsRealtime(1f);
                var h = Host(); h.GetType().GetProperty("Timing").SetValue(h, true); Stats("start"); yield return new WaitForSecondsRealtime(3f); Shoot($"quality-{i}");
            }
        }

        private IEnumerator RenderTime(string name)
        {
            var h = Host(); if (h != null) h.GetType().GetProperty("Timing").SetValue(h, true);
            timings = new List<float>();
            yield return new WaitForSecondsRealtime(2.5f);
            var list = timings; timings = null; list.RemoveRange(0, Math.Min(10, list.Count)); list.Sort();
            Say($"{name}: {list.Count} renders at 2560x1440, craft={Read("ActiveCrafts")}, median {list[list.Count / 2]:F2} ms, p95 {list[(int)(list.Count * 0.95f)]:F2} ms, gpu={Read("GpuMs"):F2} | {(h == null ? "" : Pull<string>(h, "Timings"))}");
        }

        private IEnumerator Run()
        {
            Say($"device {SystemInfo.graphicsDeviceType} {SystemInfo.graphicsDeviceName}");
            for (int tries = 0; ship == null; tries++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                if (tries % 10 == 9) Say($"waiting: environment={FtdEnvironmentManager.Exists} camera={(Eye != null)}");
                PressPlay();
                // Leave the main menu first: it fights demo battles that would share the scene.
                if (!FtdEnvironmentManager.Exists || Eye == null) continue;
                if (menuAt == 0f) menuAt = Time.realtimeSinceStartup;
                float waited = Time.realtimeSinceStartup - menuAt;
                if (!asked && waited > 1.5f) { asked = true; Say("going to the designer"); new BrilliantSkies.Boot.Instructions.BootInstruction_GoToDesigner().Run(null); continue; }
                if (waited > 22f) { Say("the designer never became ready"); yield break; }
                if (!asked || waited < 3.5f || ModeChanger.Instance.IsChanging) continue;
                yield return new WaitForSecondsRealtime(1f);
                var load = new BrilliantSkies.Boot.Instructions.BootInstruction_LoadVehicle { FileToLoad = Path.Combine(Folder, "ship.blueprint") };
                load.Run(null);
                ship = load.C;
                if (ship == null) { Say("the ship did not load"); yield break; }
                yield return new WaitForSecondsRealtime(2f);
            }
            foreach (var m in Resources.FindObjectsOfTypeAll<MonoBehaviour>()) if (m.GetType().Name == "WaterDirector") water = m;
            // The blocks arrive some frames after the ship.
            for (int i = 0; i < 100 && !Built(); i++)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                if (i % 24 != 23) continue; // on a busy machine the designer can clear a ship that came too early. One that is only slow must not get a twin: they would sit in each other and explode
                bool there; lock (StaticConstructablesManager.LOCK) there = StaticConstructablesManager.Constructables.Contains(ship); if (there) continue;
                Say("loading the ship again"); var again = new BrilliantSkies.Boot.Instructions.BootInstruction_LoadVehicle { FileToLoad = Path.Combine(Folder, "ship.blueprint") }; again.Run(null); if (again.C != null) ship = again.C;
            }
            var size = ship.AllBasicsRestricted.GetSizeOfUsedSpace();
            var low = ship.AllBasicsRestricted.GetMin(); var high = ship.AllBasicsRestricted.GetMax();
            centre = new Vector3((low.x + high.x) * 0.5f, 0f, (low.z + high.z) * 0.5f);
            lock (StaticConstructablesManager.LOCK) Say($"ships in the game: {StaticConstructablesManager.Constructables.Count}");
            Say($"ship {ship.GetName()} blocks={ship.AllBasicsRestricted.GetNumberAliveBlocks()} size={size} timeScale={Time.timeScale} mod={(water != null)}");
            target = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32); target.Create();
            foreach (var c in Resources.FindObjectsOfTypeAll<Camera>()) Say($"camera {c.name} enabled={c.enabled} path={c.actualRenderingPath} main={c == Eye}");
            filming = true; Application.targetFrameRate = 60;

            float nose = size.z * 0.5f, beam = size.x * 0.5f;
            var bow = new Vector3(22f, 7f, nose + 20f);
            if (TimingOnly) { Weather(1f); speed = 15f; waves = 3f; SetMod(true); yield return Times(bow, new Vector3(0f, 1f, nose - 8f), -1, -1, -1, -1, -1, -1); yield break; }
            if (AtLand) { yield return Shore(); yield break; }
            if (Tall) { yield return Giants(nose, beam); yield break; }
            if (Rooms)
            {
                // Inside the hull, just above the sea and just below it, in a calm and in a swell that the ship drives through.
                bool under = false;
                void Note(string name) { Shoot(name); var e = Eye.transform.position; float sea = UniMath.MainFrame.GetWaterHeightAtFramePoint(FtdEnvironmentManager.Instance.GetCurrentWaveSettings(), e, QueryType.Full); under |= e.y < sea; Say($"{name}: eye {e.y - sea:F2} m above the wave there, picture: above={shownAbove} stock sea={shownStock}, since the last: {stockPictures} pictures with it, {others} by the game itself, {othersUnder} of those below water; game's dry box {Shader.GetGlobalVector("_Size")} at {Shader.GetGlobalVector("_Pos")}, fog {RenderSettings.fogDensity:F4}"); others = othersUnder = stockPictures = 0; }
                foreach (var (state, swell, pace) in Holed ? new[] { ("port", 2.5f, 6f), ("breach", 1f, 0f) } : new[] { ("calm", 1f, 0f), ("swell", 2.5f, 6f) })
                {
                    Bare(Holed || state == "swell");
                    // First a hole that only waves reach, then one that floods the hull.
                    if (Holed) { Weather(0.35f); waves = 1f; speed = 0f; SetMod(true); yield return new WaitForSecondsRealtime(4f); if (Board(state == "port" ? 1.4f : 0.4f)) { if (state == "port") { foreach (float z in new[] { -19f, 5f, -35f, -51f }) if (Hole(2f, z)) break; } else Hole(-2f, -51f); room = null; } }
                    Weather(0.35f); waves = swell; speed = pace; SetMod(true); offset = bow; look = new Vector3(0f, 1f, nose - 8f); yield return new WaitForSecondsRealtime(5f); Shoot($"{state}-0-outside");
                    foreach (var (at, up) in new[] { ("high", 1.4f), ("level", 0.4f), ("low", -1.2f) })
                    {
                        if (!Board(up)) continue; for (int i = 0; i < 4; i++) { yield return new WaitForSecondsRealtime(0.8f); Note($"{state}-{at}{i}"); }
                    }
                    SetMod(false); yield return new WaitForSecondsRealtime(1f); Note($"{state}-low-stock"); room = null; yield return new WaitForSecondsRealtime(0.5f); Shoot($"{state}-9-outside-stock");
                    if (state != "breach") continue;
                    // With the deck gone as well, from above: under way, and then stopped.
                    SetMod(true); Strip(-51, -30); offset = new Vector3(4f, 30f, -46f); look = new Vector3(0f, 0f, -40f); speed = 14f; waves = 2f; for (int i = 0; i < 3; i++) { yield return new WaitForSecondsRealtime(2f); Shoot($"breach-above{i}"); }
                    speed = 0f; waves = 1f; for (int i = 0; i < 2; i++) { yield return new WaitForSecondsRealtime(3f); Shoot($"breach-still{i}"); }
                }
                Say(under ? "the eye was below a wave at least once" : "the eye never was below a wave, so this proved nothing");
                yield break;
            }
            if (Checks) { yield return Switches(bow, new Vector3(0f, 1f, nose - 8f)); yield break; }
            foreach (var (label, badness, pace, height) in new[] { ("moderate", 0.35f, 12f, 1.5f), ("storm", 1f, 15f, 3f) }.Skip(Quick ? 1 : 0))
            {
                Weather(badness); speed = pace; waves = height; offset = bow; look = new Vector3(0f, 1f, nose - 8f);
                SetMod(false); yield return new WaitForSecondsRealtime(4f);
                Shoot(label + "-1-off");
                SetMod(true); yield return new WaitForSecondsRealtime(4f);
                for (int i = 0; i < 4; i++) { Shoot($"{label}-2-bow{i}"); yield return new WaitForSecondsRealtime(0.7f); }
                // Low beside the bow, so that its spray stands against the open sky.
                offset = new Vector3(beam * 0.4f + 9f, 3f, nose - 14f); look = new Vector3(beam * 0.2f, 6f, nose + 3f); for (int i = 0; i < 3; i++) { yield return new WaitForSecondsRealtime(0.7f); Shoot($"{label}-2-sky{i}"); } offset = bow; look = new Vector3(0f, 1f, nose - 8f); yield return new WaitForSecondsRealtime(0.5f);
                // From below, looking up along the hull at its bow wave.
                offset = new Vector3(6f, -20f, nose - 38f); look = new Vector3(0f, 0f, nose - 4f); for (int i = 0; i < 3; i++) { yield return new WaitForSecondsRealtime(0.8f); Shoot($"{label}-2-below{i}"); } offset = bow; look = new Vector3(0f, 1f, nose - 8f); yield return new WaitForSecondsRealtime(0.5f);
                // The same moment with the game's own sea, to compare wave shape and colours.
                SetMod(false); yield return null; yield return null; yield return null; Shoot(label + "-2-bow-stock"); SetMod(true); yield return new WaitForSecondsRealtime(3f);
                offset = new Vector3(9f, 15f, nose - 45f); look = new Vector3(0f, 2f, nose - 12f);
                for (int i = 0; i < 2; i++) { yield return new WaitForSecondsRealtime(0.8f); Shoot($"{label}-3-deck{i}"); }
                offset = new Vector3(beam + 24f, 6f, nose - 25f); look = new Vector3(0f, 1f, nose - 30f);
                for (int i = 0; i < 2; i++) { yield return new WaitForSecondsRealtime(0.8f); Shoot($"{label}-4-side{i}"); }
                // Along both sides, where the wet part of the hull is seen at a shallow angle.
                offset = new Vector3(beam + 7f, 7f, -nose * 0.35f); look = new Vector3(beam - 2f, 0f, nose * 0.6f); yield return new WaitForSecondsRealtime(0.5f); Shoot(label + "-4-skim0");
                offset = new Vector3(-beam - 7f, 7f, -nose * 0.35f); look = new Vector3(-beam + 2f, 0f, nose * 0.6f); yield return new WaitForSecondsRealtime(0.5f); Shoot(label + "-4-skim1");
                offset = new Vector3(-beam - 5f, 5f, nose * 0.35f); look = new Vector3(-beam * 0.4f, 0f, nose * 0.95f); yield return new WaitForSecondsRealtime(0.5f); Shoot(label + "-4-skim2");
                offset = new Vector3(0f, 85f, -1f); look = new Vector3(0f, 0f, 1f);
                yield return new WaitForSecondsRealtime(0.3f); Shoot(label + "-5-above"); SaveMap(); SaveSky();
                // The way players look at a ship while they build it: from high up, in a light swell.
                waves = 1.6f; speed = 1f; offset = new Vector3(70f, 80f, nose + 70f); look = new Vector3(5f, 0f, 10f); yield return new WaitForSecondsRealtime(4f); Shoot(label + "-6-high0"); yield return new WaitForSecondsRealtime(1.5f); Shoot(label + "-6-high1");
                // The game or the player puts the ship elsewhere, first at once and then sliding. Nothing may stay behind on the water.
                waves = 1f; speed = 0f; offset = new Vector3(0f, 170f, -1f); look = Vector3.zero; if (ship.MyRigidbody != null) ship.MyRigidbody.linearVelocity = Vector3.zero; yield return new WaitForSecondsRealtime(6f); Shoot(label + "-7-moored");

                void Put(Vector3 by) { var to = ship.myTransform.position + by; ship.myTransform.position = to; if (ship.MyRigidbody != null) { ship.MyRigidbody.position = to; ship.MyRigidbody.linearVelocity = Vector3.zero; } }
                Put(new Vector3(45f, 0f, 30f)); yield return new WaitForSecondsRealtime(0.5f); Shoot(label + "-7-moved0"); yield return new WaitForSecondsRealtime(1.5f); Shoot(label + "-7-moved1");
                for (float slid = 0f; slid < 45f;) { float by = 25f * Time.deltaTime; slid += by; Put(new Vector3(-by, 0f, 0f)); yield return null; }
                Shoot(label + "-7-slid0"); yield return new WaitForSecondsRealtime(1.5f); Shoot(label + "-7-slid1");
                // Eight metres down, seen from under water and from above, then up again.
                float deep = -8f - ship.AllBasicsRestricted.GetMax().y; offset = new Vector3(beam + 22f, 4f, nose - 14f); look = new Vector3(0f, 4f, nose - 34f);
                int stage = 0; // the game's own view under water first, to tell its faults from ours
                for (float t = 0f; t < 5f; t += Time.deltaTime) { Put(new Vector3(0f, deep - ship.myTransform.position.y, 0f)); if (stage == 0 && t > 1.5f) { SetMod(false); stage = 1; } if (stage == 1 && t > 2.2f) { Shoot(label + "-8-under-stock"); SetMod(true); stage = 2; } if (t > 4f && offset.y < 40f) { Shoot(label + "-8-under"); offset = new Vector3(45f, 55f, nose + 30f); look = Vector3.zero; } yield return null; }
                Shoot(label + "-8-over"); for (float t = 0f; t < 2f; t += Time.deltaTime) { Put(new Vector3(0f, (deep * (1f - t / 2f)) - ship.myTransform.position.y, 0f)); yield return null; }
                yield return new WaitForSecondsRealtime(1f); Shoot(label + "-8-up"); speed = pace;
            }
            // Once straight to the window, as a player sees it.
            offset = bow; look = new Vector3(0f, 1f, nose - 8f); onScreen = true; yield return new WaitForSecondsRealtime(0.6f);
            Shoot("window"); onScreen = false;
            if (Quick) yield break;
            yield return Times(bow, new Vector3(0f, 1f, nose - 8f), -1, -1, 60);
        }
    }
}
