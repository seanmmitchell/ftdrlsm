using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using FtdWaterRealism.Core;
using FtdWaterRealism.Gpu;

// Usage: dotnet Tests.dll [path to From_The_Depths_Data/Managed] [shader folder]
// Options: cpu runs without the graphics card, only=text picks tests by name, part=2/4 runs the second quarter.
int failed = 0, passed = 0, skipped = 0, number = 0; var part = args.FirstOrDefault(a => a.StartsWith("part="))?[5..].Split('/').Select(int.Parse).ToArray();
void Test(string name, Action body)
{
    if (args.FirstOrDefault(a => a.StartsWith("only=")) is { } only && !name.Contains(only[5..]) || part != null && number++ % part[1] != part[0] - 1) return;
    try { body(); passed++; Console.WriteLine("  ok    " + name); }
    catch (Exception e) { failed++; Console.WriteLine($"  FAIL  {name}\n        {(e is TargetInvocationException t ? t.InnerException : e)?.Message}"); }
}
void Check(bool ok, string why) { if (!ok) throw new Exception(why); }

Func<int, int, float> hash = (x, y) => { float v = 101f * (727.123f * x + 659.827f * y); return v - MathF.Floor(v); };
WaveState Sea(float amp, float freq = 0.3f, float speed = 1f) => new()
{ Amplitude = amp, Frequency = freq, Chop = 2f, Smooth = 1.5f, Speed = speed, Octaves = 2, Cos = 0.8f, Sin = 0.6f, Scale = 1f, Time = 11f };

// Level deck of the given size with optional raised rim, one empty border cell all round.
DeckMap Box(int w, int l, float deck, float rail)
{
    int W = w + 2, L = l + 2;
    var top = new float[W * L]; var bottom = new float[W * L];
    Array.Fill(top, DeckMap.Empty);
    for (int z = 1; z <= l; z++) for (int x = 1; x <= w; x++)
    {
        bool rim = x == 1 || z == 1 || x == w || z == l;
        top[z * W + x] = deck + (rim ? rail : 0f); bottom[z * W + x] = deck - 6f;
    }
    return new DeckMap(W, L, 1f, -(w + 1) / 2f, -(l + 1) / 2f, top, bottom);
}
// Pointed hull with a bridge block, roughly destroyer shaped.
DeckMap Ship(int beam, int length, float freeboard, int rake = 0)
{
    int W = beam + 2, L = length + 2; var top = new float[W * L]; var bottom = new float[W * L];
    Array.Fill(top, DeckMap.Empty);
    for (int z = 1; z <= length; z++)
    {
        float t = z / (float)length, half = beam * 0.5f * MathF.Min(1f, (1f - t) * 3f + 0.08f);
        for (int x = 1; x <= beam; x++)
        {
            float off = MathF.Abs(x - (beam + 1) * 0.5f);
            if (off > half) continue;
            bool bridge = t > 0.45f && t < 0.6f && off < beam * 0.25f;
            top[z * W + x] = freeboard + (bridge ? 7f : 0f) + (t > 0.85f ? 1f : 0f); bottom[z * W + x] = z > length - rake ? MathF.Round(-5f + (z - length + rake) * (freeboard + 4f) / rake) : -5f;
        }
    }
    return new DeckMap(W, L, 1f, -(beam + 1) / 2f, -(length + 1) / 2f, top, bottom);
}
Pose Tilt(float height, float rollDeg, float pitchDeg)
{
    float r = rollDeg * MathF.PI / 180f, p = pitchDeg * MathF.PI / 180f;
    float cr = MathF.Cos(r), sr = MathF.Sin(r), cp = MathF.Cos(p), sp = MathF.Sin(p);
    return new Pose { Py = height, Rx = cr, Ry = sr, Rz = 0, Ux = -sr * cp, Uy = cr * cp, Uz = sp, Fx = sr * sp, Fy = -cr * sp, Fz = cp };
}
Console.WriteLine("Wave field");
if (args.Length > 0 && File.Exists(Path.Combine(args[0], "Core.dll")))
{
    string managed = Path.GetFullPath(args[0]);
    var ctx = new AssemblyLoadContext("game");
    ctx.Resolving += (c, n) => { var f = Path.Combine(managed, n.Name + ".dll"); return File.Exists(f) && n.Name != "mscorlib" && n.Name != "netstandard" && !n.Name!.StartsWith("System") ? c.LoadFromAssemblyPath(f) : null; };
    var query = ctx.LoadFromAssemblyPath(Path.Combine(managed, "Core.dll")).GetType("BrilliantSkies.Core.SeaSurface.WaveQuery", true)!;
    const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    var gameHash = query.GetMethod("Hash", any)!; var gameHeight = query.GetMethod("GetHeightAtPoint", any)!;
    var v2 = gameHash.GetParameters()[0].ParameterType; var v3 = gameHeight.GetParameters()[0].ParameterType; var v4 = gameHeight.GetParameters()[8].ParameterType;
    Test("matches the installed game's WaveQuery within 1 cm at 20,000 points", () =>
    {
        var field = new WaveField((x, y) => (float)gameHash.Invoke(null, [Activator.CreateInstance(v2, (float)x, (float)y), 16f])!);
        var rng = new Random(7); double worst = 0;
        for (int i = 0; i < 20000; i++)
        {
            var s = new WaveState { Amplitude = rng.NextSingle() * 12f, Frequency = 0.05f + rng.NextSingle() * 0.95f, Chop = rng.NextSingle() * 4f, Smooth = 1f + rng.NextSingle(), Time = rng.NextSingle() * 500f, Octaves = 2, Opposing = i % 5 == 0, Scale = 1f };
            float a = rng.NextSingle() * 6.2831f; s.Cos = MathF.Cos(a); s.Sin = MathF.Sin(a);
            float x = (rng.NextSingle() - 0.5f) * 4000f, z = (rng.NextSingle() - 0.5f) * 4000f;
            float theirs = (float)gameHeight.Invoke(null, [Activator.CreateInstance(v3, x, 0f, z), s.Frequency, s.Amplitude, s.Chop, s.Time, s.Smooth, s.Octaves, s.Opposing, Activator.CreateInstance(v4, s.Cos, -s.Sin, s.Sin, s.Cos)])!;
            worst = Math.Max(worst, Math.Abs(theirs - field.Height(s, x, z)));
        }
        Console.WriteLine($"        worst difference {worst * 1000:F3} mm");
        Check(worst < 0.01, $"worst difference was {worst} m");
    });
}
else { skipped++; Console.WriteLine("  skip  comparison with the game (no Managed folder given)"); }

var waves = new WaveField(hash);
string shaders = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "../../../../build/shaders");
// cpu: slower, but leaves the graphics card to whoever is playing
if (args.Contains("cpu")) { var me = System.Diagnostics.Process.GetCurrentProcess(); me.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle; int cores = Math.Max(Environment.ProcessorCount / 2, 1); me.ProcessorAffinity = (nint)(((1L << cores) - 1) << (Environment.ProcessorCount - cores)); }
if (args.Contains("cpu") && OperatingSystem.IsWindows() && Environment.ProcessorCount >= 24) { using var me = Process.GetCurrentProcess(); me.PriorityClass = ProcessPriorityClass.Idle; me.ProcessorAffinity = (nint)(((1L << 12) - 1) << Environment.ProcessorCount - 12); } // leaves the computer to whoever is using it
GpuDevice? gpu = null; try { gpu = GpuDevice.Create(false, args.Contains("cpu")); } catch (GpuException e) { skipped++; Console.WriteLine($"  skip  everything on the GPU: {e.Message}"); }

Console.WriteLine("Hull map");
Test("edges face outward and ignore gaps inside the hull", () =>
{
    var m = Box(6, 9, 3f, 0f); Check(m.Edges.Length == 2 * (6 + 9), $"{m.Edges.Length} edges round a 6 x 9 box");
    foreach (var e in m.Edges) Check(e.X * e.Nx + e.Z * e.Nz > 0, "an edge faces inward");
    // Two holes with ship all round, and a bay that is open to the sea.
    var h = Box(8, 12, 3f, 0f); void Cut(int x, int z) => h.Top[z * h.Width + x] = DeckMap.Empty; for (int x = 3; x < 6; x++) for (int z = 4; z < 8; z++) Cut(x, z); Cut(7, 10); Cut(8, 6); Cut(7, 6); var holes = h.Holes();
    for (int i = 0; i < holes.Length; i++) { int x = i % h.Width, z = i / h.Width; bool hole = x > 2 && x < 6 && z > 3 && z < 8 || x == 7 && z == 10; Check(hole == holes[i] >= 0, $"column {x},{z}: {(hole ? "a hole that is not found" : "no hole")}"); if (hole) Check(h.Top[holes[i]] != DeckMap.Empty && Math.Abs(holes[i] % h.Width - x) + Math.Abs(holes[i] / h.Width - z) <= 2, $"column {x},{z} takes after one far away"); }
});

