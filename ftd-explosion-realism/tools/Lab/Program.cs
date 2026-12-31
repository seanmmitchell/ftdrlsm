// Runs the real GPU code on the processor, without the game, and saves a strip of pictures over time.
// Lab <shader folder> <lab shader folder> <output folder> [options]
//   scene=big        air big breach sea deep volley fight barrage deck magazine sealed land night inside, fires burning blaze burningnight ember, smoke salvo generator funnel jet,
//                    and pieces, which has options of its own (PieceLab.cs). Lab.sh also takes a list, or all: every blast but fight and barrage, no fires, smoke or pieces
//   until=seconds    from then on nothing burns any more (scenes burning, blaze, burningnight, ember)
//   times=0.03,0.1,0.3,1,3,6   size=640x400 (of one picture)   quality=High   seed=1   one=1 (also saves each picture by itself)   name=file name
//   blast=metres     cause=Shell|Flak|Magazine|Fuel|Nuke        wind=x,z   damp=0.7   sail=m/s (the ship moves ahead)
//   sun=noon|low|night|dull|clear, or height,bearing in degrees   sea=0 (level of the sea)
//   intensity=1 (the setting of that name)
//   close=1 (three times nearer)   away=1.0 (times the distance)   eye=x,y,z   look=x,y,z   fov=50
//   flip=1 (drawn upside down, as the game does into some targets, and turned back when saved: must look the same)
//   solid=0 (as if hulls were not told apart from the sea)   amp=1 (height of the waves that the mod is told of. With solid=0 it decides how high a deck can still pass for the sea)
//   storm=3 (the waves of the game, this strong; blasts and camera move to a crest but a ship does not, so it suits sea and deep)   blind=1 (the mod does not know of these waves)
//   fps=60 (steps all the way; without it 60 for the first second, then 30)   full=1 (every step at full size, slower)   debug=1   gpu=1 (never while someone plays)
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;

