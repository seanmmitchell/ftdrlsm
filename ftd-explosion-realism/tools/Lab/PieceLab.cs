using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;

/// <summary>
/// The scene 'pieces': a hull side that is blown out, a structure that burns off, and single blocks of each matter, as strips over time.
/// The real Pieces, PieceWriter, Stage and BlastGpu, on the processor. Called by Program.cs with its own arguments.
/// Options: only=blown|burned|close|deck   times=0.1,0.5   size=640x400   quality=High   seed=1   eye=x,y,z   look=x,y,z   fov=50   sail=m/s   sun=noon|low|night   name=file name   fps=60   clouds=0   inside=1 (both sides of every face are drawn)
/// </summary>
static class PieceLab
{
    private sealed class Flat : IPieceGround { public float OverSea(V3 at) => at.Y; public float OverLand(V3 at) => Blast.Nothing; }

    public static int Run(string[] args)
    {
        var me = Process.GetCurrentProcess(); me.PriorityClass = ProcessPriorityClass.BelowNormal; int cores = Math.Max(1, Environment.ProcessorCount / 2); me.ProcessorAffinity = (nint)(((1L << cores) - 1) << (Environment.ProcessorCount - cores)); // leaves the card and the lower half to whoever plays
        string only = Opt(args, "only", "blown,burned,close"); using var g = GpuDevice.Create(false, true); foreach (string name in only.Split(',')) new Show(g, args, name).Run(); return 0;
    }
    internal static string Opt(string[] args, string k, string d) => args.Skip(3).Select(a => a.Split('=', 2)).LastOrDefault(a => a.Length == 2 && a[0] == k)?[1] ?? d;

    private sealed unsafe class Show
    {
        private readonly GpuDevice g; private readonly string[] args; private readonly string name; private readonly int W, H; private readonly float[] times; private readonly float fps, fov; private readonly uint seed; private float time;
        private readonly Vector3 eye, look; private readonly Stage stage; private readonly BlastGpu blasts; private readonly Picture picture = new(); private readonly Pieces pieces; private readonly PieceWriter writer = new(); private readonly Gusts gusts = new(); private readonly Flat ground = new();
        private readonly Ship? ship; private readonly F4[] blocks; private readonly Dictionary<(int, int, int), float> char1 = []; private readonly PieceVertex[] corners; private readonly ushort[] indices; private readonly uint[] wide;
        private readonly List<(float time, Blast blast, float hit)> plan = []; private readonly List<(float time, int x, int y, int z)> burning = []; private readonly List<Wreck> dead = []; private readonly PieceEvent[] fire = new PieceEvent[PieceLimits.MostEvents];
        private readonly Resource frameCb, lampCb, runCb, list, cornerList, order; private readonly ComObject skyVs, skyPs, blockVs, blockPs, pieceVs, piecePs, solid, write, both, back;
        private string O(string k, string d) => Opt(args, k, d); private static float F(string s) => float.Parse(s);