// Blocks as bits, one per layer from the keel up.
ulong[] Blocks(DeckMap m, Func<int, int, int, bool> solid) { var b = new ulong[m.Width * m.Length]; for (int z = 1; z < m.Length - 1; z++) for (int x = 1; x < m.Width - 1; x++) for (int y = 0; y < Enclosure.Layers; y++) if (solid(x, z, y)) b[z * m.Width + x] |= 1ul << y; return b; }
Test("the sea stays out of closed rooms and high-sided holds, and comes in through real openings", () =>
{
    // 12 x 40 blocks, 6 high, one block thick. Layers: 0 is the floor, 5 the deck.
    var m = Box(12, 40, 3f, 0f); bool Shell(int x, int z, int y) => y < 6 && (x == 1 || x == 12 || z == 1 || z == 40 || y == 0 || y == 5);
    bool In(ulong[] f, int x, int z, int y) => (f[z * m.Width + x] >> y & 1) != 0; ulong[] Find(Func<int, int, int, bool> s, int water = 2) => Enclosure.Find(m.Width, m.Length, Blocks(m, s), water);
    var closed = Find(Shell); for (int y = 1; y < 5; y++) Check(In(closed, 6, 20, y), $"closed room: sea in layer {y}"); Check(!In(closed, 1, 20, 2), "the outer plates count as inside, so the sea would end before them"); Check(!In(closed, 6, 20, 6) && !In(closed, 0, 20, 2), "the air above or the sea beside the ship counts as inside");
    var hold = Find((x, z, y) => Shell(x, z, y) && !(y == 5 && x > 1 && x < 12 && z > 1 && z < 40)); for (int y = 1; y < 6; y++) Check(In(hold, 6, 20, y), $"open hold: sea in layer {y}, below its edge"); Check(!In(hold, 6, 20, 6), "open hold: sea above its edge is kept out");
    var bolt = Find((x, z, y) => Shell(x, z, y) && !(x == 12 && z == 20 && y == 2)); Check(In(bolt, 6, 20, 2), "a gap of one block floods the ship"); Check(!In(bolt, 12, 20, 2), "sea is missing in a gap of the outer side");
    var hit = Find((x, z, y) => Shell(x, z, y) && !(x == 12 && z is 20 or 21 && y is 2 or 3)); for (int y = 1; y < 5; y++) Check(!In(hit, 6, 20, y), $"a hole below the waterline does not flood layer {y}");
    bool Walled(ulong[] f, int x, int z, int y) => (f[m.Width * m.Length + z * m.Width + x] >> y & 1) != 0; for (int y = 1; y < 5; y++) Check(Walled(hit, 6, 20, y) && Walled(hit, 4, 35, y), $"water in a flooded hull does not count as walled in, layer {y}");
    Check(!Walled(hit, 0, 20, 2) && !Walled(hit, 6, 0, 2) && !Walled(Find((x, z, y) => x < 4 || x > 9), 6, 20, 2), "water beside a ship or between two hulls counts as walled in");
    // The same hole above the waterline. A wave that is higher for a moment must not hang in the room as a sheet, not even over an engine.
    bool Port(int x, int z, int y) => (Shell(x, z, y) || x > 3 && x < 9 && z > 10 && z < 20 && y < 2) && !(x == 12 && z is 20 or 21 && y is 2 or 3); var port = Find(Port, 0); for (int y = 1; y < 5; y++) Check(In(port, 6, 25, y) && (y < 2 || In(port, 6, 15, y)), $"a hole above the waterline lets waves into layer {y}");
    var beam = Find((x, z, y) => y < 2 || y == 5 && z == 20, 0); Check(!In(beam, 6, 20, 2) && !In(beam, 6, 25, 2), "waves that wash over a deck stop under a beam"); var wing = Find((x, z, y) => y == 5 || y < 5 && x < 5, 1); for (int y = 0; y < 5; y++) Check(!In(wing, 8, 20, y), $"no sea in layer {y} under an overhanging deck");
    var sealed1 = Find(Shell, 64); Check(In(sealed1, 6, 20, 2), "a sealed room floods when the ship lies on its side"); Check(!In(Find((x, z, y) => Shell(x, z, y) && y < 5, 64), 6, 20, 2), "an open hold stays dry when the ship lies on its side");
    var engine = Find((x, z, y) => Shell(x, z, y) || x > 3 && x < 9 && z > 10 && z < 20 && y < 4); Check(In(engine, 6, 15, 2), "sea inside an engine");
    var stern = Find((x, z, y) => y == 5 || y == 0 && z < 4); Check(!In(stern, 6, 2, 2), "no sea between an overhanging stern and the rudder below it");
    var big = Stopwatch.StartNew(); Enclosure.Find(80, 300, new ulong[80 * 300], 8); Console.WriteLine($"        80 x 300 columns take {big.Elapsed.TotalMilliseconds:0} ms on a worker");
});