unsafe
{
    CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    if (args.Contains("scene=pieces")) return PieceLab.Run(args);
    string Opt(string k, string d) => args.Skip(3).Select(a => a.Split('=', 2)).LastOrDefault(a => a.Length == 2 && a[0] == k)?[1] ?? d;
    float[] Numbers(string k, string d) => Opt(k, d).Split(',').Select(float.Parse).ToArray();
    string[] known = ["scene", "times", "size", "quality", "seed", "one", "name", "blast", "cause", "wind", "damp", "sail", "sun", "close", "away", "eye", "look", "fov", "fps", "full", "debug", "gpu", "flip", "until", "amp", "solid", "sea", "storm", "blind", "intensity"];
    if (args.Skip(3).FirstOrDefault(a => !known.Contains(a.Split('=')[0])) is { } odd) { Console.WriteLine($"Unknown option {odd}. Options: {string.Join(' ', known)}"); return 1; }
    string output = args[2], name = Opt("scene", "big"), title = Opt("name", name); Directory.CreateDirectory(output); var wh = Opt("size", "640x400").Split('x').Select(int.Parse).ToArray(); int W = wh[0], H = wh[1];
    var times = Numbers("times", "0.03,0.1,0.3,1,3,6"); bool gpu = Opt("gpu", "0") == "1", full = Opt("full", "0") == "1", flip = Opt("flip", "0") == "1"; float fps = float.Parse(Opt("fps", "0")); uint seed = uint.Parse(Opt("seed", "1"));
    if (!gpu) { var me = Process.GetCurrentProcess(); me.PriorityClass = ProcessPriorityClass.BelowNormal; int cores = Math.Max(1, Environment.ProcessorCount / 2); me.ProcessorAffinity = (nint)(((1L << cores) - 1) << (Environment.ProcessorCount - cores)); }

    Scene scene; try { scene = new Scene(name, float.Parse(Opt("blast", "0")), seed, Opt("cause", "") is { Length: > 0 } c ? Enum.Parse<Cause>(c, true) : null); } catch (ArgumentException e) { Console.WriteLine(e.Message); return 1; }
    float away = float.Parse(Opt("away", "1")) * (Opt("close", "0") == "1" ? 0.33f : 1f); if (scene.Ship is { } sailing) sailing.Speed = new V3(0, 0, float.Parse(Opt("sail", "0")));
    var look = Opt("look", "") == "" ? scene.Look : Point("look"); var eye = Opt("eye", "") == "" ? look + (scene.Eye - look) * away : Point("eye"); if (eye.Y < 1f && scene.Eye.Y >= 1f && Opt("eye", "") == "") eye.Y = 1f; float fov = float.Parse(Opt("fov", "50"));
    // The same numbers as the tests: weather as bad as the game has it, and its lattice.
    float storm = float.Parse(Opt("storm", "0")); var shape = new SwellShape((x, y) => { float n = (x * 727.123f + y * 659.827f) * 101f; return n - MathF.Floor(n); }); Swell Waves(float time) => new() { Form = new(storm, 1f, 2f, 2f), Turn = new(0.8f, 0.6f, 2f, 0f), Now = new(3f, -7f, 40f + time * 0.3f, float.Parse(Opt("sea", "0"))) };
    if (storm > 0f) // up onto the highest crest near by
    {
        V3 best = default; best.Y = -99f; var there = new V3(eye.X, eye.Y, eye.Z); for (int i = 0; i < 1600; i++) { float x = i % 40 * 1.5f - 30f, z = i / 40 * 1.5f - 30f, h = shape.Height(Waves(0f), x, z, there); if (h > best.Y) best = new V3(x, h, z); }
        for (int i = 0; i < scene.Shots.Count; i++) { var s = scene.Shots[i]; scene.Shots[i] = s with { Blast = s.Blast with { At = s.Blast.At + best } }; } eye += new Vector3(best.X, best.Y, best.Z); look += new Vector3(best.X, best.Y, best.Z);
    }
    Vector3 Point(string k) { var n = Numbers(k, ""); return new(n[0], n[1], n[2]); }

    GpuDevice g; try { g = GpuDevice.Create(Opt("debug", "0") == "1", !gpu); }
    catch (GpuException e) { Console.WriteLine(e.Message + (Opt("debug", "0") == "1" ? ". The debug layer of Direct3D is probably not installed on this PC (Windows feature 'Graphics Tools'). Run without debug=1." : "")); return 1; }
    byte[] Code(string n) => File.ReadAllBytes(Path.Combine(File.Exists(Path.Combine(args[0], n + ".cso")) ? args[0] : args[1], n + ".cso"));
    var limits = Limits.For(Enum.Parse<Quality>(Opt("quality", "High"), true)); limits.Intensity = float.Parse(Opt("intensity", "1")); var stage = new Stage(limits); var blasts = new BlastGpu(g, limits, Code); var picture = new Picture();
    var frameCb = g.Constants(sizeof(FrameData)); var lampCb = g.Constants(sizeof(Lamp) * Limits.MostLamps); var tideCb = g.Constants(sizeof(Swell)); var latticeCb = g.Constants(1024); g.Upload(latticeCb, shape.Lattice, 256);
    // Pictures that nobody looks at are a quarter of the size each way. What moves is the same, and it saves most of the time.
    var large = (g.Texture(W, H, Format.Rgba8, target: true), g.Texture(W, H, Format.R32F, depth: true)); var small = full ? large : (g.Texture(W / 4, H / 4, Format.Rgba8, target: true), g.Texture(W / 4, H / 4, Format.R32F, depth: true));
    var skyVs = g.VertexShader(Code("SkyVertex")); var skyPs = g.PixelShader(Code("SkyPixel")); var blockVs = g.VertexShader(Code("BlockVertex")); var blockPs = g.PixelShader(Code("BlockPixel")); var solid = g.Blend(0, 0); var write = g.DepthState(true, true, 7); var both = g.Raster(1);
    var burns = scene.Burning.ToArray(); var blocks = new F4[scene.Ship?.Count ?? 1]; var list = g.Structured(blocks.Length, 16);

    int columns = Math.Min(3, times.Length), rows = (times.Length + columns - 1) / columns, shot = 0, dropped = 0, frames = 0; var strip = new byte[W * columns * H * rows * 4]; float time = 0; var watch = Stopwatch.StartNew(); var said = new List<string>(); var counts = new List<(int clouds, int lamps, int fronts, int marks)>();
    stage.Step(0, new V3(eye.X, eye.Y, eye.Z));
    for (; shot < times.Length; frames++)
    {
        float dt = 1f / (fps > 0 ? fps : time < 1f ? 60f : 30f); dt = MathF.Max(MathF.Min(dt, times[shot] - time), 0.001f);
        foreach (var s in scene.Shots) Play(s);
        if (scene.Ship is { } ship) { ship.Pose.At += ship.Speed * dt; foreach (var s in scene.Shots) if (s.Id != 0) stage.Follow(s.Id, ship.Pose, ship.Speed); }
        var blow = Numbers("wind", "3,1"); stage.Wind = new V3(blow[0], 0, blow[1]); if (scene.Ship is { } burning && scene.Burning.Count > 0) { if (frames % 10 == 0) stage.Burns(1, burns, time < float.Parse(Opt("until", "1000")) ? burns.Length : 0, burning.Pose, burning.Speed, 0f); else stage.Carry(1, burning.Pose, burning.Speed, 0f); }
        for (int i = 0; i < scene.Smokes.Count; i++) { var (on, at, gas, smoke) = scene.Smokes[i](time + dt); if (!on) continue; if (scene.Ship is { } home && name == "funnel") { at += home.Pose.At; gas += home.Speed * 0.3f; } smoke.Floor = scene.Sea ? 0f : -1e6f; stage.Puff(100 + i, at, gas, smoke); }
        if (storm > 0f) stage.Sea(Waves(time + dt), Opt("blind", "0") == "1" ? null : shape);
        stage.Step(dt, new V3(eye.X, eye.Y, eye.Z)); time += dt; bool take = time >= times[shot] - 1e-4f, sharp = full || time >= times[shot] - 3.5f * dt; // a few before it as well, for whatever looks back at the last picture
        stage.Fill(picture); blasts.Clock.Enabled = sharp; Frame(sharp ? large : small, dt); if (!take) { g.Flush(); continue; }
        var px = g.ReadBack(large.Item1, 4); if (flip) { var row = px.Chunk(W * 4).Reverse().ToArray(); for (int y = 0; y < H; y++) row[y].CopyTo(px, y * W * 4); } Label(px, W, times[shot]); int cx = shot % columns * W, cy = shot / columns * H; for (int y = 0; y < H; y++) Buffer.BlockCopy(px, y * W * 4, strip, ((cy + y) * W * columns + cx) * 4, W * 4);
        if (Opt("one", "0") == "1") Png(Path.Combine(output, $"{title}-{times[shot]:0.00}.png"), px, W, H);
        counts.Add((stage.CloudsInUse, picture.LampCount, picture.FrontCount, picture.MarkCount)); dropped = stage.Dropped; shot++;
    }
    string file = Path.GetFullPath(Path.Combine(output, title + ".png")); Png(file, strip, W * columns, H * rows);
    Console.WriteLine($"{file}  took {watch.Elapsed.TotalSeconds:F1} s for {frames} steps, dropped {dropped}{(g.RemovedReason == 0 ? "" : $", DEVICE LOST 0x{g.RemovedReason:X}")}\n  in the pictures: clouds {string.Join(' ', counts.Select(n => n.clouds))}, lamps {string.Join(' ', counts.Select(n => n.lamps))}, fronts {string.Join(' ', counts.Select(n => n.fronts))}, marks {string.Join(' ', counts.Select(n => n.marks))}{string.Concat(said.Select(t => "\n  " + t))}\n  {(gpu ? "card" : "PROCESSOR, not card,")} ms per picture: {string.Join("  ", blasts.Clock.Ms.Where(p => p.Key != "").Select(p => $"{p.Key} {p.Value:F2}"))}  total {blasts.Clock.Ms.Where(p => p.Key != "").Sum(p => p.Value):F2}");
    return 0;

    void Play(Shot s)
    {
        if (time < s.Time) return; var ship = scene.Ship; var hull = s.Blast.At - (ship?.Pose.At ?? default); if (!s.Shown) { s.Shown = true; s.Id = stage.Begin(s.Blast with { Carry = ship?.Speed ?? default }); if (s.Blast.Contact == Contact.Inside && ship != null) { s.Finder = new VentFinder(); s.Finder.Begin(ship, hull, s.Blast.Size); Vents(s, "before"); } return; }
        if (name == "sealed" && !s.Broken && ship != null && time >= s.Time + 0.5f) { s.Broken = true; var seams = new Vent[VentFinder.MostSeams]; int n = Math.Min(VentFinder.Seams(ship, hull, s.Blast.Size, seams), 2); stage.Open(s.Id, seams, n, ship.Pose); said.Add($"{n} seams: " + string.Join(", ", seams.Take(n).Select(v => $"{v.At.X:0.0} {v.At.Y:0.0} {v.At.Z:0.0}"))); }
        if (s.Grow > 0f && !s.Grown) { s.Grown = true; stage.Grow(s.Id, s.Grow, s.Blast.Cause); }
        if (ship == null || s.Hit <= 0f || s.Broken || time < s.Time + 0.05f) return;
        s.Broken = true; ship.Hit(s.Blast.At - ship.Speed * (time - s.Time), s.Hit, s.Blast.Seed, s.Finder == null ? null : s.Finder.Broke); if (s.Finder != null) { s.Finder.Again(); Vents(s, "after"); }
    }

    // The real search. If it finds nothing after the blocks have died, a hole made by hand is used and the lab says so.
    void Vents(Shot s, string when)
    {
        var f = s.Finder!; f.Work(long.MaxValue); if (f.Count > 0) { stage.Open(s.Id, f.Vents, f.Count, scene.Ship!.Pose); said.Add($"vents {when} blocks died: " + string.Join(", ", f.Vents.Take(f.Count).Select(v => $"{v.Area:0.0} m2 at {v.At.X:0.0} {v.At.Y:0.0} {v.At.Z:0.0}"))); }
        else if (when == "after")
        {
            var by = name == "magazine" ? new[] { new Vent { At = new V3(0, Ship.Deck + 0.5f, 11), Normal = V3.Up, Area = 40, Fresh = 40, Distance = 5 }, new Vent { At = new V3(6.5f, 2, 11), Normal = new V3(1, 0, 0), Area = 14, Fresh = 14, Distance = 6 } } : [new Vent { At = new V3(6.5f, 3.5f, 0), Normal = new V3(1, 0, 0), Area = 13, Fresh = 13, Distance = 3 }];
            stage.Open(s.Id, by, by.Length, scene.Ship!.Pose); said.Add("VentFinder found nothing, so the vents are set by hand");
        }
    }

    void Frame((Resource colour, Resource depth) to, float dt)
    {
        int w = to.colour.Width, h = to.colour.Height; Vector3 f = Vector3.Normalize(look - eye), r = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, f)), u = Vector3.Cross(f, r); float n = 0.2f, far = 15000f, k = n / (far - n), sy = 1 / MathF.Tan(fov * MathF.PI / 360), sx = sy * H / W; if (flip) sy = -sy;
        var m = new Matrix4x4(r.X * sx, u.X * sy, -f.X * k, f.X, r.Y * sx, u.Y * sy, -f.Y * k, f.Y, r.Z * sx, u.Z * sy, -f.Z * k, f.Z, -Vector3.Dot(r, eye) * sx, -Vector3.Dot(u, eye) * sy, Vector3.Dot(f, eye) * k + n * far / (far - n), -Vector3.Dot(f, eye)); Matrix4x4.Invert(m, out var inverse);
        ref var d = ref picture.Frame; d.ViewProj = *(F44*)&m; d.InvViewProj = *(F44*)&inverse; d.Eye = new(eye.X, eye.Y, eye.Z, time);
        string light = Opt("sun", scene.Light); var at = light switch { "noon" => [33f, 143f], "low" => [9f, 60f], "night" => [35f, 143f], "dull" or "clear" => [65.6f, 1f], _ => Numbers("sun", "") }; float up = at[0] * MathF.PI / 180f, round = at[1] * MathF.PI / 180f; d.Sun = new(MathF.Cos(up) * MathF.Sin(round), MathF.Sin(up), MathF.Cos(up) * MathF.Cos(round), 1);
        if (light == "night") { d.Light(new(0.012f, 0.014f, 0.022f, 0), new(0.022f, 0.026f, 0.036f, 0)); d.Fog = new(0.012f, 0.015f, 0.022f, -0.00037f); }
        else if (light == "dull") { d.Light(new(0.066f, 0.062f, 0.054f, 0), new(0.725f, 0.725f, 0.725f, 0)); d.Fog = new(0.085f, 0.120f, 0.100f, -0.00074f); } // measured in the game: Overcast, and Perfect with the lights of noon
        else if (light == "low") { d.Light(new(0.42f, 0.25f, 0.12f, 0), new(0.40f, 0.40f, 0.46f, 0)); d.Fog = new(0.62f, 0.45f, 0.36f, -0.00037f); }
        else { d.Light(new(0.302f, 0.283f, 0.248f, 0), new(0.725f, 0.725f, 0.725f, 0)); d.Fog = new(0.736f, 0.669f, 0.672f, -0.00037f); }
        var wind = Numbers("wind", "3,1"); d.Wind = new(wind[0], 0, wind[1], float.Parse(Opt("damp", "0.7"))); d.Sea = new(float.Parse(Opt("sea", "0")), float.Parse(Opt("amp", "0")), scene.Sea ? 1 : 0, scene.Sea && eye.Y < 0f ? 1 : 0); d.Screen = new(w, h, 1f / w, 1f / h);
        g.Default(); g.Targets(to.colour, to.depth); g.ClearDepth(to.depth, 0); g.Upload(frameCb, d); g.Constant(0, frameCb); g.Upload(lampCb, picture.Lamps, picture.LampCount); g.Constant(2, lampCb); g.Upload(tideCb, storm > 0f ? Waves(time) : default); g.Constant(9, tideCb); g.Constant(10, latticeCb);
        if (Opt("solid", "1") == "1" && scene.Ship is { } alone) { int many = alone.Blocks(blocks); fixed (F4* p = blocks) g.Update(list, p, blocks.Length * 16); g.VsRead(0, list); g.Pipeline(blockVs, blockPs, solid, write, both); g.Draw(36, many); blasts.KeepSolid(GpuDevice.TargetOf(to.colour, to.depth)); g.Targets(to.colour, to.depth); g.ClearDepth(to.depth, 0); g.VsRead(0, null); }
        g.Pipeline(skyVs, skyPs, solid, write, both); g.Draw(3); if (scene.Ship is { } ship) { int count = ship.Blocks(blocks); fixed (F4* p = blocks) g.Update(list, p, blocks.Length * 16); g.VsRead(0, list); g.Pipeline(blockVs, blockPs, solid, write, both); g.Draw(36, count); }
        blasts.Render(picture, GpuDevice.TargetOf(to.colour, to.depth)); g.Unbind();
    }
}

