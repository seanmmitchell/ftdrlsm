// Runs the GPU water on its own device with a test ship and saves pictures. Same code and shaders as in the game.
// Lab <shader folder> <lab shader folder> <output folder> [scene=storm|moderate|calm|stopped] [seconds=12] [views=bow,deck,side,above] [map=file] [size=1600x900]
// There are more options and views: look for Opt and for the names of the views below.
using System.IO.Compression;
using System.Numerics;
using FtdWaterRealism.Core;
using FtdWaterRealism.Gpu;

unsafe
{
    string shaders = args[0], labShaders = args[1], output = args[2]; string Opt(string k, string d) => args.Skip(3).Select(a => a.Split('=', 2)).FirstOrDefault(a => a[0] == k)?[1] ?? d;
    Directory.CreateDirectory(output); string scene = Opt("scene", "storm"); float seconds = float.Parse(Opt("seconds", "12")); var views = Opt("views", "bow,deck,side,above").Split(',');
    var wh = Opt("size", "1600x900").Split('x').Select(int.Parse).ToArray(); int W = wh[0], H = wh[1];
    (float amp, float speed) = scene switch { "calm" => (0.4f, 8f), "moderate" => (1.5f, 12f), "stopped" => (3f, 0f), _ => (3f, 15f) };
    amp = float.Parse(Opt("amp", amp.ToString())); speed = float.Parse(Opt("speed", speed.ToString()));

    bool cpu = Opt("cpu", "0") == "1"; // for when someone is using the graphics card. Takes half the processor at low priority
    if (cpu) { var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle; int cores = Math.Max(Environment.ProcessorCount / 2, 1); me.ProcessorAffinity = (nint)(((1L << cores) - 1) << (Environment.ProcessorCount - cores)); }
    GpuDevice g; try { g = GpuDevice.Create(Opt("debug", "0") == "1", cpu); } catch (GpuException e) { Console.WriteLine(e.Message); return 1; }
    byte[] Code(string n) => File.ReadAllBytes(Path.Combine(File.Exists(Path.Combine(shaders, n + ".cso")) ? shaders : labShaders, n + ".cso"));
    Func<int, int, float> hash = (x, y) => { float v = 101f * (727.123f * x + 659.827f * y); return v - MathF.Floor(v); };
    var table = new float[256]; for (int i = 0; i < 256; i++) table[i] = hash(i & 15, i >> 4);
    var waves = new WaveField(hash); var sea = new WaveState { Amplitude = amp, Frequency = float.Parse(Opt("freq", "1")), Chop = float.Parse(Opt("chop", "2")), Smooth = float.Parse(Opt("smooth", "2")), Speed = float.Parse(Opt("rate", "0.3")), Octaves = int.Parse(Opt("octaves", "2")), Cos = float.Parse(Opt("cos", "0")), Sin = MathF.Sqrt(1 - MathF.Pow(float.Parse(Opt("cos", "0")), 2)), Scale = 1f, Time = 11f };
    var options = new WaterOptions { Grid = int.Parse(Opt("grid", "512")), Drops = int.Parse(Opt("drops", "65536")), DeckCells = int.Parse(Opt("deck", "400000")) }; float lift = float.Parse(Opt("lift", "0")); // metres the ship is held above the water
    var water = new WaterGpu(g, options, Code, table); water.Clock.Enabled = true;
    var map = Opt("map", "") is { Length: > 0 } file ? Load(file) : Ship(int.Parse(Opt("beam", "20")), int.Parse(Opt("length", "120")), 4f, 10); float list = float.Parse(Opt("list", "0")) / 57.3f, tilt = 0f; // list=6: from the start the ship heels over by 6 degrees more every second, up to 25, and rights itself again
    var body = new CraftBody(g, map, options.DeckCells);
    Console.WriteLine($"map {map.Width}x{map.Length}, deck grid {map.Width * (int)(map.Size / 0.25f)}..., edges {map.Edges.Length}");

    var blockVs = g.VertexShader(Code("BlockVertex")); var blockPs = g.PixelShader(Code("BlockPixel")); var skyVs = g.VertexShader(Code("SkyVertex")); var skyPs = g.PixelShader(Code("SkyPixel"));
    var solid = g.Blend(0, 0); var write = g.DepthState(true, true, 7); var none = g.DepthState(false, false, 8); var both = g.Raster(1); var linear = g.Sampler(true, 1);
    var colour = g.Texture(W, H, Format.Rgba8, target: true); var depth = g.Texture(W, H, Format.R32F, depth: true); var craftCb = g.Constants(sizeof(CraftData)); var frameCb = g.Constants(sizeof(FrameData));

    // An island in the way of the waves: a steep rock with a gentler side.
    DeckMap? rock = null; CraftBody? rockBody = null; var rockAt = new Vector3(62, 0, 78); float[]? land = null;
    if (Opt("land", "0") == "1")
    {
        float Rough(float x, float z) => MathF.Sin(x * 0.31f + 1) * MathF.Cos(z * 0.27f) * 2.2f + MathF.Sin(x * 0.83f + z * 0.6f) * 1.1f + MathF.Sin(z * 1.7f - x * 1.1f) * 0.5f;
        float Height(float x, float z) { x -= rockAt.X; z -= rockAt.Z; float r = MathF.Sqrt(x * x + z * z * 0.7f) / 24f; return Math.Clamp((1f - r) * (x > 6 ? 16f : 34f) + Rough(x, z), -20f, 15f + Rough(z, x)); }
        int n = 72; var top = new float[n * n]; var low = new float[n * n]; for (int i = 0; i < n * n; i++) { top[i] = Height(i % n - n / 2 + rockAt.X, i / n - n / 2 + rockAt.Z); low[i] = -22; if (top[i] < -19 || i % n is 0 or 71 || i / n is 0 or 71) top[i] = DeckMap.Empty; }
        rock = new DeckMap(n, n, 1f, -n / 2f, -n / 2f, top, low); rockBody = new CraftBody(g, rock, options.DeckCells);
        land = new float[128 * 128]; for (int z = -64; z < 64; z++) for (int x = -64; x < 64; x++) land[(z & 127) * 128 + (x & 127)] = Height((x + 0.5f) * 4, (z + 0.5f) * 4);
    }
    Half[]? sky = Opt("sky", "") is { Length: > 0 } cube ? Sky(cube) : null; bool skySet = false; // six faces saved by the probe, or the map that the mod has learnt
    var input = new FrameInput { DrawSea = true, DrawDeck = Opt("sheet", "1") == "1", DrawSpray = Opt("spray", "1") == "1" };
    var sunDir = Vector3.Normalize(new Vector3(0.45f, float.Parse(Opt("sun", "0.55")), 0.6f)); float time = 0f, dt = 1f / 60f; sea.Time = float.Parse(Opt("start", "0")); var pos = new Vector3(0, 0, 0); float heave = 0, heaveV = 0, pitch = 0, pitchV = 0, roll = 0, rollV = 0; Pose pose = Pose.Level(0f);
    float half = map.Length * map.Size * 0.42f, beam = MathF.Max(map.Width * map.Size * 0.3f, 4f);

    void Move()
    {
        time += dt; sea.Time += dt; pos.Z += speed * dt; if (list != 0) tilt = 0.44f * MathF.Sin(time * list / 0.44f);
        // Float on the mean of what lies under the hull, with lag, as a heavy ship does.
        float y = 0, py = 0, ry = 0, pw = 0, rw = 0; for (int i = -4; i <= 4; i++) for (int k = -1; k <= 1; k++) { float a = i / 4f * half, b = k * beam, h = waves.Height(sea, pos.X + b, pos.Z + a); y += h / 27; py += h * a; pw += a * a; ry += h * b; rw += b * b; }
        float wantPitch = MathF.Atan(py / pw), wantRoll = MathF.Atan(ry / rw) * 0.6f;
        heaveV += ((y - heave) * 2.2f - heaveV * 1.0f) * dt; heave += heaveV * dt; pitchV += ((wantPitch - pitch) * 2.0f - pitchV * 0.8f) * dt; pitch += pitchV * dt; rollV += ((wantRoll - roll) * 1.4f - rollV * 0.8f) * dt; roll += rollV * dt;
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitch) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll + tilt); Vector3 r = Vector3.Transform(Vector3.UnitX, q), u = Vector3.Transform(Vector3.UnitY, q), f = Vector3.Transform(Vector3.UnitZ, q);
        pose = new Pose { Px = pos.X, Py = heave + lift, Pz = pos.Z, Rx = r.X, Ry = r.Y, Rz = r.Z, Ux = u.X, Uy = u.Y, Uz = u.Z, Fx = f.X, Fy = f.Y, Fz = f.Z };
    }

    (Vector3 eye, Vector3 at, float fov) View(string v)
    {
        Vector3 P(float x, float y, float z) => new(pose.WorldX(x, y, z), pose.WorldY(x, y, z), pose.WorldZ(x, y, z)); float L = map.Length * map.Size * 0.5f; var b = new Vector3(pos.X, 0, pos.Z);
        Vector3 Dry(Vector3 e) { e.Y = MathF.Max(e.Y, waves.Height(sea, e.X, e.Z) + 1.5f); return e; } // never under water
        // Cameras that ride on the waves: so high above the water they stand on, looking at the water some way off. For seas as high as houses.
        Vector3 Sea(float x, float z, float up) => new(b.X + x, waves.Height(sea, b.X + x, b.Z + z) + up, b.Z + z);
        return v switch
        {
            "face" => (Sea(70, 60, 7), Sea(70, 110, 4), 60), "face2" => (Sea(-60, 20, 5), Sea(-110, 40, 3), 60), "slope" => (Sea(60, -20, 9), Sea(75, 5, 0), 60), "aboard" => (P(-16, 20, -30), P(4, 3, 18), 60), "abeam" => (P(38, 12, 24), P(0, 2, 4), 60), "fall" => (Dry(P(24, 1, 26)), P(9, 1, 12), 55), "fall2" => (Dry(P(-26, 5, -8)), P(-9, 0, 6), 55), "fall3" => (Dry(P(-17, 0, 14)), P(-9, -1, 24), 60), "stern" => (Dry(P(-14, 3, -L - 16)), P(0, 1, -L), 55),
            "bow" => (b + new Vector3(26, 9, L + 22), P(0, 3, L * 0.55f), 50), "deck" => (P(-2, 13, L * 0.05f), P(0, 2, L * 0.8f), 60), "side" => (b + new Vector3(45, 6, L * 0.55f), P(0, 2, L * 0.4f), 50),
            "above" => (P(0, 70, 5), P(0, 0, 6), 60), "wreck" => (b + new Vector3(44, 34, -L * 0.75f), b + new Vector3(2, -2, 4), 52), "near" => (b + new Vector3(26, 17, -16), b + new Vector3(2, -2, 12), 55), "high" => (b + new Vector3(70, 75, 95), b + new Vector3(12, 0, 5), 60), "map" => (b + new Vector3(0, 230, -1), b, 60), "under" => (P(24, 3, 30), P(-2, 8, 2), 70), "skim" => (P(-17, 7, -22), P(-9, 1, 34), 48), "skim2" => (P(17, 7, -22), P(9, 1, 34), 48), "patch" => (b + new Vector3(75, 48, 20), b + new Vector3(80, 0, 62), 60), "shore" => (rockAt + new Vector3(38, 9, -40), rockAt + new Vector3(4, 3, 0), 55), "rock" => (rockAt + new Vector3(12, 7, -52), rockAt + new Vector3(4, 4, 0), 50), "lee" => (rockAt + new Vector3(-50, 14, 40), rockAt, 60), "chart" => (rockAt + new Vector3(0, 95, -1), rockAt, 60), "wake" => (b + new Vector3(30, 28, -L - 35), P(0, 0, 0), 55), "close" => (P(-6f, 9f, L * 0.55f), P(5f, 3, L * 0.85f), 60), "sea" => (b + new Vector3(60, 7, 40), b + new Vector3(200, 0, 260), 60), _ => (b + new Vector3(18, 5, L * 0.8f), P(8, 2, L * 0.55f), 50)
        };
    }

    void Frame(string view, bool simulate, bool draw)
    {
        var (eye, at, fov) = View(view); Vector3 f = Vector3.Normalize(at - eye), up0 = MathF.Abs(f.Y) > 0.98f ? Vector3.UnitZ : Vector3.UnitY, r = Vector3.Normalize(Vector3.Cross(up0, f)), u = Vector3.Cross(f, r); float t = MathF.Tan(fov * MathF.PI / 360), n = 0.1f, far = 12000f, k = n / (far - n);
        float sy = 1 / t, sx = sy * H / W; // rows of clip = M * p, stored by column
        var M = new Matrix4x4(r.X * sx, u.X * sy, -f.X * k, f.X, r.Y * sx, u.Y * sy, -f.Y * k, f.Y, r.Z * sx, u.Z * sy, -f.Z * k, f.Z, -Vector3.Dot(r, eye) * sx, -Vector3.Dot(u, eye) * sy, Vector3.Dot(f, eye) * k + n * far / (far - n), -Vector3.Dot(f, eye));
        Matrix4x4.Invert(M, out var inv); ref var d = ref input.Data; d.ViewProj = *(F44*)&M; d.InvViewProj = *(F44*)&inv;
        float day = Math.Clamp(sunDir.Y * 2.2f, 0.05f, 1f); d.Eye = new(eye.X, eye.Y, eye.Z, time); d.Sun = new(sunDir.X, sunDir.Y, sunDir.Z, 1); d.Light(new(0.302f * day, 0.283f * day, 0.248f * day, 0), new(0.725f * day, 0.725f * day, 0.725f * day, 0)); // the game's noon
        d.Fog = new(0.736f * day, 0.669f * day, 0.672f * day, -0.00037f); // negative: squared, as in the game
        d.Wave = new(sea.Amplitude, sea.Frequency, sea.Chop, sea.Time); d.WaveB = new(sea.Smooth, sea.Speed, sea.Octaves, 0); d.WaveDir = new(sea.Cos, sea.Sin, 0, 0); d.SeaPlane = new(0, 0, 0, Math.Clamp((amp - 1f) * 0.3f, 0, 1)); d.Body = new(0.002f, 0.062f, 0.094f, 7f);
        d.Hull = new(pos.X, heave, pos.Z, map.Length * map.Size * 0.9f); d.Berth = new(pose.Fx, pose.Fz, map.Width * map.Size * 0.5f, map.Length * map.Size * 0.5f); d.DryPos = new(0, -9999, 0, 0); d.DrySize = default; d.DryTurn = new F44 { A = new(1, 0, 0, 0), B = new(0, 1, 0, 0), C = new(0, 0, 1, 0), D = new(0, 0, 0, 1) }; d.Screen = new(W, H, 1f / W, 1f / H);
        input.Land = land; input.LandCells = 128; input.LandSize = 4; input.LandVersion = 1;
        input.DrawSea = eye.Y > waves.Height(sea, eye.X, eye.Z); // from below the game draws its own
        input.Crafts[0] = body; input.Poses[0] = pose; input.Seconds = simulate ? dt : 0; input.WaveTimeOld = sea.Time - dt;
        var target = GpuDevice.TargetOf(colour, depth); g.Default(); water.Clock.Begin(); if (simulate) water.Simulate(input);
        if (draw)
        {
            g.Targets(colour, depth); g.ClearDepth(depth, 0); var fd = d; if (sky == null || !skySet) water.Reflect(null, ref fd); if (sky != null && !skySet) { skySet = true; fixed (Half* p = sky) g.Update(water.SkyMap, p, 256 * 8); g.Mips(water.SkyMap); } g.Upload(frameCb, d); g.Constant(0, frameCb);
            var cd = new CraftData { Map = new(map.OriginX, map.OriginZ, map.Size, 1), Cells = new(map.Width, map.Length, 0, 0) }; cd.Set(pose, pose); g.Upload(craftCb, cd); g.Constant(1, craftCb); g.Sampler(1, linear);
            g.Targets(colour, depth); g.PsRead(1, water.SkyMap); g.Pipeline(skyVs, skyPs, solid, none, both); g.Draw(3); g.PsRead(1, null);
            g.VsRead(0, body.Shape); g.Pipeline(blockVs, blockPs, solid, write, both); g.Draw(36, map.Width * map.Length); g.VsRead(0, null);
            if (rock != null) { cd = new CraftData { Map = new(rock.OriginX, rock.OriginZ, rock.Size, 1), Cells = new(rock.Width, rock.Length, 0, 0) }; var still = Pose.Level(0f); still.Px = rockAt.X; still.Pz = rockAt.Z; cd.Set(still, still); g.Upload(craftCb, cd); g.VsRead(0, rockBody!.Shape); g.Draw(36, rock.Width * rock.Length); g.VsRead(0, null); }
            water.Clock.Mark("lab scene"); if (Opt("off", "0") != "1") { water.Draw(input, target); water.Finish(input, target, false); }
        }
        water.Clock.End();
    }

    int frames = (int)(seconds * 60); var clock = System.Diagnostics.Stopwatch.StartNew(); double peak = 0;
    var jump = Opt("jump", "").Split('/', StringSplitOptions.RemoveEmptyEntries).Select(float.Parse).ToArray(); // jump=2/50/40: after 2 seconds the ship is suddenly 50 m to starboard and 40 m ahead, as when the game moves it
    float slide = float.Parse(Opt("slide", "0")); // metres per second to starboard
    var rise = Opt("rise", "").Split('/', StringSplitOptions.RemoveEmptyEntries).Select(float.Parse).ToArray(); // the same upwards, as when a ship comes up through a wave
    // sink=3/0.6/-4: after 3 seconds the ship goes down at 0.6 m/s until it is held 4 m lower. wreck=0.8: every 0.8 seconds it loses a few blocks and gets a new hull, as when it breaks up.
    var sink = Opt("sink", "").Split('/', StringSplitOptions.RemoveEmptyEntries).Select(float.Parse).ToArray(); float wreck = float.Parse(Opt("wreck", "0")); var dice = new Random(5); var top0 = map.Top.ToArray(); var low0 = map.Bottom.ToArray();
    for (int i = 0; i < frames; i++)
    {
        if (jump.Length == 3 && i == (int)(jump[0] * 60)) { pos.X += jump[1]; pos.Z += jump[2]; }
        pos.X += slide * dt; if (sink.Length == 3 && i > sink[0] * 60) lift = MathF.Max(lift - sink[1] * dt, sink[2]);
        if (rise.Length == 3 && i > rise[0] * 60) lift = MathF.Min(lift + rise[1] * dt, rise[2]);
        if (wreck > 0 && i % (int)(wreck * 60) == 30)
        {
            for (int k = 0; k < 5; k++) { int cx = dice.Next(map.Width), cz = dice.Next(map.Length), r = dice.Next(1, 8); for (int z = Math.Max(cz - r, 0); z <= Math.Min(cz + r, map.Length - 1); z++) for (int x = Math.Max(cx - r, 0); x <= Math.Min(cx + r, map.Width - 1); x++) { int at = z * map.Width + x; if (top0[at] <= DeckMap.Empty || dice.Next(3) == 0) continue; if (dice.Next(3) == 0) { top0[at] = DeckMap.Empty; low0[at] = 0; } else top0[at] = MathF.Max(top0[at] - dice.Next(1, 6), low0[at] + 1); } }
            map = new DeckMap(map.Width, map.Length, map.Size, map.OriginX, map.OriginZ, top0, low0); var old = body; body = new CraftBody(g, map, options.DeckCells); body.Inherit(old); // the same ship, as in the game
        }
        Move(); bool last = i >= frames - 40; Frame(views[i % views.Length], true, last && !cpu || i % 30 == 0); g.Flush();
        if (i % 60 == 59) { double v = Volume(); peak = Math.Max(peak, v); if (i % 180 == 179) Console.WriteLine($"{time,5:F1}s heave {heave,5:F2} pitch {pitch * 57.3f,5:F1} on deck {v,6:F0} m3 drops {BitConverter.ToInt32(g.ReadBack(water.Counters, 4), 20)}+{BitConverter.ToInt32(g.ReadBack(water.Counters, 4), 36)} {Range()}"); }
    }
    Console.WriteLine($"{frames} steps in {clock.Elapsed.TotalSeconds:F1} s, peak {peak:F0} m3, removed 0x{g.RemovedReason:X}");
    if (Opt("tex", "0") == "1") { Png(Path.Combine(output, "tex-spray.png"), g.ReadBack(water.SprayTexture, 4), 1024, 1024); Png(Path.Combine(output, "tex-foam.png"), g.ReadBack(water.FoamTexture, 4), 1024, 1024); }
    int shots = int.Parse(Opt("shots", "1")); float gap = float.Parse(Opt("gap", "0.7"));
    for (int s = 0; s < shots; s++)
    {
        foreach (var v in views) { Frame(v, false, true); Png(Path.Combine(output, shots > 1 ? $"{scene}-{v}-{s}.png" : $"{scene}-{v}.png"), g.ReadBack(colour, 4), W, H); }
        if (s < shots - 1) for (int i = 0; i < gap * 60; i++) { Move(); Frame(views[0], true, false); }
    }
    for (int i = 0; i < (cpu ? 1 : 60); i++) { Move(); Frame(views[0], true, true); }
    Console.WriteLine("GPU ms: " + string.Join("  ", water.Clock.Ms.Where(p => p.Key != "").Select(p => $"{p.Key} {p.Value:F3}")) + $"  | water total {water.Clock.Ms.Where(p => p.Key is not ("" or "lab scene")).Sum(p => p.Value):F3} at {W}x{H}");
    return 0;

    double Volume() { var b = g.ReadBack(WaterGpu.DeckOf(body), 16); double v = 0; for (int i = 0; i < b.Length; i += 16) v += BitConverter.ToSingle(b, i); float c = map.Size / body.Fine; return v * c * c; }
    string Range() { var b = g.ReadBack(water.Around, 8); float lo = 9, hi = -9, white = 0; for (int i = 0; i < b.Length; i += 8) { float h = (float)BitConverter.ToHalf(b, i); white += (float)BitConverter.ToHalf(b, i + 6) * 8 / b.Length; lo = MathF.Min(lo, h); hi = MathF.Max(hi, h); } return $"ship waves {lo:F2}..{hi:F2} m, foam {white:F2}, white on deck {Deck():F2}"; }
    // How white the water on deck is, on average over the wet part.
    double Deck() { var b = g.ReadBack(WaterGpu.DeckOf(body), 16); double v = 0, n = 0; for (int i = 0; i < b.Length; i += 16) if (BitConverter.ToSingle(b, i) > 0.01f) { v += BitConverter.ToSingle(b, i + 12); n++; } return n > 0 ? v / n : 0; }
}