if (gpu != null)
{
    byte[] Code(string n) => File.ReadAllBytes(Path.Combine(shaders, n + ".cso"));
    var table = new float[256]; for (int i = 0; i < 256; i++) table[i] = hash(i & 15, i >> 4);
    Rig New(DeckMap map, WaveState sea, int grid = 256, int drops = 65536) => new Rig(gpu, Code, table, map, sea, grid, drops);

    Console.WriteLine("Water on the GPU");
    Test("the drawn sea is the sea that ships float on", () =>
    {
        using var r = New(Box(4, 4, 3f, 0f), Sea(6f, 0.7f)); r.Step(Pose.Level(0f)); var got = r.SeaMesh(0); double worst = 0; const float cell = 0.3f;
        for (int z = 2; z < 128; z += 3) for (int x = 2; x < 128; x += 3) worst = Math.Max(worst, Math.Abs(got[z * 131 + x] - waves.Height(r.Sea, (x - 65) * cell, (z - 65) * cell)));
        Console.WriteLine($"        worst difference {worst * 1000:F2} mm"); Check(worst < 0.01, $"worst difference {worst} m");
    });
    Test("closed basin conserves water and settles level when heeled", () =>
    {
        using var r = New(Box(20, 20, 6f, 3f), Sea(0f)); r.Fill(0.5f); double before = r.Volume(); var pose = Tilt(4f, 4f, 0f);
        for (int i = 0; i < 60 * 40; i++) r.Step(pose);
        double lost = before - r.Volume(), dried = 0, left = 0.5; for (int i = 0; i < 60 * 40; i++) { double drain = (0.0006 + 0.006 * Math.Min(left * 4, 1)) / 60; left -= drain; } dried = before * (0.5 - left) / 0.5; Check(lost < 1.05 * dried && lost > 0.75 * dried, // less where the low side leaves the high side dry
            $"lost {lost:F2} of {before:F1} m3, {dried:F2} should dry");
        var (d, b) = (r.Deck(), r.Bed()); float lo = 99, hi = -99; int w = r.Body.CellsX, wet = 0;
        for (int i = 0; i < b.Length; i++) { if (b[i] < 0 || d[i * 4] < 0.02f) continue; float y = pose.WorldY(r.LocalX(i % w), b[i] + d[i * 4], r.LocalZ(i / w)); lo = MathF.Min(lo, y); hi = MathF.Max(hi, y); wet++; }
        Check(wet > 100 && hi - lo < 0.05f, $"surface not level: {hi - lo} m over {wet} cells");
    });
    Test("an open deck sheds its water", () =>
    {
        using var r = New(Box(12, 30, 5f, 0f), Sea(0f)); r.Fill(0.4f); double start = r.Volume(); for (int i = 0; i < 60 * 20; i++) r.Step(Tilt(2f, 6f, 0f));
        Check(r.Volume() < 0.02 * start, $"{r.Volume():F2} of {start:F0} m3 still aboard after 20 s");
    });
    Test("a bulwark keeps out waves below it and ships waves above it", () =>
    {
        using var r = New(Box(16, 30, 2f, 1.5f), Sea(0f)); for (int i = 0; i < 240; i++) r.Step(Pose.Level(-1.5f)); Check(r.Volume() == 0, $"{r.Volume()} m3 came through the rail");
        for (int i = 0; i < 60 * 12; i++) r.Step(Pose.Level(-4.5f)); float middle = r.Deck()[(r.Body.CellsZ / 2 * r.Body.CellsX + r.Body.CellsX / 2) * 4];
        Check(MathF.Abs(middle - 2.5f) < 0.3f, $"a drowned deck should fill to sea level (2.5 m), got {middle} m");
    });
    Test("braking throws deck water forward", () =>
    {
        using var r = New(Box(10, 60, 6f, 3f), Sea(0f)); r.Fill(0.3f); var pose = Pose.Level(0f); float v = 20f; for (int i = 0; i < 120; i++) { pose.Pz += v / 60f; r.Step(pose); }
        double before = Middle(); for (int i = 0; i < 90; i++) { v -= 6f / 60f; pose.Pz += v / 60f; r.Step(pose); } double moved = Middle() - before; Check(moved > 1.5 && moved < 25, $"centre of the water moved {moved:F1} m");
        double Middle() { var d = r.Deck(); double s = 0, m = 0; int w = r.Body.CellsX; for (int i = 0; i < d.Length / 4; i++) { s += d[i * 4]; m += d[i * 4] * r.LocalZ(i / w); } return m / s; }
    });
    Test("a capsized deck empties", () => { using var r = New(Box(10, 10, 5f, 2f), Sea(0f)); r.Fill(1f); r.Step(Tilt(12f, 100f, 0f)); r.Step(Tilt(12f, 100f, 0f)); Check(r.Volume() == 0, "still wet"); });
    Test("40 random hulls in random violent motion stay finite", () =>
    {
        var rng = new Random(3);
        for (int n = 0; n < 40; n++)
        {
            int W = rng.Next(4, 26), L = rng.Next(4, 40); var top = new float[W * L]; var bottom = new float[W * L]; Array.Fill(top, DeckMap.Empty);
            for (int z = 1; z < L - 1; z++) for (int x = 1; x < W - 1; x++) if (rng.Next(6) != 0) { top[z * W + x] = rng.Next(1, 6); bottom[z * W + x] = -4; }
            using var r = New(new DeckMap(W, L, n % 3 == 0 ? 2f : 1f, -W / 2f, -L / 2f, top, bottom), Sea(rng.NextSingle() * 10f, 0.2f + rng.NextSingle()), drops: 16384); var pose = Pose.Level(0f);
            for (int k = 0; k < 150; k++) { if (k % 5 == 0) { var q = Tilt(rng.NextSingle() * 6f - 3f, rng.Next(-60, 60), rng.Next(-40, 40)); q.Px = pose.Px + rng.Next(-3, 3); q.Pz = pose.Pz + rng.Next(-3, 3); pose = q; } r.Step(pose); }
            var d = r.Deck(); for (int i = 0; i < d.Length; i++) Check(float.IsFinite(d[i]) && ((i & 3) != 0 || d[i] is >= 0f and < 30f), $"deck value {i & 3} is {d[i]} on hull {n}");
            foreach (var a in r.Around()) Check(float.IsFinite(a) && MathF.Abs(a) < 60f, $"ship wave value {a} on hull {n}");
        }
    });
    Test("a moored ship in a flat calm makes no waves and no spray", () =>
    { using var r = New(Ship(16, 90, 5f), Sea(0f)); for (int i = 0; i < 300; i++) r.Step(Pose.Level(0f)); var (n, _, _) = r.Spray(); Check(n == 0, $"{n} drops"); float high = 0; var a = r.Around(); for (int i = 0; i < a.Length; i += 4) high = MathF.Max(high, MathF.Abs(a[i])); Check(high < 0.02f, $"{high} m high"); });
    Test("steaming ahead throws spray at the bow, not the stern, and leaves a wake", () =>
    {
        using var r = New(Ship(16, 90, 6f), Sea(0f), 512); var pose = Pose.Level(0f); for (int i = 0; i < 360; i++) { pose.Pz += 14f / 60f; r.Step(pose); } var (n, bow, stern) = r.Spray(); Check(bow > 200 && bow > 5 * stern, $"{n} drops, bow {bow}, stern {stern}");
        float high = 0; var a = r.Around(); for (int i = 0; i < a.Length; i += 4) high = MathF.Max(high, a[i]); Check(high is > 0.3f and < 4f, $"bow wave {high} m");
    });
    Test("a low bow in a head sea ships water, then runs it off", () =>
    {
        using var r = New(Ship(16, 90, 2.5f), Sea(4f, 0.5f), 512); var pose = Pose.Level(0f); double peak = 0; for (int i = 0; i < 60 * 12; i++) { pose.Pz += 12f / 60f; r.Step(pose); if (i % 20 == 0) peak = Math.Max(peak, r.Volume()); }
        Check(peak > 20, $"peak {peak:F1} m3"); r.Sea.Amplitude = 0f; pose = Tilt(0f, 3f, 0f); r.Body.Jumped = true; for (int i = 0; i < 60 * 40; i++) r.Step(pose); Check(r.Volume() < 0.08 * peak, $"{r.Volume():F1} of {peak:F0} m3 left 40 s after the storm");
    });
    // A cliff right across the waves, which travel towards -x here. The ship is only a raft and out of the way.
    float[] Cliff() { var l = new float[128 * 128]; for (int z = -64; z < 64; z++) for (int x = -64; x < 64; x++) { float px = (x + 0.5f) * 4, pz = (z + 0.5f) * 4; l[(z & 127) * 128 + (x & 127)] = px is > -56f and < -32f && MathF.Abs(pz) < 44f ? 25f : -30f; } return l; }
    Test("waves pile up on a cliff, burst there, and leave calmer water behind it", () =>
    {
        (double front, double lee, int high) Run(float[]? land)
        {
            using var r = New(Box(4, 4, 3f, 0f), Sea(3f, 0.25f), 512); r.Land = land; double front = 0, lee = 0; int high = 0, n = 0;
            for (int i = 0; i < 60 * 16; i++)
            {
                r.Step(Pose.Level(0f)); if (i < 60 * 6 || i % 20 != 0) continue; var a = r.Around();
                for (int z = -24; z <= 24; z += 4) { n++; foreach (float x in new[] { -29f, -62f }) { double h = waves.Height(r.Sea, x, z) + r.At(a, x, z); if (x > -40f) front += h * h; else lee += h * h; } }
                high = Math.Max(high, r.DropsIn(-40f, -20f, -44f, 44f, above: 4.5f));
            }
            return (Math.Sqrt(front / n), Math.Sqrt(lee / n), high);
        }
        var open = Run(null); var wall = Run(Cliff()); Console.WriteLine($"        in front {open.front:F2} -> {wall.front:F2} m, behind {open.lee:F2} -> {wall.lee:F2} m, drops high up {open.high} -> {wall.high}");
        Check(wall.front > 1.15 * open.front, "no pile-up in front"); Check(wall.lee < 0.8 * open.lee, "no shelter behind"); Check(wall.high > 100 && wall.high > 5 * open.high, "no burst at the cliff");
    });
    Test("a cliff in a flat calm makes no waves and no spray", () =>
    {
        using var r = New(Box(4, 4, 3f, 0f), Sea(0f), 512); r.Land = Cliff(); for (int i = 0; i < 300; i++) r.Step(Pose.Level(0f)); var (n, _, _) = r.Spray(); Check(n == 0, $"{n} drops");
        float high = 0; var a = r.Around(); for (int i = 0; i < a.Length; i += 4) high = MathF.Max(high, MathF.Abs(a[i])); Check(high < 0.02f, $"{high} m high");
    });
    Test("12 random coasts in random seas stay finite", () =>
    {
        var rng = new Random(5);
        for (int n = 0; n < 12; n++)
        {
            var land = new float[128 * 128]; for (int i = 0; i < land.Length; i++) land[i] = rng.Next(3) == 0 ? rng.NextSingle() * 60f : rng.NextSingle() * 12f - 9f;
            using var r = New(Ship(16, 60, 4f), Sea(rng.NextSingle() * 10f, 0.2f + rng.NextSingle()), 256, 16384); r.Land = land; var pose = Pose.Level(0f);
            for (int k = 0; k < 400; k++) { pose.Pz += rng.NextSingle() * 0.4f; r.Step(pose); } var a = r.Around();
            for (int i = 0; i < a.Length; i++) Check(float.IsFinite(a[i]) && MathF.Abs(a[i]) < 60f, $"ship wave value {a[i]} on coast {n}");
        }
    });
    Test("seen from above, slopes are kept and gun barrels are looked under", () =>
    {
        using var r = New(Box(20, 20, 4f, 0f), Sea(0f)); int w = r.Body.CellsX, l = r.Body.CellsZ; var seen = new float[w * l]; const float far = -10f, near = 40f;
        for (int z = 0; z < l; z++) for (int x = 0; x < w; x++) { float y = 3f + 0.05f * (x / 4f); bool barrel = x is >= 40 and < 46 && z > 20; seen[z * w + x] = x < 4 || x >= w - 4 || z < 4 || z >= l - 4 ? 0f : ((barrel ? 7f : y) - far) / (near - far); }
        r.See(seen, far, near); var bed = r.Bed(); for (int z = 8; z < l - 8; z++) for (int x = 8; x < w - 8; x++) Check(MathF.Abs(bed[z * w + x] - 3f - 0.05f * (x / 4f)) < 0.05f || (x is >= 40 and < 46 && z > 20 && bed[z * w + x] == 4f), $"height {bed[z * w + x]} at {x},{z}");
        Check(bed[2 * w + 2] < -1000f, "water stands beside the ship"); Check(r.Flat(), "a new picture lost the deck water");
    });
    Test("a picture that shows only a propeller does not make the rest of the hull vanish", () =>
    {
        using var r = New(Box(12, 40, 3f, 0f), Sea(0f)); int w = r.Body.CellsX, l = r.Body.CellsZ; var seen = new float[w * l]; for (int z = 60; z < 66; z++) for (int x = 20; x < 26; x++) seen[z * w + x] = (4.4f - -5f) / (43f - -5f);
        r.See(seen, -5f, 43f); var bed = r.Bed(); int deck = 0, all = 0; for (int z = 4; z < l - 4; z++) for (int x = 4; x < w - 4; x++) { all++; if (bed[z * w + x] > 2f) deck++; } Check(deck > all * 0.98, $"{deck} of {all} cells of deck");
    });
    Test("a ship deep under water carries and shows no deck water, one with its deck awash does", () =>
    {
        // Largest difference that drawing the deck makes to a picture taken from below and from above.
        (float below, float above, float depth) At(float y)
        {
            using var r = New(Box(12, 40, 3f, 0f), Sea(0f)); for (int i = 0; i < 400; i++) r.Step(Pose.Level(y)); float most = 0f; var d = r.Deck(); for (int i = 0; i < d.Length; i += 4) most = MathF.Max(most, d[i]);
            float Differs(System.Numerics.Vector3 eye) { var a = r.Picture(eye, new(0, y + 3f, 0)); var b = r.Picture(eye, new(0, y + 3f, 0), false); float worst = 0f; for (int i = 0; i < a.Length; i++) if (i % 4 != 3) worst = MathF.Max(worst, MathF.Abs(a[i] - b[i])); return worst; }
            return (Differs(new(14, y + 2f, 18)), Differs(new(10, 12, 14)), most);
        }
        var deep = At(-11f); var awash = At(-3.4f); string all = $"deck water changes the picture from below and above, and is this deep: 8 m down {deep.below:0.000} {deep.above:0.000} {deep.depth:0.00} m, awash {awash.below:0.000} {awash.above:0.000} {awash.depth:0.00} m"; Console.WriteLine("        " + all);
        Check(deep.below < 0.001f && deep.above < 0.001f && deep.depth <= 3.01f && awash.above > 0.01f && awash.depth > 0.2f, all);
    });
    Test("the wet side of a hull is dark and keeps its pattern, without a mirror, hard edges or dots at the corners", () =>
    {
        // A dark hull with stripes, seen along its side. Its side steps in by a metre further on, as at the bow.
        using var r = New(Box(12, 40, 3f, -2f), Sea(0f)); for (int i = 0; i < 60; i++) r.Step(Pose.Level(0f)); var eye = new System.Numerics.Vector3(10f, 3.5f, -16f); var at = new System.Numerics.Vector3(5.5f, 0.8f, 8f);
        (float depth, float paint, float high) Side(System.Numerics.Vector3 dir)
        {
            foreach (var (x, z0, z1) in new[] { (6f, -20f, 5f), (5f, 5f, 20f) }) { float t = (x - eye.X) / dir.X; if (t <= 0f || float.IsInfinity(t)) continue; float y = eye.Y + dir.Y * t, z = eye.Z + dir.Z * t; if (z < z0 || z > z1 || y > 3f || y < -2f) continue; return (t, ((int)MathF.Floor(z + 40f) & 1) == 0 ? 0.02f : 0.05f, y); }
            return (0f, 0.3f, -99f);
        }
        var (a, paint, high) = r.Hull(eye, at, Side); const int W = 480; float most = 0f, least = 9f, jump = 0f; double[] sum = new double[2]; int[] n = new int[2];
        for (int i = W; i < high.Length; i++)
        {
            if (high[i] < 0.3f) continue; float k = a[i * 4 + 1] / paint[i]; most = MathF.Max(most, k); least = MathF.Min(least, k);
            if (high[i - W] > 0.3f && paint[i - W] == paint[i]) jump = MathF.Max(jump, MathF.Abs(k - a[(i - W) * 4 + 1] / paint[i]));
            if (high[i] < 0.8f) { int s = paint[i] > 0.03f ? 1 : 0; sum[s] += a[i * 4 + 1]; n[s]++; }
        }
        double contrast = sum[1] / n[1] / (sum[0] / n[0]) / 2.5; string all = $"brightness of the wet side against the dry one: {least:0.00} to {most:0.00}, largest step {jump:0.00}, {contrast:P0} of the pattern left"; Console.WriteLine("        " + all);
        Check(most < 1.5f && least < 0.75f && jump < 0.35f && contrast > 0.7, all);
    });
    Test("no sea and no wet band inside a dry hull, though its floor is under the waves", () =>
    {
        // From inside: walls 1 m thick, floor 2 m under the sea. Once with a deck above, once open, once with a hole in the side.
        var eye = new System.Numerics.Vector3(0f, 1.4f, -15f); var at = new System.Numerics.Vector3(1f, -0.4f, 6f);
        (float depth, float paint, float high) Room(System.Numerics.Vector3 dir)
        {
            float t = 1e9f; void Hit(float d) { if (d > 0f && d < t) t = d; } Hit(((dir.X > 0f ? 5f : -5f) - eye.X) / dir.X); Hit(((dir.Z > 0f ? 19f : -19f) - eye.Z) / dir.Z); Hit(((dir.Y > 0f ? 2f : -2f) - eye.Y) / dir.Y);
            var p = eye + dir * t; return (t, ((int)MathF.Floor(p.X + p.Y + p.Z + 90f) & 1) == 0 ? 0.10f : 0.25f, p.Y);
        }
        foreach (var kind in new[] { "closed", "open", "hit", "unknown" })
        {
            bool open = kind == "open"; var m = open ? Box(12, 40, -2f, 5f) : Box(12, 40, 3f, 0f); int floor = open ? 6 : 1; using var r = New(m, Sea(1f)); for (int i = 0; i < 60; i++) r.Step(Pose.Level(0f));
            var solid = Blocks(m, (x, z, y) => y < floor || y < floor + 5 && (x == 1 || x == 12 || z == 1 || z == 40 || !open && y == 5) && !(kind == "hit" && x == 12 && z > 18 && z < 23 && y is 2 or 3));
            if (kind != "unknown") r.Enclose(Enclosure.Find(m.Width, m.Length, solid, open ? 7 : 2), open ? -8f : -3f);
            var (a, paint, _) = r.Hull(eye, at, Room); int changed = 0; for (int i = 0; i < paint.Length; i++) if (MathF.Abs(a[i * 4 + 1] - paint[i]) > 0.004f) changed++;
            Console.WriteLine($"        {kind}: {changed * 100.0 / paint.Length:0.0} % of the picture changed by water"); if (kind is "closed" or "open") Check(changed == 0, $"{kind}: water shows in {changed} pixels"); else Check(changed > paint.Length / 5, $"{kind}: no water, though it is not kept out");
        }
        // A fast ship in a storm: spray that hits the side must not show up in the rooms behind it.
        {
            var m = Box(12, 60, 3f, 0f); using var r = New(m, Sea(3f, 0.6f)); r.Enclose(Enclosure.Find(m.Width, m.Length, Blocks(m, (x, z, y) => y < 6 && (x == 1 || x == 12 || z == 1 || z == 60 || y == 0 || y == 5) && !(x == 12 && z > 20 && z < 30 && y == 4)), 3), -3f); var p = Pose.Level(-1f); int seen = 0, times = 0, drops = 0;
            for (int i = 0; i < 480; i++)
            {
                p.Pz += 14f / 60f; r.Step(p); if (i < 240 || i % 24 != 0) continue; var shift = new System.Numerics.Vector3(p.Px, p.Py, p.Pz); var inside = new System.Numerics.Vector3(0f, 0f, 4f);
                (float, float, float) Cabin(System.Numerics.Vector3 dir) { float t = 1e9f; void Hit(float d) { if (d > 0f && d < t) t = d; } Hit(((dir.X > 0f ? 5f : -5f) - inside.X) / dir.X); Hit(((dir.Z > 0f ? 29f : -29f) - inside.Z) / dir.Z); Hit(((dir.Y > 0f ? 2f : -2f) - inside.Y) / dir.Y); return (t, 0.05f, 0f); }
                var (a, paint, _) = r.Hull(shift + inside, shift + new System.Numerics.Vector3(2f, 0f, 29f), Cabin); int n = 0; for (int k = 0; k < paint.Length; k++) if (MathF.Abs(a[k * 4 + 1] - paint[k]) > 0.004f) n++; if (n > 0) times++; seen += n; drops = Math.Max(drops, r.Spray().all);
            }
            Console.WriteLine($"        spray of a storm, up to {drops} drops: {seen} pixels of it inside, in {times} of 10 pictures"); Check(drops > 500, "no spray, so nothing was tested"); Check(seen == 0, $"spray shows inside the hull in {times} of 10 pictures");
        }
        // The same ship from outside keeps its wet side, and the sea reaches it without a gap.
        {
            var m = Box(12, 40, 3f, 0f); using var r = New(m, Sea(0f)); for (int i = 0; i < 60; i++) r.Step(Pose.Level(0f)); var from = new System.Numerics.Vector3(14f, 3.5f, 0f); (float, float, float) Side(System.Numerics.Vector3 dir) { float t = (6f - from.X) / dir.X; var p = from + dir * t; return t > 0f && MathF.Abs(p.Z) < 20f && p.Y < 3f && p.Y > -3f ? (t, 0.2f, p.Y) : (0f, 0.3f, -99f); }
            var (b, _, _) = r.Hull(from, new(6f, 0f, 0f), Side); r.Enclose(Enclosure.Find(m.Width, m.Length, Blocks(m, (x, z, y) => y < 6 && (x == 1 || x == 12 || z == 1 || z == 40 || y == 0 || y == 5)), 2), -3f); var (c, _, _) = r.Hull(from, new(6f, 0f, 0f), Side);
            int other = 0; for (int i = 0; i < b.Length; i++) if (MathF.Abs(b[i] - c[i]) > 0.004f) other++; Check(other == 0, $"{other} values changed outside the hull");
        }
    });
    Test("water in a flooded hull lies dark, and the wash along the ship stays white", () =>
    {
        // A ship under way with its deck shot away, a hole in the side and more through the bottom, seen from above. Once as if nothing were known about its rooms.
        static bool Gone(int x, int z) => x > 3 && x < 10 && z > 4 && z < 34 && z % 6 > 1;
        // Nine tenths of the water in there were white when holes counted as open sea.
        foreach (bool known in new[] { false, true })
        {
            var m = Box(12, 40, -2f, 5f); for (int i = 0; i < m.Top.Length; i++) if (Gone(i % m.Width, i / m.Width)) m.Top[i] = DeckMap.Empty; using var r = New(m, Sea(1f)); var p = Pose.Level(0f); if (known) r.Enclose(Enclosure.Find(m.Width, m.Length, Blocks(m, (x, z, y) => y < 6 && !Gone(x, z) || y < 11 && (x == 1 || x == 12 || z == 1 || z == 40) && !(x == 12 && z > 18 && z < 23 && y is 6 or 7)), 7), -8f);
            for (int i = 0; i < 300; i++) { p.Pz += 12f / 60f; r.Step(p); }
            var shift = new System.Numerics.Vector3(p.Px, p.Py, p.Pz); var from = new System.Numerics.Vector3(1f, 26f, -10f); var where = new List<int>(); // 1: over the water in the hull, 2: outside
            (float, float, float) Pit(System.Numerics.Vector3 dir)
            {
                float t = -(from.Y - 0f) / dir.Y; var q = from + dir * t; where.Add(dir.Y >= 0f ? 0 : MathF.Abs(q.X) < 4f && q.Z > -16f && q.Z < 4f ? 1 : MathF.Abs(q.X) > 6.5f && MathF.Abs(q.X) < 10f && MathF.Abs(q.Z) < 20f ? 2 : 0); if (dir.Y >= 0f) return (0f, 0.3f, -99f);
                var rim = from + dir * ((from.Y - 3f) / -dir.Y); if (MathF.Abs(rim.X) < 6f && MathF.Abs(rim.Z) < 20f && (MathF.Abs(rim.X) > 5f || MathF.Abs(rim.Z) > 19f)) return ((from.Y - 3f) / -dir.Y, 0.1f, 3f);
                var low = from + dir * ((from.Y + 2f) / -dir.Y); return MathF.Abs(low.X) < 6f && MathF.Abs(low.Z) < 20f ? ((from.Y + 2f) / -dir.Y, 0.1f, -2f) : (0f, 0.3f, -99f);
            }
            var (a, _, _) = r.Hull(shift + from, shift, Pit); int[] all = new int[3], white = new int[3]; for (int i = 0; i < where.Count; i++) { all[where[i]]++; if (a[i * 4] > 0.35f) white[where[i]]++; }
            float inside = white[1] * 100f / Math.Max(all[1], 1), outside = white[2] * 100f / Math.Max(all[2], 1); Console.WriteLine($"        {(known ? "rooms known" : "rooms unknown")}: {inside:0.0} % white inside, {outside:0.0} % beside the ship ({all[1]} and {all[2]} pixels)");
            Check(all[1] > 5000 && outside > 5f, "no wash beside the ship, so nothing was tested"); Check(inside < (known ? 1f : 4f), $"{inside:0.0} % of the water in the hull is white");
        }
    });
    Test("the wind's own waves stay small and nearly vanish in a calm", () =>
    {
        // Ships float on the game's waves alone, so these may only add detail: usual height, and the tallest of 65,000 places.
        (double usual, float tallest) Heights(float amp)
        {
            using var r = New(Ship(16, 90, 3f), Sea(amp)); float most = 0f; double sum = 0; int n = 0;
            for (int i = 0; i < 90; i++) { r.Step(Pose.Level(0f)); if (i % 30 != 29) continue; foreach (float v in r.WindWaves()) { Check(!float.IsNaN(v) && !float.IsInfinity(v), "invalid value"); most = MathF.Max(most, MathF.Abs(v)); sum += v * v; n++; } }
            return (Math.Sqrt(sum / n), most);
        }
        var calm = Heights(0f); var breeze = Heights(1f); var storm = Heights(3f); var hurricane = Heights(8f); string all = $"usual and tallest: calm {calm.usual:0.000} {calm.tallest:0.000}, breeze {breeze.usual:0.000} {breeze.tallest:0.000}, storm {storm.usual:0.000} {storm.tallest:0.000}, hurricane {hurricane.usual:0.000} {hurricane.tallest:0.000} m"; Console.WriteLine("        " + all);
        Check(calm.usual < 0.025 && calm.tallest < 0.12f && calm.usual < breeze.usual && breeze.usual < storm.usual && storm.usual is > 0.08 and < 0.3 && storm.tallest < 1.1f && hurricane.tallest < 2f, all);
    });
    Test("the sea mirrors the sky that the picture shows, and nothing that stands in front of it", () =>
    {
        using var r = New(Ship(16, 90, 3f), Sea(0f)); r.Step(Pose.Level(0f)); var eye = new System.Numerics.Vector3(0, 20, 0); var up = eye + new System.Numerics.Vector3(0, 6, 20);
        float[] Seen(float x, float y, float z) { var s = r.Sky(); float a = MathF.Atan2(x, z), e = MathF.Asin(y / MathF.Sqrt(x * x + y * y + z * z)); int i = ((int)((0.5f - e / MathF.PI) * 128) * 256 + (int)((a / (2 * MathF.PI) + 0.5f) * 256)) * 4; return s[i..(i + 3)]; }
        for (int i = 0; i < 30; i++) r.Look(eye, up, new(0.2f, 0.4f, 0.8f), false);
        var ahead = Seen(0, 6, 20); var behind = Seen(0, 6, -20); foreach (float v in r.Sky()) Check(v is >= 0f and < 10f, $"bad value {v}");
        Check(MathF.Abs(ahead[0] - 0.2f) < 0.01f && MathF.Abs(ahead[2] - 0.8f) < 0.02f, $"ahead {ahead[0]:0.000} {ahead[1]:0.000} {ahead[2]:0.000}");
        Check(MathF.Abs(behind[2] - 0.8f) < 0.05f, $"not filled in behind the eye: {behind[2]:0.000}");
        for (int i = 0; i < 30; i++) r.Look(eye, up, new(1f, 0f, 0f), true); ahead = Seen(0, 6, 20); Check(ahead[0] < 0.21f, $"a wall in front was taken for sky: {ahead[0]:0.000}");
        for (int i = 0; i < 60; i++) r.Look(eye, up, new(0.8f, 0.4f, 0.2f), false); ahead = Seen(0, 6, 20); Check(ahead[0] > 0.7f && ahead[2] < 0.3f, $"did not follow a sunset: {ahead[0]:0.000} {ahead[2]:0.000}");
    });
    Test("clearing memory of the graphics card really clears it, buffers too", () =>
    {
        // Direct3D ignores the call for textures when it is made for a buffer, without an error. Spray then piled up for ever.
        using (var b = Rig.Junk(gpu, 4096, 0x3f800000u)) { gpu.ClearWritable(b); Check(Array.TrueForAll(gpu.ReadBack(b, 4), x => x == 0), "the buffer still holds what it held before"); }
        unsafe { using var t = gpu.Texture(16, 16, Format.R32F, write: true); gpu.ClearWritable(t); Check(Array.TrueForAll(gpu.ReadBack(t, 4), x => x == 0), "the texture is not empty"); }
    });
    Test("spray leaves the air again, and water starts clean whatever the memory held before", () =>
    {
        static double Sum(byte[] a) { double n = 0; for (int i = 0; i < a.Length; i += 4) n += BitConverter.ToUInt32(a, i); return n; }
        double most = 0, left; float foam = 0f;
        using (var r = New(Box(12, 40, 3f, -2f), Sea(3f)))
        {
            r.Wind = 0.6f; for (int i = 0; i < 480; i++) { r.Step(Pose.Level(0f) with { Pz = i * 0.2f }); if (i % 60 == 59) most = Math.Max(most, Sum(r.Air())); }
            r.Wind = 0f; r.Sea = Sea(0f) with { Time = r.Sea.Time }; for (int i = 0; i < 900; i++) r.Step(Pose.Level(60f) with { Pz = 96f }); left = Sum(r.Air());
        }
        for (int k = 0; k < 6; k++) { Rig.Junk(gpu, 1 << 20, 0x46004600u).Dispose(); gpu.Flush(); }
        using (var r = New(Box(12, 40, 3f, -2f), Sea(0f))) { for (int i = 0; i < 120; i++) r.Step(Pose.Level(60f)); var a = r.Around(); for (int i = 3; i < a.Length; i += 4) foam = MathF.Max(foam, a[i]); }
        string all = $"spray in the air: most {most / 256:0} m, long after {left / 256:0.00} m; foam on new water {foam:0.000}"; Console.WriteLine("        " + all); Check(most > 0 && left == 0 && foam < 0.001f, all);
    });
    Test("steep waves turn white, a gentle swell of the same height only here and there", () =>
    {
        // The share of the open sea that is covered with dense foam after 10 seconds, with the ship high in the air.
        double White(float amp, float freq, float chop)
        {
            using var r = New(Box(6, 6, 3f, 0f), Sea(amp) with { Frequency = freq, Chop = chop }); r.Wind = Math.Clamp((amp - 1f) * 0.3f, 0f, 1f); for (int i = 0; i < 600; i++) r.Step(Pose.Level(50f));
            var a = r.Around(); int n = 0; for (int i = 3; i < a.Length; i += 4) if (a[i] > 0.3f) n++; return n * 4.0 / a.Length;
        }
        double steep = White(3f, 1f, 2f), swell = White(3f, 0.2f, 3f), light = White(1.6f, 0.2f, 3f); string all = $"dense foam: steep {steep:P2}, swell {swell:P2}, light swell {light:P2}"; Console.WriteLine("        " + all);
        Check(steep > 0.15 && swell is > 0.02 and < 0.07 && light is > 0.0005 and < 0.006, all);
    });
    Test("a ship that the game puts elsewhere leaves no outline, nor does one that appears or a shift of the origin", () =>
    {
        // Largest wave and densest foam in a rectangle.
        static (float wave, float foam) In(Rig r, float x0, float x1, float z0, float z1) { var a = r.Around(); float h = 0f, f = 0f; for (float z = z0; z < z1; z += 0.5f) for (float x = x0; x < x1; x += 0.5f) { h = MathF.Max(h, MathF.Abs(r.At(a, x, z))); f = MathF.Max(f, r.At(a, x, z, 3)); } return (h, f); }
        using var r = New(Box(14, 50, 3f, 0f), Sea(0f)); for (int i = 0; i < 30; i++) r.Step(Pose.Level(0f)); var born = In(r, -40, 40, -40, 40);
        for (int i = 0; i < 300; i++) r.Step(Pose.Level(0f)); var before = In(r, -12, 12, -30, 30);
        var there = Pose.Level(0f) with { Px = 32f, Pz = 6f }; float worst = 0f, foam = 0f; for (int k = 0; k < 4; k++) { for (int i = 0; i < 20; i++) r.Step(there); var left = In(r, -14, 14, -34, 34); worst = MathF.Max(worst, left.wave); foam = MathF.Max(foam, left.foam); }
        r.Shift(); for (int i = 0; i < 2; i++) r.Step(there with { Px = 0f, Pz = 0f }); var shifted = In(r, 14, 46, -20, 32);
        using var sailing = New(Box(14, 50, 3f, 0f), Sea(0f)); for (int i = 0; i < 200; i++) sailing.Step(Pose.Level(0f) with { Pz = (i / 3 * 3) * 12f / 60f - 20f }); var wake = In(sailing, -12, 12, -40, -8); // moved by the game every third step only, as at a high frame rate
        string all = $"wave and foam: appeared {born.wave:0.000} {born.foam:0.000}, moored {before.wave:0.000} {before.foam:0.000}, left behind {worst:0.000} {foam:0.000}, after a shift {shifted.wave:0.000} {shifted.foam:0.000}, wake {wake.wave:0.000} {wake.foam:0.000}"; Console.WriteLine("        " + all);
        Check(born.wave < 0.05f && before.foam > 0.03f && worst < 0.05f && foam < 0.05f && shifted.wave < 0.02f && shifted.foam < 0.02f && wake.foam > 0.3f, all);
    });
    Test("a ship that the player drags around does not plough, one that sails sideways does", () =>
    {
        (float wave, float foam) Drag(float own) { using var r = New(Box(14, 50, 3f, 0f), Sea(0f)); r.Own = 0.1f; for (int i = 0; i < 120; i++) r.Step(Pose.Level(0f)); r.Own = own; for (int i = 0; i <= 90; i++) r.Step(Pose.Level(0f) with { Px = i * 20f / 60f }); var a = r.Around(); float h = 0f, f = 0f; for (int i = 0; i < a.Length; i += 4) { h = MathF.Max(h, MathF.Abs(a[i])); f = MathF.Max(f, a[i + 3]); } return (h, f); }
        var dragged = Drag(0.1f); var sailed = Drag(20f); string all = $"wave and foam: dragged {dragged.wave:0.000} {dragged.foam:0.000}, sailed {sailed.wave:0.000} {sailed.foam:0.000}"; Console.WriteLine("        " + all);
        Check(dragged.wave < 0.05f && dragged.foam < 0.1f && sailed.wave > 0.5f && sailed.foam > 0.5f, all);
    });
    Test("a submarine far below leaves the surface alone, one just below does not", () =>
    {
        (float wave, float foam) Above(float y) { using var r = New(Box(12, 60, 4f, 0f), Sea(0f)); for (int i = 0; i < 240; i++) r.Step(Pose.Level(y) with { Pz = i * 10f / 60f }); var a = r.Around(); float h = 0f, f = 0f; for (int i = 0; i < a.Length; i += 4) { h = MathF.Max(h, MathF.Abs(a[i])); f = MathF.Max(f, a[i + 3]); } return (h, f); }
        var deep = Above(-44f); var shallow = Above(-5f); string all = $"wave and foam: 40 m down {deep.wave:0.000} {deep.foam:0.000}, 1 m down {shallow.wave:0.000} {shallow.foam:0.000}"; Console.WriteLine("        " + all);
        Check(deep.wave < 0.02f && deep.foam < 0.02f && shallow.wave > 0.1f, all);
    });
    Test("no view of a storm gives an invalid or absurdly bright pixel", () =>
    {
        using var r = New(Ship(16, 90, 3f), Sea(3f, 1f)); for (int i = 0; i < 240; i++) r.Step(Pose.Level(-0.5f)); var rnd = new Random(5); r.Picture(new(20, 9, 60), default); int bad = 0; string where = "";
        for (int i = 0; i < 60; i++)
        {
            var eye = new System.Numerics.Vector3((float)rnd.NextDouble() * 80 - 40, i % 3 == 0 ? 0.3f + (float)rnd.NextDouble() * 4 : 5 + (float)rnd.NextDouble() * 60, (float)rnd.NextDouble() * 120 - 60);
            var at = i % 5 == 0 ? eye - new System.Numerics.Vector3(0.01f, 20, 0.02f) : i % 5 == 1 ? eye + new System.Numerics.Vector3(60, 0, (float)rnd.NextDouble() * 80 - 40) : new System.Numerics.Vector3(0, 2, (float)rnd.NextDouble() * 60 - 30);
            var p = r.Picture(eye, at); for (int k = 0; k < p.Length; k++) if (!(p[k] >= 0f && p[k] < 40f)) { bad++; if (where == "") where = $"first: {p[k]} in view {i}, pixel {k / 4 % 480},{k / 4 / 480}, eye {eye}"; }
        }
        Check(bad == 0, $"{bad} bad values, {where}");
    });
    Test("spray shows against the open sky, after the game has drawn it, and nowhere twice", () =>
    {
        using var r = New(Box(12, 60, 3f, 0f), Sea(3f, 0.6f)); var p = Pose.Level(-1f); for (int i = 0; i < 360; i++) { p.Pz += 12f / 60f; r.Step(p); }
        var (before, after, open) = r.Late(new(p.Px + 14f, 1.2f, p.Pz + 44f), new(p.Px, 5f, p.Pz + 26f)); int early = 0, late = 0, twice = 0, sky = 0, solid = 0;
        for (int i = 0; i < open.Length; i++)
        {
            float was = MathF.Abs(before[i * 4] - 0.2f) + MathF.Abs(before[i * 4 + 1] - 0.4f), now = MathF.Abs(after[i * 4] - before[i * 4]) + MathF.Abs(after[i * 4 + 1] - before[i * 4 + 1]);
            if (open[i]) { sky++; if (was > 0.002f) early++; if (now > 0.05f) late++; } else { solid++; if (now > 0f) twice++; }
        }
        Console.WriteLine($"        {sky} pixels of sky, {late} of them with spray; {solid} others, {twice} drawn again; {early} drawn too early"); Check(early == 0, $"{early} pixels of sky were drawn before the sky");
        Check(late > sky / 50, $"only {late} of {sky} pixels of sky show spray"); Check(twice == 0, $"{twice} pixels were drawn twice");
        // From under water the game lays its own sea over the picture in between, and that belongs in front of all spray.
        // The deeper the eye, the less of it is left, also in front of the ship, where the game's sea is nearly clear.
        float[] glare = new float[2];
        for (int k = 0; k < 2; k++)
        {
            r.Dive = k == 0 ? 0.01f : 6f; (before, after, open) = r.Late(new(p.Px + 14f, -6f, p.Pz + 44f), new(p.Px, 3f, p.Pz + 26f)); int behind = 0, front = 0; sky = 0;
            for (int i = 0; i < open.Length; i++)
            {
                if (open[i]) { sky++; if (MathF.Abs(before[i * 4] - 0.2f) + MathF.Abs(before[i * 4 + 1] - 0.4f) > 0.05f) behind++; } glare[k] += MathF.Max(before[i * 4] - 0.2f, 0f);
                if (MathF.Abs(after[i * 4] - before[i * 4]) + MathF.Abs(after[i * 4 + 1] - before[i * 4 + 1]) > 0f) front++;
            }
            Console.WriteLine($"        from {r.Dive} m under water: {behind} of {sky} pixels of sky with spray behind the sea, {front} with spray in front of it, glare {glare[k]:F0}"); Check(front == 0, $"spray lies in front of the sea in {front} pixels"); if (k == 0) Check(behind > sky / 50, "no spray in view from below, so nothing was tested");
        }
        Check(glare[1] < glare[0] * 0.1f, "spray seen through metres of water is as bright as in the air");
        // Above water with only our sea switched off, the game's own comes in between as well, and there spray belongs in front of it.
        r.Dive = 0f; r.Stock = true; (before, after, open) = r.Late(new(p.Px + 14f, 1.2f, p.Pz + 44f), new(p.Px, 5f, p.Pz + 26f)); early = late = sky = 0;
        for (int i = 0; i < open.Length; i++) if (open[i]) { sky++; if (MathF.Abs(before[i * 4] - 0.2f) + MathF.Abs(before[i * 4 + 1] - 0.4f) > 0.002f) early++; if (MathF.Abs(after[i * 4] - before[i * 4]) + MathF.Abs(after[i * 4 + 1] - before[i * 4 + 1]) > 0.05f) late++; }
        Console.WriteLine($"        with the game's sea: {late} of {sky} open pixels with spray in front of it, {early} behind it"); Check(early == 0 && late > sky / 50, "spray above water is hidden behind the game's sea");
    });

    Test("simulating and drawing allocates nothing per frame", () =>
    { using var r = New(Ship(16, 90, 3f), Sea(3f, 1f)); var pose = Pose.Level(0f); for (int i = 0; i < 30; i++) r.Step(pose); long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 100; i++) r.Step(pose); long bytes = GC.GetAllocatedBytesForCurrentThread() - before; Check(bytes < 5000, $"{bytes} bytes in 100 steps"); });
    Check(gpu.RemovedReason == 0, "the GPU device was lost");
}