        public Show(GpuDevice g, string[] args, string name)
        {
            this.g = g; this.args = args; this.name = name; var wh = O("size", name == "close" ? "960x600" : "640x400").Split('x'); W = int.Parse(wh[0]); H = int.Parse(wh[1]); fps = F(O("fps", "60")); seed = uint.Parse(O("seed", "1")); fov = F(O("fov", name == "close" ? "30" : "50"));
            times = O("times", name switch { "burned" => "0.6,1.5,2.5,4,5.5,8", "close" => "0.1,0.4", _ => "0.15,0.35,0.6,1,1.8,3.5" }).Split(',').Select(F).ToArray(); var q = Enum.Parse<Quality>(O("quality", "High"), true);
            (eye, look) = name switch { "burned" => (new(13, 12, 7), new(0.5f, 9.5f, -3.5f)), "close" => (new(1, 6, -21), new(0, 0.3f, 0)), "deck" => (new(20, 13, 26), new(2, 8, 8)), _ => (new Vector3(27, 8, 19), new Vector3(10, 4.5f, 0)) }; if (O("eye", "") is { Length: > 0 } e) eye = P(e); if (O("look", "") is { Length: > 0 } l) look = P(l);
            Vector3 P(string s) { var n = s.Split(',').Select(F).ToArray(); return new(n[0], n[1], n[2]); }
            byte[] Code(string n) => File.ReadAllBytes(Path.Combine(File.Exists(Path.Combine(args[0], n + ".cso")) ? args[0] : args[1], n + ".cso")); var limits = Limits.For(q); stage = new Stage(limits); blasts = new BlastGpu(g, limits, Code); var pl = PieceLimits.For(q); pieces = new Pieces(pl, new PieceShapes()); corners = new PieceVertex[pl.Vertices]; indices = new ushort[pl.Indices]; wide = new uint[pl.Indices];
            frameCb = g.Constants(sizeof(FrameData)); lampCb = g.Constants(sizeof(Lamp) * Limits.MostLamps); runCb = g.Constants(32); skyVs = g.VertexShader(Code("SkyVertex")); skyPs = g.PixelShader(Code("SkyPixel")); blockVs = g.VertexShader(Code("BlockVertex")); blockPs = g.PixelShader(Code("BlockPixel")); pieceVs = g.VertexShader(Code("PieceVertexLab")); piecePs = g.PixelShader(Code("PiecePixelLab"));
            solid = g.Blend(0, 0); write = g.DepthState(true, true, 7); both = g.Raster(1); back = g.Raster(O("inside", "0") == "1" ? 1u : 3u); cornerList = g.Structured(corners.Length, sizeof(PieceVertex)); order = g.Structured(wide.Length, 4); if (name != "close") ship = new Ship { Speed = new V3(0, 0, F(O("sail", "0"))) }; blocks = new F4[ship?.Count ?? 1]; list = g.Structured(blocks.Length, 16); Plan();
        }

        private void Plan()
        {
            Blast At(V3 at, float size, Contact c, V3 n = default) => new() { At = at, Size = size, Seed = seed, OverSea = at.Y, OverLand = Blast.Nothing, Contact = c, Normal = n, Medium = Medium.Air, Matter = Matter.Metal };
            if (name == "blown") plan.Add((0f, At(new(3.5f, 3.5f, 0), 8f, Contact.Inside), 3.2f)); if (name == "deck") plan.Add((0f, At(new(1, Ship.Deck + 1.2f, 9), 7f, Contact.Skin, V3.Up), 2.6f));
            if (name == "burned") // the fire eats its way back and up through the bridge
                for (int x = -3; x <= 3; x++) for (int y = Ship.Deck + 1; y <= Ship.Deck + 5; y++) for (int z = -6; z <= -2; z++) if (ship!.Cell(x, y, z) == Cells.Whole) { uint h = (uint)((x * 73856093) ^ (y * 19349663) ^ (z * 83492791) ^ (int)seed * 7919) % 1000u; float t = 0.25f + (3 - x) * 0.35f + (y - Ship.Deck - 1) * 0.55f + (-2 - z) * 0.7f + h * 0.0016f; if (t < 7.5f) burning.Add((t, x, y, z)); }
        }

        private Wreck Of(Pose box, V3 size, V3 inCraft, Matter m, Fate f, uint n) => new() { Box = box, Size = size, InCraft = inCraft, Speed = ship?.Speed ?? default, Fill = 1f, Fate = f, Matter = m, Look = (byte)(m switch { Matter.Wood => 3, Matter.Stone => 4, Matter.Rubber => 5, Matter.Glass => 6, _ => 0 }), Paint = m == Matter.Wood ? 0xe0495f73u : m == Matter.Stone ? 0x80a0a0a0u : m == Matter.Glass ? 0x10c0c0b0u : m == Matter.Rubber ? 0xc0303030u : 0xf0807c79u, Carrier = 0, Seed = seed * 7919u + n * 104729u };