// A cube of RGBA8 faces, in Direct3D's order, as the 256 x 128 map that reflections use. In light, not gamma.
static Half[] Sky(string file)
{
    using var r = new BinaryReader(File.OpenRead(file)); var o = new Half[256 * 128 * 4];
    if (r.BaseStream.Length == o.Length * 2) { for (int i = 0; i < o.Length; i++) o[i] = r.ReadHalf(); return o; } // the map as the mod learnt it
    int n = r.ReadInt32(); var b = r.ReadBytes(n * n * 24);
    for (int y = 0; y < 128; y++) for (int x = 0; x < 256; x++)
    {
        float a = ((x + 0.5f) / 256 - 0.5f) * 2 * MathF.PI, e = MathF.Abs(0.5f - (y + 0.5f) / 128) * MathF.PI, haze = 0.9f * MathF.Exp(-MathF.Sin(e) * 7); var d = new Vector3(MathF.Sin(a) * MathF.Cos(e), MathF.Sin(e), MathF.Cos(a) * MathF.Cos(e)); var m = Vector3.Abs(d); int f; float u, v, w;
        if (m.X >= m.Y && m.X >= m.Z) { f = d.X > 0 ? 0 : 1; w = m.X; u = d.X > 0 ? -d.Z : d.Z; v = -d.Y; } else if (m.Y >= m.Z) { f = d.Y > 0 ? 2 : 3; w = m.Y; u = d.X; v = d.Y > 0 ? d.Z : -d.Z; } else { f = d.Z > 0 ? 4 : 5; w = m.Z; u = d.Z > 0 ? d.X : -d.X; v = -d.Y; }
        int px = Math.Clamp((int)((u / w * 0.5f + 0.5f) * n), 0, n - 1), py = Math.Clamp((int)((v / w * 0.5f + 0.5f) * n), 0, n - 1), at = ((f * n + py) * n + px) * 4;
        for (int c = 0; c < 3; c++) o[(y * 256 + x) * 4 + c] = (Half)float.Lerp(MathF.Pow(b[at + c] / 255f, 2.2f), c == 0 ? 0.736f : c == 1 ? 0.669f : 0.672f, haze); // as Hazed in Water.hlsl
        o[(y * 256 + x) * 4 + 3] = (Half)1f;
    }
    return o;
}