Console.WriteLine($"\n{passed} passed, {failed} failed, {skipped} skipped");
return failed == 0 ? 0 : 1;

/// <summary>One ship in one sea on the GPU, stepped by hand and read back.</summary>
sealed unsafe class Rig : IDisposable
{
    private readonly GpuDevice g; private readonly WaterGpu water; private readonly FrameInput input = new FrameInput(); private readonly int drops; private Pose last;
    public readonly CraftBody Body; public WaveState Sea; public float[]? Land; public float Wind, Own = float.NaN; private readonly int grid;
    /// <summary>Height of the ship's and the land's own waves at a place.</summary>
    public float At(float[] around, float x, float z, int what = 0) { float c = water.Reach * 2 / grid; int i = (int)MathF.Floor(x / c) & grid - 1, j = (int)MathF.Floor(z / c) & grid - 1; return around[(j * grid + i) * 4 + what]; }
    /// <summary>The game moves its origin in a frame that is too short for a step of the water.</summary>
    public void Shift() { input.Seconds = 0.0001f; input.NewOrigin = true; Body.Jumped = true; water.Simulate(input); input.NewOrigin = false; }
    public int DropsIn(float x0, float x1, float z0, float z1, float above)
    {
        var b = g.ReadBack(water.DropList, WaterGpu.DropBytes); int n = 0;
        for (int i = 0; i < drops; i++) { int at = i * WaterGpu.DropBytes; if (BitConverter.ToSingle(b, at + 32) <= 0f) continue; float x = BitConverter.ToSingle(b, at), y = BitConverter.ToSingle(b, at + 4), z = BitConverter.ToSingle(b, at + 8); if (y > above && x > x0 && x < x1 && z > z0 && z < z1) n++; }
        return n;
    }
    public Rig(GpuDevice gpu, Func<string, byte[]> code, float[] table, DeckMap map, WaveState sea, int grid, int drops)
    { g = gpu; Sea = sea; this.drops = drops; this.grid = grid; var o = new WaterOptions { Grid = grid, Drops = drops, Levels = 1 }; water = new WaterGpu(g, o, code, table); Body = new CraftBody(g, map, o.DeckCells); g.Default(); }

