using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static class PieceTests
{
    private static readonly PieceShapes shapes = new(); private static readonly Matter[] matters = [Matter.Metal, Matter.Alloy, Matter.Wood, Matter.Stone, Matter.Glass, Matter.Rubber];

    public static void Run()
    {
        Test("pieces: the corner of the mesh has 28 bytes", () => Check(System.Runtime.CompilerServices.Unsafe.SizeOf<PieceVertex>() == 28, "size changed"));
        Test("pieces: a rotation made from axes turns like them", () =>
        {
            var q = Q4.None.After(new V3(0.7f, -1.1f, 0.4f), 0.9f).After(new V3(-0.2f, 2f, 1f), 0.8f); var p = new Pose { Right = q.Turn(new V3(1, 0, 0)), Up = q.Turn(V3.Up), Ahead = q.Turn(new V3(0, 0, 1)) };
            var v = new V3(0.3f, -2f, 5f); float off = (Q4.From(p).Turn(v) - p.Turn(v)).Length; Check(off < 1e-4f, $"off by {off}"); Check((q.Back.Turn(q.Turn(v)) - v).Length < 1e-4f, "Back does not undo Turn");
        });
        Test("pieces: paint is never read as a switch or thrown away", () =>
        {
            foreach (uint paint in new[] { 0u, 0xffffffffu, 0xfc123456u, 0x00ffffffu }) foreach (float burnt in new[] { 0f, 0.4f, 1f }) foreach (bool skin in new[] { false, true })
            { uint c = PieceWriter.Paint(paint, burnt, skin); Check((c >> 8 & 7) == 0 && (c >> 16 & 7) == 0 && (c >> 24 & 7) == 0 && c >> 24 is > 0 and < 253 && (c & 7) is 0 or 3, $"{paint:X8} at {burnt} became {c:X8}"); }
        });
        Shapes(); Walls(); Ways(); Water(); Ceilings(); Time();
    }

    private static (int, int, int) Key(V3 p) => ((int)MathF.Round(p.X * 20000f), (int)MathF.Round(p.Y * 20000f), (int)MathF.Round(p.Z * 20000f));

    private static void Shapes()
    {
        Test("pieces: every shape is closed, faces outwards, stays in its box and keeps its ceilings", () =>
        {
            int most = 0, sum = 0, bad = 0; string first = "";
            for (int n = 0; n < shapes.All.Length; n++)
            {
                var s = shapes.All[n]; int corners = s.Corners.Length + s.Rim.Length; most = Math.Max(most, corners); sum += corners; var edges = new Dictionary<((int, int, int), (int, int, int)), int>(); string why = "";
                if (corners > PieceLimits.MostCorners || s.Feet.Length is < 3 or > 8) why = $"{corners} corners, {s.Feet.Length} feet"; if (s.Skin.Length != s.Corners.Length || s.Normals.Length != s.Corners.Length || s.Face.Length != s.Corners.Length || s.RimInner.Length != s.Rim.Length) why = "arrays of different length";
                foreach (var c in s.Corners) if (!(MathF.Max(MathF.Abs(c.X), MathF.Max(MathF.Abs(c.Y), MathF.Abs(c.Z))) < 1.001f)) why = "a corner is outside of the box"; float volume = 0f;
                for (int t = 0; t < s.Triangles.Length; t += 3)
                {
                    V3 a = s.Corners[s.Triangles[t]], b = s.Corners[s.Triangles[t + 1]], c = s.Corners[s.Triangles[t + 2]]; var cross = V3X.Cross(b - a, c - a); volume += V3.Dot(a, V3X.Cross(b, c)) / 6f;
                    var mean = s.Normals[s.Triangles[t]] + s.Normals[s.Triangles[t + 1]] + s.Normals[s.Triangles[t + 2]]; if (cross.Length > 1e-3f && V3.Dot(cross, mean) < -1.5f * cross.Length) why = "a normal points inwards"; // at the tip of a torn edge one corner may lean over, because both sides share it
                    void Edge(V3 p, V3 q) { var (i, j) = (Key(p), Key(q)); if (i == j) return; edges[(i, j)] = edges.GetValueOrDefault((i, j)) + 1; } Edge(a, b); Edge(b, c); Edge(c, a);
                }
                foreach (var (e, times) in edges) if (edges.GetValueOrDefault((e.Item2, e.Item1)) != times) why = "it is not closed"; if (!(volume > 0f) || MathF.Abs(volume / 8f - s.Volume) > 0.01f) why = $"volume {volume / 8f} against {s.Volume}";
                if (why != "") { bad++; if (first == "") first = $"shape {n}: {why}"; }
            }
            Note($"{shapes.All.Length} shapes, {(float)sum / shapes.All.Length:0} corners on average, {most} at most"); Check(bad == 0, $"{bad} of {shapes.All.Length} are wrong, first {first}");
        });
        Test("pieces: a cut keeps its volume, its parts lie in the box, and there are about as many as asked for", () =>
        {
            float least = 1f, longest = 0f, metal = 1f; foreach (bool brittle in new[] { false, true }) foreach (var m in matters) foreach (var size in new V3[] { new(1, 1, 1), new(1, 2, 1), new(4, 1, 1), new(3, 3, 3) }) foreach (int parts in new[] { 2, 3, 5, 8, 12 }) for (uint seed = 1; seed < 12; seed++)
            {
                var cut = shapes.Cut(m, brittle, size, parts, seed); float volume = 0f; string what = $"{m}{(brittle ? ", burnt" : "")} {size.X} x {size.Y} x {size.Z} in {parts}"; float whole = cut.Size.X * cut.Size.Y * cut.Size.Z; Check(MathF.Abs(whole - size.X * size.Y * size.Z) < 1e-3f, $"{what}: another box");
                Check(cut.Shapes.Length >= Math.Min(parts, 12) * 0.4f && cut.Shapes.Length <= parts * 1.5f + 1f, $"{what}: {cut.Shapes.Length} parts");
                for (int i = 0; i < cut.Shapes.Length; i++)
                {
                    V3 a = cut.At[i], h = cut.Half[i]; Check(MathF.Abs(a.X) + h.X < 1.001f && MathF.Abs(a.Y) + h.Y < 1.001f && MathF.Abs(a.Z) + h.Z < 1.001f, $"{what}: part {i} sticks out"); volume += h.X * h.Y * h.Z * shapes.All[cut.Shapes[i]].Volume;
                    float[] sides = [h.X * cut.Size.X, h.Y * cut.Size.Y, h.Z * cut.Size.Z]; Array.Sort(sides); if (m != Matter.Wood || brittle) longest = MathF.Max(longest, sides[2] / sides[1]);
                }
                if (!brittle && m is (Matter.Metal or Matter.Alloy or Matter.Glass)) { if (m != Matter.Glass) metal = MathF.Min(metal, volume); } // torn plates and shards: filled up they would be bricks
                else { least = MathF.Min(least, volume); Check(volume > (m == Matter.Wood && !brittle ? 0.8f : 0.85f) && volume < 1.15f, $"{what}: {volume:P0} of the volume is left"); }
            }
            Note($"least volume {least:P0}, of metal {metal:P0}, longest part {longest:0.0} times its width"); Check(metal > 0.2f, "too little is left of metal"); Check(longest < 3.4f, $"a part is {longest:0.0} times as long as wide");
        });
    }

    /// <summary>Sea and land at fixed heights. Counts the questions.</summary>
    private sealed class Flat : IPieceGround { public float Sea = float.NaN, Land = float.NaN; public int Asked; public bool Mad; public float OverSea(V3 at) { Asked++; return Mad ? float.NaN : float.IsNaN(Sea) ? Blast.Nothing : at.Y - Sea; } public float OverLand(V3 at) => Mad ? float.NaN : float.IsNaN(Land) ? Blast.Nothing : at.Y - Land; }

    /// <summary>Pieces with one craft, a sea and a mesh.</summary>
    private sealed class World
    {
        public readonly Pieces P; public readonly Gusts Gusts = new(); public readonly Flat Ground = new(); public readonly PieceWriter Writer = new(); public PieceVertex[] V; public ushort[] I; public V3 Eye = new(0, 8, -25), Wind, Anchor; public Q4 Turn = Q4.None; public uint Seed = 1;
        public World(Quality q = Quality.High, IHull? hull = null) { P = new(PieceLimits.For(q), shapes); V = new PieceVertex[P.Limits.Vertices]; I = new ushort[P.Limits.Indices]; P.Carriers[0] = new Carrier { Here = true, Pose = Pose.Level(default), Grid = hull }; }
        public ref Carrier Craft => ref P.Carriers[0];
        public void Step(float dt = 1f / 60f)
        {
            ref var h = ref Craft; if (h.Here) { h.Pose.At += h.Speed * dt; h.Centre = h.Pose.At; Turn = Turn.After(h.Spin, dt); h.Pose.Right = Turn.Turn(new V3(1, 0, 0)); h.Pose.Up = Turn.Turn(V3.Up); h.Pose.Ahead = Turn.Turn(new V3(0, 0, 1)); }
            P.Step(dt, Eye, Wind, Gusts, Ground); for (int i = 0; i < Gusts.Count; i++) Gusts.List[i].Age += dt;
        }
        public void Run(float seconds, float dt = 1f / 60f, Action? each = null) { for (int n = (int)MathF.Round(seconds / dt); n > 0; n--) { Step(dt); each?.Invoke(); } }
        public int Break(V3 at, Fate fate, Matter m = Matter.Metal, float size = 1f) { ref var h = ref Craft; var box = h.Pose; box.At = at; return P.Break(new Wreck { Box = box, Size = new V3(size, size, size), InCraft = h.Pose.Into(at - h.Pose.At), Speed = h.SpeedAt(at), Spin = h.Spin, Fill = 1f, Fate = fate, Matter = m, Paint = 0xc0808080u, Seed = Seed++ }, Gusts, Eye); }
        public void Blast(V3 at, float size, Contact contact = Contact.Free) => Gusts.List[Gusts.Count++] = new Gust { At = at, Size = size, Contact = contact };
        public void Write() => Writer.Write(P, Anchor, Eye, V, I);
        public IEnumerable<int> Alive() { for (int i = 0; i < P.List.Length; i++) if (P.List[i].Used) yield return i; }
        public V3 Local(int i) { ref var c = ref P.List[i]; P.Place(i, out var at, out _); return Craft.Pose.Into(at - Craft.Pose.At); }
    }

    private static void Walls()
    {
        foreach (float dt in new[] { 1f / 60f, 1f / 24f, 0.1f }) Test($"pieces: none goes through a deck of one block at 90 m/s and {1f / dt:0} frames a second", () =>
        {
            int hits = 0, through = 0; float deepest = 9f; for (int k = 0; k < 40; k++)
            {
                var w = new World(hull: new Grid().Box(-40, 40, 0, 0, -40, 40)); w.Break(new V3(k * 0.37f % 1f, 7f + k * 0.13f, k * 0.61f % 1f), Fate.Struck, matters[k % 6], k % 3 == 0 ? 2f : 1f); uint dice = (uint)k; foreach (int i in w.Alive()) { ref var c = ref w.P.List[i]; dice = dice * 1664525u + 1013904223u; float side = (dice >> 24) / 255f * 1.2f, turn = (dice >> 16 & 255) / 40f; c.Speed = new V3(MathF.Cos(turn) * side, -1f, MathF.Sin(turn) * side).Unit(V3.Up) * 90f; }
                w.Run(1.5f, dt, () => { foreach (int i in w.Alive()) { ref var c = ref w.P.List[i]; if (c.Rides) continue; if (MathF.Abs(c.At.X) > 39f || MathF.Abs(c.At.Z) > 39f) continue; if (c.At.Y < 3f) hits++; if (c.At.Y < -0.5f) through++; else deepest = MathF.Min(deepest, c.At.Y); } });
            }
            Note($"lowest middle {deepest:0.00} m, the deck is from -0.5 to 0.5"); Check(hits > 100, "none came near the deck"); Check(through == 0, $"{through} times one was below the deck");
        });
        Test("pieces: what lies on a craft that sails and turns stays where it lies", () =>
        {
            var w = new World(hull: new Grid().Box(-12, 12, 0, 0, -12, 12)); w.Craft.Speed = new V3(0, 0, 30); w.Craft.Spin = new V3(0, 0.25f, 0.02f); for (int k = 0; k < 8; k++) w.Break(w.Craft.Pose.Point(new V3(k * 2 - 7, 2f, k % 3)), Fate.Struck, matters[k % 6]); int born = w.P.Count;
            w.Run(5f, each: () => w.Eye = w.Craft.Pose.At + new V3(0, 8, -20)); var was = new Dictionary<int, V3>(); foreach (int i in w.Alive()) if (w.P.List[i].Rides) was[i] = w.Local(i); Check(was.Count > born / 2, $"only {was.Count} of {born} came to rest"); Check(w.P.Uses(0), "Uses says no");
            float moved = 0f; w.Run(1.5f, each: () => { w.Eye = w.Craft.Pose.At + new V3(0, 8, -20); foreach (var (i, at) in was) if (w.P.List[i].Used) moved = MathF.Max(moved, (w.Local(i) - at).Length); }); Note($"{was.Count} of {born} lie still, largest movement {moved * 1000f:0.0} mm in 1.5 s and 45 m"); Check(moved < 0.01f, $"one moved by {moved} m");
        });
        Test("pieces: dead blocks let them through, and what lay on one falls when it dies", () =>
        {
            var g = new Grid().Box(-9, 9, 0, 0, -9, 9, Cells.Broken); var w = new World(hull: g); w.Break(new V3(0, 2, 0), Fate.Struck); w.Run(1.6f); foreach (int i in w.Alive()) Check(w.P.List[i].At.Y < -2f, "a dead block stopped one");
            g = new Grid().Box(-9, 9, 0, 0, -9, 9); w = new World(hull: g); w.Break(new V3(0, 1.5f, 0), Fate.Struck); w.Run(4f); int lie = w.Alive().Count(i => w.P.List[i].Rides); Check(lie > 1, "none lies on the deck"); g.Box(-9, 9, 0, 0, -9, 9, Cells.Broken); w.Run(1.6f); foreach (int i in w.Alive()) Check(!w.P.List[i].Rides && w.P.List[i].At.Y < -1f, "one hangs in the air");
        });
        Test("pieces: Leave lets them fall, and Uses then says no", () =>
        {
            var w = new World(hull: new Grid().Box(-9, 9, 0, 0, -9, 9)); w.Break(new V3(0, 1.5f, 0), Fate.Struck); w.Break(new V3(4, 1, 0), Fate.Burned); w.Run(0.1f); Check(w.P.Uses(0), "what hangs is not counted"); w.Run(4f); w.P.Leave(0); Check(!w.P.Uses(0) && !w.Craft.Here, "still in use"); int n = w.P.Count; Check(n > 1, "none left"); w.Run(1f); foreach (int i in w.Alive()) Check(w.P.List[i].At.Y < -2f, "one did not fall");
        });
    }

    private static void Ways()
    {
        Test("pieces: a blast blows them away from itself, closer ones faster", () =>
        {
            var w = new World(); w.Blast(default, 10f); float near = 0f, far = 0f; int back = 0, n = 0; for (int k = 0; k < 12; k++) { float a = k * 0.5236f; var way = new V3(MathF.Cos(a), 0.2f, MathF.Sin(a)); w.Break(way * (k % 2 == 0 ? 2f : 7f), Fate.Blown, Matter.Alloy); }
            foreach (int i in w.Alive()) { ref var c = ref w.P.List[i]; n++; if (V3.Dot(c.Speed, c.At) <= 0f) back++; if (c.At.Length < 4.5f) near = MathF.Max(near, c.Speed.Length); else far = MathF.Max(far, c.Speed.Length); Check(c.Speed.Length <= 90.01f, "too fast"); } Note($"up to {near:0} m/s at 2 m and {far:0} m/s at 7 m of a blast of 10 m"); Check(back == 0, $"{back} of {n} flew towards the blast"); Check(near > far * 1.5f, "distance does not matter");
        });
        Test("pieces: shut in, most of them leave through the opening", () =>
        {
            int left = 0, all = 0; for (int k = 0; k < 6; k++)
            {
                var g = new Grid().Room(-5, 5, -3, 3, -5, 5).Box(5, 5, -1, 1, -1, 1, Cells.Broken); var w = new World(hull: g) { Seed = (uint)k * 100 + 1 }; w.Blast(default, 9f, Contact.Inside); w.Gusts.List[0].Vents = 1; w.Gusts.Vents[0] = new Vent { At = new V3(5, 0, 0), Normal = new V3(1, 0, 0), Area = 9f };
                for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) { w.Break(new V3(5, y, z), Fate.Blown); if (y == 0) w.Break(new V3(2, y, z), Fate.Blown, Matter.Alloy); } int born = w.P.Count; w.Run(1.2f); all += born; left += w.Alive().Count(i => w.P.List[i].At.X > 5.5f);
            }
            Note($"{left} of {all} are out after 1.2 s"); Check(left > all * 0.6f, $"only {left} of {all}");
        });
        Test("pieces: what is burnt through sinks down, never flies, and gets smaller", () =>
        {
            var w = new World(hull: new Grid().Box(-12, 12, 0, 0, -12, 12)); w.Craft.Speed = new V3(12, 0, 0); w.Wind = new V3(4, 0, 2); for (int k = 0; k < 5; k++) w.Break(new V3(0, 1 + k, 0), Fate.Burned, matters[k]); var high = new float[w.P.List.Length]; Array.Fill(high, 99f); float side = 0f, up = 0f, small = 1f;
            w.Run(5f, each: () => { foreach (int i in w.Alive()) { ref var c = ref w.P.List[i]; if (c.Rides) continue; var v = c.Speed - w.Craft.Speed; v = new V3(v.X, 0, v.Z); side = MathF.Max(side, v.Length); up = MathF.Max(up, c.Speed.Y); if (c.Age < c.Life) small = MathF.Min(small, c.Scale); } }); Note($"sideways at most {side:0.00} m/s, upwards {up:0.00} m/s, smallest scale {small:0.00}"); Check(side < 1f, $"one went sideways at {side} m/s"); Check(up < 1.5f, $"one went up at {up} m/s"); Check(small < 0.6f, "none got smaller");
        });
        Test("pieces: burnt crumbs lie on a level deck and slide off a steep one", () =>
        {
            foreach (float tilt in new[] { 0f, 0.7f }) { var w = new World(hull: new Grid().Box(-3, 3, 0, 0, -3, 3)); w.Turn = Q4.None.After(new V3(0, 0, 1), 0f); for (int n = 0; n < 20; n++) w.Turn = w.Turn.After(new V3(0, 0, 1), tilt / 20f); w.Step(1e-4f); w.Break(w.Craft.Pose.Point(new V3(0, 1, 0)), Fate.Burned, Matter.Wood); w.Run(5f); int off = w.Alive().Count(i => w.Local(i).Y < -1f || w.Local(i).X < -3.4f), n1 = w.P.Count; Note($"tilted by {tilt * 57.3f:0} degrees: {off} of {n1} are off the deck after 5 s"); Check(tilt == 0f ? off == 0 : off > n1 / 2, "wrong"); }
        });
        Test("pieces: the same blasts give the same pieces, and a pause changes nothing", () =>
        {
            Chunk[] Play(bool pauses) { var w = new World(hull: new Grid().Box(-12, 12, 0, 0, -12, 12)); w.Ground.Sea = -4f; w.Craft.Speed = new V3(3, 0, 9); w.Blast(new V3(0, 1, 0), 8f); for (int k = 0; k < 10; k++) w.Break(new V3(k - 5, 1, 2), k % 3 == 0 ? Fate.Burned : Fate.Blown, matters[k % 6]); for (int k = 0; k < 120; k++) { w.Step(k % 7 == 0 ? 0.03f : 0.016f); if (pauses) for (int j = 0; j < 3; j++) { w.Write(); var was = w.V.ToArray(); int n = w.Writer.Vertices; w.P.Step(0f, w.Eye, w.Wind, w.Gusts, w.Ground); w.Write(); Check(n == w.Writer.Vertices && was.AsSpan().SequenceEqual(w.V), "the mesh changed in a pause"); } } return w.P.List; }
            var a = Play(false); var b = Play(false); var c = Play(true); for (int i = 0; i < a.Length; i++) { Check((a[i].At - b[i].At).Length == 0f && a[i].Used == b[i].Used, "two runs differ"); Check((a[i].At - c[i].At).Length == 0f && a[i].Used == c[i].Used, "a pause changed the run"); }
        });
    }

    private static void Water()
    {
        Test("pieces: wood floats, metal sinks, and each splashes once", () =>
        {
            foreach (var m in new[] { Matter.Wood, Matter.Metal, Matter.Stone })
            {
                var w = new World(); w.Ground.Sea = 0f; int born = w.Break(new V3(0, 6, 0), Fate.Struck, m), splashes = 0; w.Run(4f, each: () => { for (int i = 0; i < w.P.EventCount; i++) if (w.P.Events[i].Deed == PieceDeed.Splash) { splashes++; Check(MathF.Abs(w.P.Events[i].At.Y) < 0.05f, "a splash is not on the surface"); } }); Check(splashes == born, $"{m}: {splashes} splashes of {born} pieces");
                if (m == Matter.Wood) { Check(w.P.Count == born, "wood is gone"); foreach (int i in w.Alive()) Check(MathF.Abs(w.P.List[i].At.Y) < 0.6f, $"wood at {w.P.List[i].At.Y} m"); } else { w.Run(1f); Check(!w.Alive().Any(i => w.P.List[i].At.Y > -1.5f), $"{m} floats"); w.Run(4f); Check(w.P.Count == 0, "what sank is still there"); }
            }
        });
        Test("pieces: what was under water from the start makes no splash above it", () =>
        {
            foreach (var m in new[] { Matter.Wood, Matter.Metal }) { var w = new World(); w.Ground.Sea = 0f; w.Blast(new V3(0, -6, 0), 8f); int born = w.Break(new V3(0, -4, 1), Fate.Blown, m) + w.Break(new V3(3, -5, 1), Fate.Struck, m), splashes = 0; w.Run(4f, each: () => { for (int i = 0; i < w.P.EventCount; i++) if (w.P.Events[i].Deed == PieceDeed.Splash) splashes++; }); Check(splashes == 0, $"{m}: {splashes} splashes of {born} pieces"); }
        });
        Test("pieces: nothing falls through land", () => { var w = new World(); w.Ground.Land = 0f; w.Blast(new V3(0, 0, 0), 12f); for (int k = 0; k < 12; k++) w.Break(new V3(k - 6, 2, 1), Fate.Blown, matters[k % 6]); float low = 9f; w.Run(8f, each: () => { foreach (int i in w.Alive()) low = MathF.Min(low, w.P.List[i].At.Y); }); w.Run(3f); Note($"lowest middle {low:0.00} m, {w.P.Awake} of {w.P.Count} still awake after 11 s"); Check(low > -0.6f, $"one was at {low} m"); Check(w.P.Awake < w.P.Count * 0.2f + 1f, "they do not come to rest"); });
    }

    private static void Ceilings()
    {
        Test("pieces: 5000 blocks never overfill the pool, and cells and questions keep their ceilings", () =>
        {
            foreach (var q in new[] { Quality.Low, Quality.Medium, Quality.High })
            {
                var g = new Grid().Box(-20, 20, 0, 0, -20, 20); var w = new World(q, g); w.Ground.Sea = -5f; if (q == Quality.Medium) { w.P.Limits.Reads = 30; w.P.Limits.Asks = 4; } /* so that it is reached */ int taken = 0, most = 0, reads = 0, asks = 0, corners = 0; for (int k = 0; k < 5000; k++)
                {
                    if (k % 40 == 0) { w.Gusts.Count = 0; w.Blast(new V3(k % 13 - 6, 1, k % 17 - 8), 10f); } if (w.Break(new V3(k % 19 - 9, 1 + k % 5, k % 23 - 11), (Fate)(k % 4), matters[k % 6]) > 0) taken++; Check(w.P.Count <= w.P.Limits.Pieces, "too many"); if (k % 40 != 39) continue; for (int f = 0; f < 12; f++) {
                    g.Reads = w.Ground.Asked = 0; w.Step(); reads = Math.Max(reads, g.Reads); asks = Math.Max(asks, w.Ground.Asked); most = Math.Max(most, w.P.Count); Check(w.P.Count == w.Alive().Count(), "Count is wrong"); Check(g.Reads == w.P.Reads, $"Reads says {w.P.Reads}, it was {g.Reads}"); w.Write(); corners = Math.Max(corners, w.Writer.Vertices); Mesh(w); }
                }
                Note($"{q}: {taken} taken, {w.P.Refused} refused, at most {most} pieces, {reads} cells, {asks} questions, {corners} corners"); Check(taken + w.P.Refused == 5000, "some are not counted"); Check(reads <= w.P.Limits.Reads && asks <= w.P.Limits.Asks, "over a ceiling");
            }
        });
        Test("pieces: a mesh that is too small is not overrun", () =>
        {
            var w = new World(); for (int k = 0; k < 24; k++) w.Break(new V3(k % 6, 5, k / 6), Fate.Cut); foreach (var (v, i) in new[] { (0, 0), (40, 60), (500, 60000), (30000, 700), (3000, 6000) })
            { Array.Fill(w.V, new PieceVertex { Uv = 7777 }); Array.Fill(w.I, (ushort)7777); w.Writer.Write(w.P, default, w.Eye, w.V.AsSpan(0, v), w.I.AsSpan(0, i)); Check(w.Writer.Vertices <= v && w.Writer.Indices <= i, "too much"); Check((v == w.V.Length || w.V[v].Uv == 7777) && (i == w.I.Length || w.I[i] == 7777), "written behind the end"); Mesh(w); }
        });
        Test("pieces: a hot band never grows beyond its shape, and has no width where it is cold", () =>
        {
            int narrow = 0, all = 0; var w = new World { Eye = new V3(0, 5, -3) }; w.Break(new V3(0, 5, 0), Fate.Cut); int keep = w.Alive().First(); foreach (int i in w.Alive()) if (i != keep) w.P.List[i].Scale = 0f; ref var c = ref w.P.List[keep]; c.Half = new V3(0.5f, 0.3f, 0.4f); c.Radius = 0.7f;
            for (int k = 0; k < shapes.All.Length; k++) foreach (float heat in new[] { 1f, 0.5f, 0.25f })
            {
                var s = shapes.All[k]; if (s.RimTriangles.Length == 0) continue; c.Shape = (ushort)k; c.Heat = heat; c.Seed = (uint)k * 7919u; w.Write(); int from = s.Corners.Length; Check(w.Writer.Vertices == from + s.Rim.Length, "another number of corners");
                for (int i = 0; i < s.Rim.Length; i += 2) { Check(s.RimInner[i] != s.RimInner[i + 1], "a pair has two hot or two cool corners"); var d = s.Rim[i] - s.Rim[i + 1]; float full = new V3(d.X * c.Half.X, d.Y * c.Half.Y, d.Z * c.Half.Z).Length, wide = (w.V[from + i].At - w.V[from + i + 1].At).Length; all++; if (wide < full * 0.05f) narrow++; Check(wide < full + 1e-3f, $"shape {k}: a band of {full:0.000} m is {wide:0.000} m wide"); }
            }
            Note($"{narrow} of {all} places have no width"); Check(narrow > all / 5 && narrow < all, "it does not taper");
        });
        Test("pieces: 5 km further the mesh is the same", () =>
        {
            var by = new V3(5000, 0, -5000); World Make() { var w = new World(hull: new Grid().Box(-12, 12, 0, 0, -12, 12)); w.Craft.Speed = new V3(2, 0, 5); w.Blast(new V3(0, 1, 0), 8f); for (int k = 0; k < 10; k++) w.Break(new V3(k - 5, 2, 2), k % 3 == 0 ? Fate.Burned : Fate.Blown, matters[k % 6]); w.Run(0.4f); return w; }
            var a = Make(); var b = Make(); b.P.Shift(by); b.Eye += by; b.Anchor += by; a.Write(); b.Write(); float off = 0f; Check(a.Writer.Vertices == b.Writer.Vertices && a.Writer.Vertices > 500, "another number of corners"); for (int i = 0; i < a.Writer.Vertices; i++) { off = MathF.Max(off, (a.V[i].At - b.V[i].At).Length); Check(a.V[i].Colour == b.V[i].Colour && a.V[i].Uv == b.V[i].Uv, "paint or texture changed"); } Note($"off by at most {off * 1000f:0.00} mm"); Check(off < 0.003f, $"off by {off} m");
        });
        Test("pieces: with NaN in, no NaN comes out, and it goes on", () =>
        {
            float nan = float.NaN; var bad = new V3(nan, 1, float.PositiveInfinity); for (int k = 0; k < 9; k++)
            {
                var w = new World(hull: new Grid().Box(-12, 12, 0, 0, -12, 12)); w.Ground.Sea = -3f; w.Blast(new V3(0, 1, 0), 8f); w.Gusts.List[0].Vents = 1; w.Gusts.Vents[0] = new Vent { At = new V3(3, 0, 0), Normal = new V3(1, 0, 0), Area = 4f }; void More() { for (int i = 0; i < 6; i++) w.Break(new V3(i - 3, 2, 2), (Fate)(i % 4), matters[i]); } More(); w.Run(0.1f);
                switch (k) { case 0: w.Wind = bad; break; case 1: w.Gusts.List[0].At = bad; w.Gusts.List[0].Age = 0f; break; case 2: w.Gusts.List[0].Size = nan; w.Gusts.List[0].Age = 0f; break; case 3: w.Gusts.Vents[0].At = bad; break; case 4: w.Craft.Speed = bad; break; case 5: w.Craft.Pose.Right = bad; break; case 6: w.Ground.Mad = true; break; case 7: foreach (int i in w.Alive()) if (i % 2 == 0) w.P.List[i].Speed = bad; break; case 8: w.P.Break(new Wreck { Box = new Pose { At = bad }, Size = bad, Speed = bad, Fill = nan }, w.Gusts, w.Eye); w.P.Break(new Wreck { Box = Pose.Level(new V3(0, 3, 0)), Size = new V3(1, 1, 1), Speed = bad, Fill = 1 }, w.Gusts, bad); break; }
                More(); for (int n = 0; n < 60; n++) { w.P.Step(1f / 60f, w.Eye, w.Wind, w.Gusts, w.Ground); w.Write(); Mesh(w, $"case {k}: "); for (int i = 0; i < w.P.EventCount; i++) Check(w.P.Events[i].At.Finite && w.P.Events[i].Speed.Finite, $"case {k}: an event has NaN"); } Check(k == 5 || w.P.Count > 0, $"case {k}: all are gone");
            }
        });
    }

    /// <summary>What must hold for any mesh.</summary>
    private static void Mesh(World w, string what = "")
    {
        int v = w.Writer.Vertices, next = 0; for (int r = 0; r <= PieceLimits.MostLooks; r++) { if (w.Writer.Length[r] == 0) continue; Check(w.Writer.First[r] == next, what + "a run starts elsewhere"); next += w.Writer.Length[r]; } Check(next == w.Writer.Indices && next % 3 == 0, what + "runs and indices differ"); for (int i = 0; i < next; i++) if (w.I[i] >= v) Check(false, what + "an index points behind the corners");
        for (int i = 0; i < v; i++) { ref var c = ref w.V[i]; if (!c.At.Finite) Check(false, what + "a corner is NaN"); uint a = c.Colour >> 24; if (a is 0 or > 252 || (c.Colour >> 8 & 7) != 0 || (c.Colour >> 16 & 7) != 0 || (c.Colour & 0xf8ffffu) == 0 && a == 0) Check(false, what + $"colour {c.Colour:X8}"); if (c.Tangent >> 24 is not (127 or 129)) Check(false, what + "w of a tangent"); }
    }

    /// <summary>A full pool over a deck: a third lies, the rest flies.</summary>
    private static World Full(Quality q, Grid g) { var w = new World(q, g); w.Ground.Sea = -8f; for (int k = 0; k < 400 && w.P.Count < w.P.Limits.Pieces - 8; k++) { if (k == 40) w.Blast(new V3(0, 0, 0), 9f); w.Break(new V3(k % 19 - 9, 2 + k % 6, k % 23 - 11), k % 3 == 0 ? Fate.Struck : k % 3 == 1 ? Fate.Blown : Fate.Cut, matters[k % 6]); if (k % 20 == 19) { w.Step(); if (w.Gusts.Count > 0 && w.Gusts.List[0].Age > 0.4f) w.Gusts.Count = 0; } } return w; }

    private static void Time()
    {
        Test("pieces: no memory is made in Break, Step, Write, Blowing and Show", () =>
        {
            var w = Full(Quality.High, new Grid().Box(-20, 20, 0, 0, -20, 20)); var stage = new Stage(Limits.For(Quality.High)); var picture = new Picture(); stage.Step(0f, w.Eye); stage.Begin(Rig.Blast(0, 3, 0, 8f)); int seen = 0;
            void Frame() { stage.Blowing(w.Gusts, 0.5f); w.Break(new V3(3, 4, 1), Fate.Blown, Matter.Stone); w.Break(new V3(-3, 4, 1), Fate.Burned, Matter.Wood); w.P.Step(1f / 60f, w.Eye, w.Wind, w.Gusts, w.Ground); stage.Show(w.P.Events, w.P.EventCount); seen += w.P.EventCount; w.Write(); stage.Step(1f / 60f, w.Eye); stage.Fill(picture); }
            for (int i = 0; i < 60; i++) Frame(); long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 120; i++) Frame(); long made = GC.GetAllocatedBytesForCurrentThread() - before; Check(seen > 50, "no events"); Check(made == 0, $"{made} bytes in 120 frames");
        });
        Test("pieces: the Stage shows them without any blast, and stops when they are gone", () =>
        {
            var stage = new Stage(Limits.For(Quality.High)); var picture = new Picture(); stage.Step(0f, new V3(0, 5, -20)); stage.Fill(picture); Check(!stage.Alive, "alive at the start"); var e = new[] { new PieceEvent { Deed = PieceDeed.Smoke, At = new V3(0, 5, 0), Speed = new V3(0, -2, 0), Size = 1f, Heat = 0.8f, Seconds = 0.1f, OverSea = Blast.Nothing, OverLand = Blast.Nothing }, new PieceEvent { Deed = PieceDeed.Splash, At = new V3(2, 0, 0), Speed = new V3(0, -9, 0), Size = 1f, OverLand = 50f } };
            stage.Show(e, 2); Check(stage.Alive, "not alive with births waiting"); int births = 0; for (int i = 0; i < 1200; i++) { stage.Step(1f / 60f, new V3(0, 5, -20)); stage.Fill(picture); births += picture.EmitterCount; } Check(births is > 1 and < 9, $"{births} emitters"); Check(!stage.Alive, "still alive after 20 s"); var many = new PieceEvent[48]; Array.Fill(many, e[0]); stage.Show(many, 48); stage.Step(1f / 60f, new V3(0, 5, -20)); stage.Fill(picture); Note($"48 events make {picture.EmitterCount} emitters of {Limits.MostEmitters}"); Check(picture.EmitterCount <= Limits.MostEmitters / 4 + 1, "more than a quarter");
        });
        Test("pieces: in high waves their smoke does not take the slots of each other or of blasts", () =>
        {
            foreach (var q in new[] { Quality.Medium, Quality.High, Quality.Ultra })
            {
                var stage = new Stage(Limits.For(q)); var picture = new Picture(); var eye = new V3(0, 8, -30); stage.Step(0f, eye); var born = new List<(float until, uint cloud, uint stamp)>(); int cut = 0, all = 0; var e = new PieceEvent[12]; uint dice = 7; float Roll() { dice = dice * 747796405u + 2891336453u; return (dice >> 8) / 16777216f; }
                for (int f = 0; f < 300; f++)
                {
                    for (int i = 0; i < e.Length; i++) { float x = Roll() * 60f - 30f, z = Roll() * 60f - 30f, sea = 3f * MathF.Sin(x * 0.2f + f * 0.02f) * MathF.Cos(z * 0.15f); var at = new V3(x, sea + Roll() * 12f, z); e[i] = new PieceEvent { Deed = (PieceDeed)(i % 5), At = at, Speed = new V3(3, -4, 0), Size = 0.8f, Heat = 0.6f, Seconds = 0.1f, OverSea = at.Y - sea, OverLand = Blast.Nothing }; if (e[i].Deed == PieceDeed.Splash) { e[i].At.Y = sea; e[i].OverSea = 0f; } }
                    if (f % 30 == 0) stage.Begin(Rig.Blast(Roll() * 40f - 20f, 4f, Roll() * 40f, 1.2f)); stage.Show(e, e.Length); stage.Step(1f / 60f, eye); stage.Fill(picture); float t = f / 60f;
                    foreach (var b in born) if (t < b.until && (uint)picture.Clouds[b.cloud].Look.Y != b.stamp) cut++; born.RemoveAll(b => t >= b.until || (uint)picture.Clouds[b.cloud].Look.Y != b.stamp); for (int i = 0; i < picture.EmitterCount; i++) { ref var m = ref picture.Emitters[i]; born.Add((t + m.Body.Z, m.Cloud, m.Stamp)); all++; }
                }
                Note($"{q}: {cut} of {all} puffs were cut off"); Check(cut == 0, $"{q}: {cut} of {all} puffs died because their slot was taken");
            }
        });
        Test("crew: every part is done once, whoever does it, and a fault in one reaches the caller", () =>
        {
            using var crew = new Crew(3); var done = new int[64]; int now = 0; Action<int> job = i => { Interlocked.Increment(ref done[i]); Thread.SpinWait(i % 5 * 40); if (Volatile.Read(ref now) < 0 && i == 7) throw new ArgumentException("seven"); };
            crew.Run(job, 9); long before = GC.GetAllocatedBytesForCurrentThread(); int rounds = 1; for (int k = 0; k < 20000; k++) { int n = 1 + k % 64; crew.Run(job, n); } long made = GC.GetAllocatedBytesForCurrentThread() - before; Check(made == 0, $"{made} bytes made");
            var want = new int[64]; for (int i = 0; i < 9; i++) want[i] += rounds; for (int k = 0; k < 20000; k++) for (int i = 0; i < 1 + k % 64; i++) want[i]++; Check(want.AsSpan().SequenceEqual(done), "a part was left out or done twice");
            now = -1; bool told = false; try { crew.Run(job, 20); } catch (InvalidOperationException e) { told = e.InnerException is ArgumentException; } Check(told, "the fault was lost"); now = 0; crew.Run(job, 20); crew.Dispose(); crew.Run(job, 20);
        });
        Test("pieces: with helpers they fly and look exactly as without", () =>
        {
            using var crew = new Crew(3); foreach (var q in new[] { Quality.Medium, Quality.Ultra })
            {
                var a = Full(q, new Grid().Box(-20, 20, 0, 0, -20, 20)); var b = Full(q, new Grid().Box(-20, 20, 0, 0, -20, 20)); b.P.Crew = crew; b.Writer.Crew = crew; int most = 0;
                for (int k = 0; k < 240; k++) { a.Step(); b.Step(); a.Write(); b.Write(); most = Math.Max(most, a.Writer.Vertices); Check(a.P.Count == b.P.Count && a.P.EventCount == b.P.EventCount && a.P.Reads == b.P.Reads, $"picture {k}: {a.P.Count} and {b.P.Count} pieces"); Check(a.Writer.Vertices == b.Writer.Vertices && a.Writer.Indices == b.Writer.Indices && a.V.AsSpan(0, a.Writer.Vertices).SequenceEqual(b.V.AsSpan(0, b.Writer.Vertices)) && a.I.AsSpan(0, a.Writer.Indices).SequenceEqual(b.I.AsSpan(0, b.Writer.Indices)), $"picture {k}: the meshes differ"); }
                Check(most > 1000, "too few pieces to tell");
            }
        });
        Test("pieces: time of a full pool", () =>
        {
            using var crew = new Crew(3); foreach (bool help in new[] { false, true }) foreach (var q in new[] { Quality.Low, Quality.High, Quality.Ultra }) { double step = 0, write = 0, worst = 0; int n = 0, pieces = 0, awake = 0, corners = 0; for (int k = 0; k < 12; k++) { var w = Full(q, new Grid().Box(-20, 20, 0, 0, -20, 20)); if (help) { w.P.Crew = crew; w.Writer.Crew = crew; } for (int i = 0; i < 60; i++) { long a = System.Diagnostics.Stopwatch.GetTimestamp(); w.Step(); long b = System.Diagnostics.Stopwatch.GetTimestamp(); w.Write(); long c = System.Diagnostics.Stopwatch.GetTimestamp(); if (k < 2) continue; double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency; step += (b - a) * f; write += (c - b) * f; worst = Math.Max(worst, (c - a) * f); n++; pieces += w.P.Count; awake += w.P.Awake; corners += w.Writer.Vertices; } } Note($"{q}{(help ? ", 3 helpers" : "")}: Step {step / n:0.000} ms, Write {write / n:0.000} ms, worst {worst:0.00} ms with {pieces / n} pieces, {awake / n} awake, {corners / n} corners (.NET 10, not the game's Mono)"); }
        });
    }
}