// The time in the upper left corner, as squares of 3 x 5.
static void Label(byte[] rgba, int w, float time)
{
    int[] glyph = [0x7B6F, 0x2C97, 0x73E7, 0x73CF, 0x5BC9, 0x79CF, 0x79EF, 0x7252, 0x7BEF, 0x7BCF]; string text = time.ToString("0.0#"); const int big = 3;
    for (int i = 0; i < text.Length; i++) for (int y = 0; y < 5 * big; y++) for (int x = 0; x < 3 * big; x++)
    { bool on = text[i] == '.' ? y / big == 4 && x / big == 1 : (glyph[text[i] - '0'] >> 14 - (y / big * 3 + x / big) & 1) != 0; if (!on) continue; int at = ((8 + y) * w + 8 + i * 4 * big + x) * 4; if (at + 2 < rgba.Length) rgba[at] = rgba[at + 1] = rgba[at + 2] = 255; }
}

static void Png(string path, byte[] rgba, int w, int h)
{
    using var raw = new MemoryStream(); using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true)) for (int y = 0; y < h; y++) { z.WriteByte(0); for (int x = 0; x < w; x++) z.Write(rgba, (y * w + x) * 4, 3); }
    using var f = File.Create(path); f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    void Chunk(string type, byte[] data) { var all = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray(); uint c = ~0u; foreach (var b in all) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1; } Span<byte> n = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); f.Write(n); f.Write(all); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~c); f.Write(n); }
    var head = new byte[13]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h); head[8] = 8; head[9] = 2; Chunk("IHDR", head); Chunk("IDAT", raw.ToArray()); Chunk("IEND", []);
}