        public void Run()
        {
            var clock = Stopwatch.StartNew(); int columns = name == "close" ? 1 : Math.Min(3, times.Length), rows = (times.Length + columns - 1) / columns, shot = 0, most = 0; var strip = new byte[W * columns * H * rows * 4]; var colour = g.Texture(W, H, Format.Rgba8, target: true); var depth = g.Texture(W, H, Format.R32F, depth: true); var smallC = g.Texture(W / 4, H / 4, Format.Rgba8, target: true); var smallD = g.Texture(W / 4, H / 4, Format.R32F, depth: true);
            var at = new V3(eye.X, eye.Y, eye.Z); stage.Step(0f, at); var ids = new int[plan.Count]; var hit = new bool[plan.Count]; var finder = new VentFinder[plan.Count]; var said = new List<string>(); if (name == "close") Row();
            while (shot < times.Length)
            {
                float dt = MathF.Max(MathF.Min(1f / fps, times[shot] - time), 0.001f);
                for (int i = 0; i < plan.Count; i++)
                {
                    var p = plan[i]; if (time < p.time) continue; if (ids[i] == 0) { ids[i] = stage.Begin(p.blast with { Carry = ship!.Speed }); if (p.blast.Contact == Contact.Inside) { finder[i] = new VentFinder(); finder[i].Begin(ship, p.blast.At - ship.Pose.At, p.blast.Size); finder[i].Work(long.MaxValue); if (finder[i].Count > 0) stage.Open(ids[i], finder[i].Vents, finder[i].Count, ship.Pose); } continue; }
                    if (!hit[i] && time >= p.time + 0.05f) { hit[i] = true; var hull = p.blast.At; ship!.Hit(hull, p.hit, seed, (x, y, z, m) => { finder[i]?.Broke(x, y, z, m); dead.Add(Of(ship.Pose with { At = ship.Pose.Point(new V3(x, y, z)) }, new V3(1, 1, 1), new V3(x, y, z), (Matter)m, Fate.Blown, (uint)(x * 31 + y * 977 + z * 7919))); }); if (finder[i] != null) { finder[i].Again(); finder[i].Work(long.MaxValue); stage.Open(ids[i], finder[i].Vents, finder[i].Count, ship.Pose); said.Add("vents " + string.Join(", ", finder[i].Vents.Take(finder[i].Count).Select(v => $"{v.Area:0} m2 at {v.At.X:0.0} {v.At.Y:0.0} {v.At.Z:0.0}"))); } }
                }
                if (ship != null) { ship.Pose.At += ship.Speed * dt; foreach (int id in ids) if (id != 0) stage.Follow(id, ship.Pose, ship.Speed); pieces.Carriers[0] = new Carrier { Here = true, Pose = ship.Pose, Speed = ship.Speed, Centre = ship.Pose.At, Grid = ship }; } else pieces.Carriers[0] = new Carrier { Here = true, Pose = Pose.Level(default) };
                Burn(dt); stage.Blowing(gusts, 0.6f);
                dead.Sort((a, b) => (a.Box.At - at).Length.CompareTo((b.Box.At - at).Length)); int done = 0; while (done < dead.Count && done < pieces.Limits.BlocksPerFrame) { pieces.Break(dead[done], gusts, at); done++; } dead.RemoveRange(0, done);
                pieces.Step(name == "close" && time > 0.3f ? 0f : dt, at, new V3(3, 0, 1), gusts, ground); stage.Show(pieces.Events, pieces.EventCount); stage.Step(dt, at); time += dt; most = Math.Max(most, pieces.Count);
                bool take = time >= times[shot] - 1e-4f, sharp = time >= times[shot] - 3.5f * dt; stage.Fill(picture); Frame(sharp ? colour : smallC, sharp ? depth : smallD); if (!take) { g.Flush(); continue; }
                var px = g.ReadBack(colour, 4); int cx = shot % columns * W, cy = shot / columns * H; for (int y = 0; y < H; y++) Buffer.BlockCopy(px, y * W * 4, strip, ((cy + y) * W * columns + cx) * 4, W * 4);
                said.Add($"{time:0.00} s: {pieces.Count} pieces, {pieces.Awake} awake, {pieces.Refused} blocks refused, {pieces.Reads} reads, {pieces.EventCount} events, {writer.Vertices} corners, {writer.Indices / 3} triangles, {writer.Length[PieceWriter.Glow] / 3} glowing"); shot++;
            }
            string file = Path.GetFullPath(Path.Combine(args[2], O("name", "pieces") + "-" + name + ".png")); Directory.CreateDirectory(args[2]); Png(file, strip, W * columns, H * rows); Console.WriteLine($"{file}  took {clock.Elapsed.TotalSeconds:F1} s, at most {most} pieces\n  {string.Join("\n  ", said)}");
        }