static DeckMap Load(string file)
{
    using var r = new BinaryReader(File.OpenRead(file)); int w = r.ReadInt32(), l = r.ReadInt32(); float s = r.ReadSingle(), x = r.ReadSingle(), z = r.ReadSingle(); var t = new float[w * l]; var b = new float[w * l];
    for (int i = 0; i < t.Length; i++) t[i] = r.ReadSingle(); for (int i = 0; i < b.Length; i++) b[i] = r.ReadSingle(); return new DeckMap(w, l, s, x, z, t, b);
}

static DeckMap Ship(int beam, int length, float freeboard, int rake)
{
    int W = beam + 2, L = length + 2; var top = new float[W * L]; var bottom = new float[W * L]; Array.Fill(top, DeckMap.Empty);
    for (int z = 1; z <= length; z++)
    {
        float t = z / (float)length, half = beam * 0.5f * MathF.Min(1f, MathF.Min((1f - t) * 3.2f + 0.08f, 0.6f + t * 4f));
        for (int x = 1; x <= beam; x++)
        {
            float off = MathF.Abs(x - (beam + 1) * 0.5f); if (off > half) continue;
            float up = t > 0.35f && t < 0.52f && off < beam * 0.28f ? 7f : t > 0.40f && t < 0.46f && off < beam * 0.15f ? 14f : t > 0.62f && t < 0.7f && off < 3.2f ? 3f : t > 0.18f && t < 0.26f && off < 3.2f ? 3f : 0f;
            if (t > 0.40f && t < 0.46f && off < beam * 0.15f) up = 14f; if (t >= 0.7f && t < 0.79f && MathF.Abs(off - 1.5f) < 0.6f) up = 2f; bool rail = off > half - 1f && t > 0.86f;
            top[z * W + x] = freeboard + up + (t > 0.86f ? 1f : 0f) + (rail ? 1f : 0f); bottom[z * W + x] = z > length - rake ? MathF.Round(-5f + (z - length + rake) * (freeboard + 4f) / rake) : -5f + MathF.Max(0, off - half + 2);
        }
    }
    return new DeckMap(W, L, 1f, -(beam + 1) / 2f, -(length + 1) / 2f, top, bottom);
}

static void Png(string path, byte[] rgba, int w, int h)
{
    using var raw = new MemoryStream(); using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true)) for (int y = 0; y < h; y++) { z.WriteByte(0); for (int x = 0; x < w; x++) z.Write(rgba, (y * w + x) * 4, 3); }
    using var f = File.Create(path); f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    void Chunk(string type, byte[] data) { var all = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray(); uint c = ~0u; foreach (var b in all) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1; } Span<byte> n = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); f.Write(n); f.Write(all); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~c); f.Write(n); }
    var head = new byte[13]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h); head[8] = 8; head[9] = 2; Chunk("IHDR", head); Chunk("IDAT", raw.ToArray()); Chunk("IEND", []);
}