    public void Step(Pose pose)
    {
        float dt = 1f / 60f; Sea.Time += dt; ref var d = ref input.Data; d.Wave = new(Sea.Amplitude, Sea.Frequency, Sea.Chop, Sea.Time); d.WaveB = new(Sea.Smooth, Sea.Speed, Sea.Octaves, 0); d.WaveDir = new(Sea.Cos, Sea.Sin, 0, 0);
        d.Eye = new(0, 0, 0, Sea.Time); d.Sun = new(0, 1, 0, 0); d.SeaPlane.W = Wind; input.Seconds = dt * 1.0001f; input.WaveTimeOld = Sea.Time - dt; input.Crafts[0] = Body; input.Poses[0] = last = pose; input.Speeds[0] = Own;
        input.Land = Land; input.LandCells = Land == null ? 0 : 128; input.LandSize = 4; input.LandVersion = 1; water.Simulate(input);
    }
    public void Enclose(ulong[] inside, float floor) => Body.Enclose(g, inside, floor)?.Dispose();
    public void Fill(float depth) { Step(Pose.Level(50f)); var b = Bed(); var d = new float[b.Length * 4]; for (int i = 0; i < b.Length; i++) if (b[i] > -1000f) d[i * 4] = depth; fixed (float* p = d) g.Update(WaterGpu.DeckOf(Body), p, Body.CellsX * 16); Body.Jumped = true; }
    public void See(float[] depth, float far, float near) { Fill(0.2f); fixed (float* p = depth) { using var t = g.Texture(Body.CellsX, Body.CellsZ, Format.R32F, pixels: p, pixelBytes: 4); water.BedFrom(Body, t, far, near); } }
    public bool Flat() { var d = Deck(); float s = 0; for (int i = 0; i < d.Length; i += 4) s += d[i]; return s > 0; }
    public float[] Deck() => Floats(g.ReadBack(WaterGpu.DeckOf(Body), 16));
    private static float[] Floats(byte[] b) { var f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    public float[] Around() => Halves(g.ReadBack(water.Around, 8));
    public byte[] Air() => g.ReadBack(water.Air, 4);
    public static Resource Junk(GpuDevice g, int count, uint value) { var junk = new uint[count]; Array.Fill(junk, value); fixed (uint* p = junk) return g.Structured(count, 4, p); }
    public float[] WindWaves() { var b = Halves(g.ReadBack(water.WindWaves, 8)); var h = new float[256 * 256]; for (int i = 0; i < h.Length; i++) h[i] = b[i * 4 + 1]; return h; }
    public float[] Sky() => Halves(g.ReadBack(water.SkyMap, 8));
    /// <summary>Show the water a finished picture of one colour: open sky, or a wall close by.</summary>
    public void Look(System.Numerics.Vector3 eye, System.Numerics.Vector3 at, System.Numerics.Vector3 c, bool wall)
    { Picture(eye, at); g.Targets(colour!, depth!); g.Clear(colour!, c.X, c.Y, c.Z, 1); g.ClearDepth(depth!, wall ? 0.5f : 0f); water.Finish(input, GpuDevice.TargetOf(colour!, depth!), true); }
    /// <summary>The picture as it is when the game lays its sky over it, how it ends, and which pixels show no more than sky.</summary>
    public (float[] before, float[] after, bool[] open) Late(System.Numerics.Vector3 eye, System.Numerics.Vector3 at)
    {
        var before = Picture(eye, at, true, () => { g.Clear(colour!, 0.2f, 0.4f, 0.8f, 1f); g.Targets(colour!, depth!); }, false); var z = Floats(g.ReadBack(depth!, 4)); var open = new bool[z.Length]; for (int i = 0; i < z.Length; i++) open[i] = z[i] <= 0f;
        g.Targets(colour!, depth!); water.Finish(input, GpuDevice.TargetOf(colour!, depth!), false); return (before, Halves(g.ReadBack(colour!, 8)), open);
    }
    public float[] Bed() { var b = g.ReadBack(Body.Bed, 4); var f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    public float[] SeaMesh(int level) { water.MeshWaves(input); var b = g.ReadBack(water.Waves, 4); var f = new float[131 * 131]; Buffer.BlockCopy(b, level * f.Length * 4, f, 0, f.Length * 4); return f; }
    public double Volume() { var d = Deck(); double v = 0; for (int i = 0; i < d.Length; i += 4) v += d[i]; return v * Body.CellSize * Body.CellSize; }
    public float LocalX(int x) => Body.Map.OriginX - Body.Map.Size * 0.5f + (x + 0.5f) * Body.CellSize;
    public float LocalZ(int z) => Body.Map.OriginZ - Body.Map.Size * 0.5f + (z + 0.5f) * Body.CellSize;
    /// <summary>Drops in flight: all, near the bow third, near the stern third.</summary>
    public (int all, int bow, int stern) Spray()
    {
        var counted = g.ReadBack(water.Counters, 4); int n = BitConverter.ToInt32(counted, 20) + BitConverter.ToInt32(counted, 36), bow = 0, stern = 0; var b = g.ReadBack(water.DropList, WaterGpu.DropBytes); float half = Body.Map.Length * Body.Map.Size * 0.5f;
        for (int i = 0; i < drops; i++) { if (BitConverter.ToSingle(b, i * WaterGpu.DropBytes + 32) <= 0f) continue; float z = BitConverter.ToSingle(b, i * WaterGpu.DropBytes + 8) - last.Pz; if (z > half / 3) bow++; else if (z < -half / 3) stern++; }
        return (n, bow, stern);
    }
    private static float[] Halves(byte[] b) { var f = new float[b.Length / 2]; for (int i = 0; i < f.Length; i++) f[i] = (float)BitConverter.ToHalf(b, i * 2); return f; }
    private Resource? colour, depth; /// <summary>How far under water the eye is, where the game draws its own sea, and whether it does so above water too.</summary>
    public float Dive; public bool Stock;
    /// <summary>The water alone, 480 x 270, in floating point so that nothing invalid can hide.</summary>
    /// <summary>The picture with something solid in it. Side gives its distance, brightness and height for the direction of a pixel.</summary>
    public (float[] picture, float[] paint, float[] high) Hull(System.Numerics.Vector3 eye, System.Numerics.Vector3 at, Func<System.Numerics.Vector3, (float depth, float paint, float high)> side)
    {
        const int W = 480, H = 270; var f = System.Numerics.Vector3.Normalize(at - eye); var r = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(System.Numerics.Vector3.UnitY, f)); var u = System.Numerics.Vector3.Cross(f, r);
        float sy = 1.7f, sx = sy * H / W, near = 0.1f, far = 12000f, k = near / (far - near); var z = new float[W * H]; var c = new Half[W * H * 4]; float[] paint = new float[W * H], high = new float[W * H];
        for (int i = 0; i < z.Length; i++)
        {
            var s = side(f + r * (((i % W + 0.5f) / W * 2 - 1) / sx) + u * ((1 - (i / W + 0.5f) / H * 2) / sy)); z[i] = s.depth > 0f ? near * far / (far - near) / s.depth - k : 0f; paint[i] = s.paint; high[i] = s.high;
            c[i * 4] = c[i * 4 + 1] = c[i * 4 + 2] = (Half)s.paint; c[i * 4 + 3] = (Half)1f;
        }
        Resource depths, colours; fixed (float* p = z) depths = g.Texture(W, H, Format.R32F, pixels: p, pixelBytes: 4); fixed (Half* p = c) colours = g.Texture(W, H, Format.Rgba16F, pixels: p, pixelBytes: 8);
        using (depths) using (colours) return (Picture(eye, at, true, () => { g.Copy(depth!, depths); g.Copy(colour!, colours); }), paint, high);
    }
    public float[] Picture(System.Numerics.Vector3 eye, System.Numerics.Vector3 at, bool deck = true, Action? before = null, bool finish = true)
    {
        const int W = 480, H = 270; colour ??= g.Texture(W, H, Format.Rgba16F, target: true); depth ??= g.Texture(W, H, Format.R32F, depth: true);
        System.Numerics.Vector3 f = System.Numerics.Vector3.Normalize(at - eye), up = MathF.Abs(f.Y) > 0.98f ? System.Numerics.Vector3.UnitZ : System.Numerics.Vector3.UnitY, r = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(up, f)), u = System.Numerics.Vector3.Cross(f, r);
        float sy = 1.7f, sx = sy * H / W, near = 0.1f, far = 12000f, k = near / (far - near); static float Dot(System.Numerics.Vector3 a, System.Numerics.Vector3 b) => System.Numerics.Vector3.Dot(a, b);
        var m = new System.Numerics.Matrix4x4(r.X * sx, u.X * sy, -f.X * k, f.X, r.Y * sx, u.Y * sy, -f.Y * k, f.Y, r.Z * sx, u.Z * sy, -f.Z * k, f.Z, -Dot(r, eye) * sx, -Dot(u, eye) * sy, Dot(f, eye) * k + near * far / (far - near), -Dot(f, eye));
        System.Numerics.Matrix4x4.Invert(m, out var inverse); ref var d = ref input.Data; d.ViewProj = *(F44*)&m; d.InvViewProj = *(F44*)&inverse; d.Eye = new(eye.X, eye.Y, eye.Z, Sea.Time);
        d.Sun = new(0.45f, 0.63f, 0.63f, 1); d.Light(new(0.3f, 0.28f, 0.25f, 0), new(0.72f, 0.72f, 0.72f, 0)); d.Fog = new(0.8f, 0.88f, 0.78f, -0.00075f); d.Body = new(0.002f, 0.062f, 0.094f, 7f); d.SeaPlane = new(0, 0, 0, 0.6f); d.Hull = new(last.Px, last.Py, last.Pz, 90f);
        d.DryPos = new(0, -9999, 0, 0); d.DrySize = default; d.DryTurn = new F44 { A = new(1, 0, 0, 0), B = new(0, 1, 0, 0), C = new(0, 0, 1, 0), D = new(0, 0, 0, 1) }; input.DrawSea = Dive <= 0f && !Stock; d.SunLight.W = Dive; input.DrawSpray = input.Linear = true; input.DrawDeck = deck; // gamma encoding would turn an invalid value into black
        g.Default(); g.Targets(colour, depth); g.ClearDepth(depth, 0); before?.Invoke(); water.Draw(input, GpuDevice.TargetOf(colour, depth)); if (finish) water.Finish(input, GpuDevice.TargetOf(colour, depth), false); return Halves(g.ReadBack(colour, 8));
    }
    public void Dispose() { Body.Dispose(); water.Dispose(); colour?.Dispose(); depth?.Dispose(); }
}