        /// <summary>Top: a block of each matter, struck. Middle: beams of metal, wood and stone, blown. Bottom: metal, alloy and wood burnt, stone, glass and rubber blown.</summary>
        private void Row()
        {
            Matter[] m = [Matter.Metal, Matter.Alloy, Matter.Wood, Matter.Stone, Matter.Glass, Matter.Rubber]; pieces.Carriers[0] = new Carrier { Here = true, Pose = Pose.Level(default) };
            for (int i = 0; i < m.Length; i++) { var w = Of(Pose.Level(new V3(-6.2f + i * 2.5f, 2.2f, 0)), new V3(1, 1, 1), new V3(i, 0, 0), m[i], Fate.Struck, (uint)i + 3u); pieces.Break(w, gusts, new V3(0, 0, -20)); }
            for (int i = 0; i < 3; i++) pieces.Break(Of(Pose.Level(new V3(-5.5f + i * 5.2f, 0.1f, 0)), new V3(4, 1, 1), new V3(i, 0, 0), i == 0 ? Matter.Metal : i == 1 ? Matter.Wood : Matter.Stone, Fate.Blown, (uint)i + 9u), gusts, new V3(0, 0, -20));
            for (int i = 0; i < m.Length; i++) pieces.Break(Of(Pose.Level(new V3(-6.2f + i * 2.5f, -2.2f, 0)), new V3(1, 1, 1), new V3(i, 0, 0), m[i], i < 3 ? Fate.Burned : Fate.Blown, (uint)i + 21u), gusts, new V3(0, 0, -20));
        }

        /// <summary>Blocks burn for a second or two, blacken, and die. The game's own flames are not here, so the Stage smokes for them.</summary>
        private void Burn(float dt)
        {
            int n = 0; for (int i = burning.Count - 1; i >= 0; i--)
            {
                var (t, x, y, z) = burning[i]; float left = t - time; if (left > 2f) continue; char1[(x, y, z)] = Math.Clamp(1f - left / 2f, 0f, 1f); var at = ship!.Pose.Point(new V3(x, y, z)); if (left > 0f) { if (n < 12 && ((int)(time * 60f) + i * 7) % 9 == 0) fire[n++] = new PieceEvent { Deed = i % 3 == 0 ? PieceDeed.Embers : PieceDeed.Smoke, At = at + new V3(0.5f, 0.3f, 0.5f), Speed = new V3(0, 2.5f, 0), Size = 1.1f, Heat = 1f, Seconds = 0.05f, OverSea = at.Y, OverLand = Blast.Nothing }; continue; }
                byte m = (byte)Matter.Metal; ship.Hit(new V3(x, y, z), 0.5f, seed, (_, _, _, w) => m = w); dead.Add(Of(ship.Pose with { At = at }, new V3(1, 1, 1), new V3(x, y, z), (Matter)m, Fate.Burned, (uint)(x * 31 + y * 977 + z * 7919))); burning.RemoveAt(i);
            }
            stage.Show(fire, n);
        }

        private void Frame(Resource colour, Resource depth)
        {
            int w = colour.Width, h = colour.Height; Vector3 f = Vector3.Normalize(look - eye), r = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, f)), u = Vector3.Cross(f, r); float n = 0.2f, far = 15000f, k = n / (far - n), sy = 1 / MathF.Tan(fov * MathF.PI / 360), sx = sy * h / w;
            var m = new Matrix4x4(r.X * sx, u.X * sy, -f.X * k, f.X, r.Y * sx, u.Y * sy, -f.Y * k, f.Y, r.Z * sx, u.Z * sy, -f.Z * k, f.Z, -Vector3.Dot(r, eye) * sx, -Vector3.Dot(u, eye) * sy, Vector3.Dot(f, eye) * k + n * far / (far - n), -Vector3.Dot(f, eye)); Matrix4x4.Invert(m, out var inverse);
            ref var d = ref picture.Frame; d.ViewProj = *(F44*)&m; d.InvViewProj = *(F44*)&inverse; d.Eye = new(eye.X, eye.Y, eye.Z, time); string light = O("sun", "noon"); float up = light == "low" ? 0.16f : 0.58f, round = light == "low" ? 1.05f : 2.1f; d.Sun = new(MathF.Cos(up) * MathF.Sin(round), MathF.Sin(up), MathF.Cos(up) * MathF.Cos(round), 1);
            if (light == "night") { d.Light(new(0.012f, 0.014f, 0.022f, 0), new(0.022f, 0.026f, 0.036f, 0)); d.Fog = new(0.012f, 0.015f, 0.022f, -0.00037f); } else if (light == "low") { d.Light(new(0.42f, 0.25f, 0.12f, 0), new(0.40f, 0.40f, 0.46f, 0)); d.Fog = new(0.62f, 0.45f, 0.36f, -0.00037f); } else { d.Light(new(0.302f, 0.283f, 0.248f, 0), new(0.725f, 0.725f, 0.725f, 0)); d.Fog = new(0.736f, 0.669f, 0.672f, -0.00037f); }
            d.Wind = new(3, 0, 1, 0.7f); d.Sea = new(name == "close" ? -30f : 0f, 0, 1, 0); d.Screen = new(w, h, 1f / w, 1f / h);
            g.Default(); g.Targets(colour, depth); g.ClearDepth(depth, 0); g.Upload(frameCb, d); g.Constant(0, frameCb); g.Upload(lampCb, picture.Lamps, picture.LampCount); g.Constant(2, lampCb); g.Pipeline(skyVs, skyPs, solid, write, both); g.Draw(3);
            if (ship != null)
            {
                int count = ship.Blocks(blocks); if (char1.Count > 0) for (int i = 0; i < count; i++) { var p = blocks[i].Xyz - ship.Pose.At; if (char1.TryGetValue(((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z)), out float c)) blocks[i].W = MathF.Floor(blocks[i].W) + MathF.Min(c, 0.97f); }
                fixed (F4* p = blocks) g.Update(list, p, blocks.Length * 16); g.VsRead(0, list); g.Pipeline(blockVs, blockPs, solid, write, both); g.Draw(36, count);
            }
            var anchor = new V3(MathF.Round(eye.X), MathF.Round(eye.Y), MathF.Round(eye.Z)); writer.Write(pieces, anchor, new V3(eye.X, eye.Y, eye.Z), corners, indices); if (writer.Vertices > 0)
            {
                for (int i = 0; i < writer.Indices; i++) wide[i] = indices[i]; fixed (PieceVertex* p = corners) g.Update(cornerList, p, corners.Length * sizeof(PieceVertex)); fixed (uint* p = wide) g.Update(order, p, wide.Length * 4); g.VsRead(1, cornerList); g.VsRead(2, order); g.Pipeline(pieceVs, piecePs, solid, write, back);
                for (int i = 0; i <= PieceWriter.Glow; i++) if (writer.Length[i] > 0) { g.Upload(runCb, new Part { Anchor = anchor, Look = i, First = writer.First[i] }); g.Constant(6, runCb); g.Draw(writer.Length[i]); }
                g.VsRead(1, null); g.VsRead(2, null);
            }
            g.VsRead(0, null); if (O("clouds", "1") == "1") blasts.Render(picture, GpuDevice.TargetOf(colour, depth)); g.Unbind();
        }
        private struct Part { public V3 Anchor; public float Look, First, A, B, C; }
    }

    private static void Png(string path, byte[] rgba, int w, int h)
    {
        using var raw = new MemoryStream(); using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true)) for (int y = 0; y < h; y++) { z.WriteByte(0); for (int x = 0; x < w; x++) z.Write(rgba, (y * w + x) * 4, 3); }
        using var f = File.Create(path); f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data) { byte[] all = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data]; uint c = ~0u; foreach (var b in all) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1; } var n = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); f.Write(n); f.Write(all); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~c); f.Write(n); }
        var head = new byte[13]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h); head[8] = 8; head[9] = 2; Chunk("IHDR", head); Chunk("IDAT", raw.ToArray()); Chunk("IEND", []);
    }
}
