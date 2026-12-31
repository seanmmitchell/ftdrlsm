using System;
using System.Collections.Generic;

namespace FtdExplosionRealism.Core
{
    /// <summary>One broken shape inside a box from -1 to 1. Closed, no more than PieceLimits.MostCorners corners with its rim.</summary>
    public sealed class PieceShape
    {
        /// <summary>Corners, a set for each face. Normals belong to the shape before it is stretched.</summary>
        public V3[] Corners = Array.Empty<V3>(), Normals = Array.Empty<V3>();
        public ushort[] Triangles = Array.Empty<ushort>();
        /// <summary>For each corner: it is on a face that was the skin of the block, so it keeps its paint. Broken faces are bare.</summary>
        public bool[] Skin = Array.Empty<bool>();
        /// <summary>For each corner, how its texture lies: seen along x, y or z, or 3 for the walls of a plate, once around it.</summary>
        public byte[] Face = Array.Empty<byte>();
        /// <summary>A thin band along the broken edges, lying just above the faces. Drawn only while hot. Inner: the cool side of the band.</summary>
        public V3[] Rim = Array.Empty<V3>(); public bool[] RimInner = Array.Empty<bool>(); public ushort[] RimTriangles = Array.Empty<ushort>();
        /// <summary>At most eight points that touch things.</summary>
        public V3[] Feet = Array.Empty<V3>();
        /// <summary>Volume against the full box.</summary>
        public float Volume;
        /// <summary>Number of the plain lump that stands in for it when it is only a few pixels large.</summary>
        public ushort Far;
    }

    /// <summary>
    /// One way to break a cube from -1 to 1: shapes, and where in the cube each one goes. The cube lies in the block as Turn says,
    /// and Size is the block's box seen along the axes of the cube.
    /// </summary>
    public struct PieceCut { public ushort[] Shapes; public V3[] At, Half; public Q4 Turn; public V3 Size; }

    /// <summary>
    /// All broken shapes, made once at the start from fixed seeds, so that nothing is cut while the game runs. Per matter there are
    /// several ways to break a cube into few or many parts. A block takes one and stretches it to its box.
    /// </summary>
    public sealed class PieceShapes
    {
        private enum Kind { Plate, Splinter, Rubble, Shard, Lump, Crumb }
        private static readonly int[] Counts = { 2, 3, 4, 6, 8, 12 }; private static readonly float[] Lengths = { 1f, 2f, 4f };
        private const int Kinds = 6, Ways = 3, FarOnes = 6;

        private readonly PieceCut[] cuts = new PieceCut[Kinds * Lengths.Length * Counts.Length * Ways];
        private readonly Q4[] turns = new Q4[24]; private readonly byte[] axes = new byte[72]; // for each turn: which axis of the block lies along x, y, z of the cube
        public PieceShape[] All { get; }

        public PieceShapes()
        {
            var all = new List<PieceShape>(1400); var make = new PieceMaker(all);
            for (int i = 0; i < FarOnes; i++) make.Far(i);
            for (int k = 0; k < Kinds; k++) for (int l = 0; l < Lengths.Length; l++) for (int n = 0; n < Counts.Length; n++) for (int w = 0; w < Ways; w++)
            {
                int parts = Counts[n], had = all.Count; for (uint again = 0; again < 30; again++) // a cut with a badly torn part is thrown again
                {
                    all.RemoveRange(had, all.Count - had); make.Start((uint)(k * 7919 + l * 613 + n * 97 + w * 31 + 5) + again * 104729u, Lengths[l], (Kind)k != Kind.Splinter);
                    switch ((Kind)k) { case Kind.Plate: make.Plates(parts, false); break; case Kind.Splinter: make.Splinters(parts); break; case Kind.Rubble: make.Cells(parts, 0.35f, false, true); break; case Kind.Shard: make.Plates(parts, true); break; case Kind.Lump: make.Cells(parts, 0f, true, false); break; default: make.Cells(parts, 0.6f, false, true); break; }
                    if (!make.Bad) break;
                }
                cuts[((k * Lengths.Length + l) * Counts.Length + n) * Ways + w] = make.Done();
            }
            for (int i = FarOnes; i < all.Count; i++) all[i].Far = (ushort)(i % FarOnes);
            All = all.ToArray(); int t = 0;
            for (int x = 0; x < 6; x++) for (int y = 0; y < 6; y++)
            {
                if (x / 2 == y / 2) continue; V3 r = Axis(x), u = Axis(y); turns[t] = Q4.From(new Pose { Right = r, Up = u, Ahead = V3X.Cross(r, u) });
                axes[t * 3] = (byte)(x / 2); axes[t * 3 + 1] = (byte)(y / 2); axes[t * 3 + 2] = (byte)(3 - x / 2 - y / 2); t++;
            }
        }
        private static V3 Axis(int i) { float s = (i & 1) == 0 ? 1f : -1f; return new V3(i / 2 == 0 ? s : 0f, i / 2 == 1 ? s : 0f, i / 2 == 2 ? s : 0f); }
        private static float Get(V3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

        /// <summary>A way to break a block into about so many parts. Brittle: burnt out, small crumbs whatever the matter.</summary>
        public PieceCut Cut(Matter matter, bool brittle, V3 size, int parts, uint seed)
        {
            var kind = brittle ? Kind.Crumb : matter switch { Matter.Metal => Kind.Plate, Matter.Alloy => Kind.Plate, Matter.Wood => Kind.Splinter, Matter.Glass => Kind.Shard, Matter.Rubber => Kind.Lump, _ => Kind.Rubble };
            float most = MathF.Max(size.X, MathF.Max(size.Y, size.Z)), least = MathF.Min(size.X, MathF.Min(size.Y, size.Z)), mid = size.X + size.Y + size.Z - most - least, longer = most / MathF.Max(mid, 0.01f);
            int l = longer < 1.4f ? 0 : longer < 2.8f ? 1 : 2, n = 0; while (n + 1 < Counts.Length && Counts[n + 1] <= parts) n++;
            seed = (seed ^ seed >> 15) * 0x2C1B3C6Du; seed ^= seed >> 12; int w = (int)(seed % Ways), t = (int)(seed / Ways % 24);
            for (int i = 0; i < 24 && l > 0 && Get(size, axes[t * 3 + 2]) < most * 0.999f; i++) t = (t + 5) % 24; // its long side along the long side of the block
            var cut = cuts[(((int)kind * Lengths.Length + l) * Counts.Length + n) * Ways + w];
            cut.Turn = turns[t]; cut.Size = new V3(Get(size, axes[t * 3]), Get(size, axes[t * 3 + 1]), Get(size, axes[t * 3 + 2])); return cut;
        }
    }

    /// <summary>Breaks a box of 2 x 2 x 2 length into parts. Only used at the start, so it may take memory.</summary>
    internal sealed class PieceMaker
    {
        private readonly List<PieceShape> all; private readonly List<ushort> shapes = new List<ushort>(); private readonly List<V3> ats = new List<V3>(), halves = new List<V3>();
        private readonly List<V3> corners = new List<V3>(), normals = new List<V3>(), rim = new List<V3>(); private readonly List<bool> skin = new List<bool>(), inner = new List<bool>(); private readonly List<byte> face = new List<byte>(); private readonly List<ushort> triangles = new List<ushort>(), rimTriangles = new List<ushort>();
        private uint dice; private float len; private bool stout;
        /// <summary>A part came out with a face turned over, or far longer than wide.</summary>
        public bool Bad { get; private set; }

        public PieceMaker(List<PieceShape> all) { this.all = all; }
        public void Start(uint seed, float length, bool stout) { this.stout = stout; Bad = false; dice = seed * 0x9E3779B1u + 77u; len = length; shapes.Clear(); ats.Clear(); halves.Clear(); for (int i = 0; i < 3; i++) Roll(); }
        public PieceCut Done() => new PieceCut { Shapes = shapes.ToArray(), At = ats.ToArray(), Half = halves.ToArray(), Turn = Q4.None, Size = new V3(1f, 1f, 1f) };

        private float Roll() { dice = dice * 747796405u + 2891336453u; uint w = (dice >> (int)(dice >> 28) + 4 ^ dice) * 277803737u; return ((w >> 22 ^ w) & 0xffffff) / 16777216f; }
        private float Roll(float a, float b) => a + (b - a) * Roll();
        private V3 In(V3 p) => new V3(Math.Clamp(p.X, -1f, 1f), Math.Clamp(p.Y, -1f, 1f), Math.Clamp(p.Z, -len, len));

        // ---- faces ----

        // Corners go round so that cross(b - a, c - a) points outwards, which is how Unity wants them too.

        /// <summary>A face, flat or nearly so. Where it is bent, its corners take the mean direction of what is next to them.</summary>
        private void Face(V3[] p, int[] cut, bool painted)
        {
            int first = corners.Count; var sum = new V3[p.Length]; var whole = default(V3);
            for (int i = 0; i < cut.Length; i += 3) { var n = V3X.Cross(p[cut[i + 1]] - p[cut[i]], p[cut[i + 2]] - p[cut[i]]); whole += n; for (int k = 0; k < 3; k++) { sum[cut[i + k]] += n; triangles.Add((ushort)(first + cut[i + k])); } }
            whole = whole.Unit(V3.Up); byte way = Way(whole); for (int i = 0; i < p.Length; i++) { corners.Add(p[i]); normals.Add((sum[i].Unit(whole) + whole * 0.6f).Unit(whole)); skin.Add(painted); face.Add(way); }
        }
        private static byte Way(V3 n) { float x = MathF.Abs(n.X), y = MathF.Abs(n.Y), z = MathF.Abs(n.Z); return (byte)(x > y && x > z ? 0 : y > z ? 1 : 2); }

        /// <summary>The wall between two rings of corners, b above a. Shares its corners, so it is cheap.</summary>
        private void Wall(V3[] a, V3[] b, bool[] painted)
        {
            int n = a.Length, first = corners.Count; var way = Ways(a, b);
            for (int i = 0; i < n; i++) { corners.Add(a[i]); corners.Add(b[i]); normals.Add(way[i]); normals.Add(way[i]); skin.Add(painted[i]); skin.Add(painted[i]); face.Add(3); face.Add(3); }
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; Quad(triangles, first + i * 2, first + j * 2, first + j * 2 + 1, first + i * 2 + 1); }
        }
        private static void Quad(List<ushort> to, int a, int b, int c, int d) { to.Add((ushort)a); to.Add((ushort)b); to.Add((ushort)c); to.Add((ushort)a); to.Add((ushort)c); to.Add((ushort)d); }
        private static V3[] Ways(V3[] a, V3[] b)
        {
            int n = a.Length; var way = new V3[n]; for (int i = 0; i < n; i++) { int j = (i + 1) % n; var o = V3X.Cross(a[j] - a[i], b[j] - a[i]).Unit(default) + V3X.Cross(b[j] - a[i], b[i] - a[i]).Unit(default); way[i] += o; way[j] += o; }
            for (int i = 0; i < n; i++) way[i] = way[i].Unit(V3.Up); return way;
        }

        /// <summary>Cut a ring that may have dents into triangles, as seen from above.</summary>
        private static int[] Ears(V3[] p, List<int> ring)
        {
            var left = new List<int>(ring); var cut = new List<int>(); float Side(int a, int b, int c) => (p[b].X - p[a].X) * (p[c].Z - p[a].Z) - (p[b].Z - p[a].Z) * (p[c].X - p[a].X);
            while (left.Count > 3)
            {
                int best = -1; float most = 0f;
                for (int i = 0; i < left.Count; i++)
                {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count]; float area = -Side(a, b, c); if (area <= 1e-6f) continue; bool free = true;
                    foreach (int o in left) if (o != a && o != b && o != c && -Side(a, b, o) >= 0f && -Side(b, c, o) >= 0f && -Side(c, a, o) >= 0f) { free = false; break; }
                    float fat = area / ((p[a] - p[c]).Length + 0.1f); if (free && fat > most) { most = fat; best = i; }
                }
                if (best < 0) best = 0; cut.Add(left[(best + left.Count - 1) % left.Count]); cut.Add(left[best]); cut.Add(left[(best + 1) % left.Count]); left.RemoveAt(best);
            }
            cut.AddRange(left); return cut.ToArray();
        }

        /// <summary>A band between two rings, lying a little off the faces.</summary>
        private void Rim(V3[] hot, V3[] cool, bool[] painted)
        {
            int n = hot.Length, first = rim.Count; for (int i = 0; i < n; i++) { rim.Add(hot[i]); rim.Add(cool[i]); inner.Add(false); inner.Add(true); }
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; if (!(painted[i] && painted[j])) Quad(rimTriangles, first + i * 2, first + j * 2, first + j * 2 + 1, first + i * 2 + 1); }
        }

        /// <summary>What was built becomes a shape in its own box.</summary>
        private void Finish()
        {
            float volume = 0f; for (int i = 0; i < triangles.Count; i += 3) volume += V3.Dot(corners[triangles[i]], V3X.Cross(corners[triangles[i + 1]], corners[triangles[i + 2]])) / 6f;
            V3 low = corners[0], high = low; foreach (var c in corners) { low = new V3(MathF.Min(low.X, c.X), MathF.Min(low.Y, c.Y), MathF.Min(low.Z, c.Z)); high = new V3(MathF.Max(high.X, c.X), MathF.Max(high.Y, c.Y), MathF.Max(high.Z, c.Z)); }
            V3 mid = (low + high) * 0.5f, half = (high - low) * 0.5f; half = new V3(MathF.Max(half.X, 0.01f), MathF.Max(half.Y, 0.01f), MathF.Max(half.Z, 0.01f)); float most = MathF.Max(half.X, MathF.Max(half.Y, half.Z)), least = MathF.Min(half.X, MathF.Min(half.Y, half.Z)); if (stout && most > 3.3f * (half.X + half.Y + half.Z - most - least)) Bad = true; V3 Fit(V3 p) => new V3((p.X - mid.X) / half.X, (p.Y - mid.Y) / half.Y, (p.Z - mid.Z) / half.Z);
            if (volume > 1e-4f && corners.Count <= PieceLimits.MostCorners)
            {
                if (corners.Count + rim.Count > PieceLimits.MostCorners) { rim.Clear(); inner.Clear(); rimTriangles.Clear(); }
                var s = new PieceShape { Corners = corners.ConvertAll(Fit).ToArray(), Normals = normals.ConvertAll(n => new V3(n.X * half.X, n.Y * half.Y, n.Z * half.Z).Unit(V3.Up)).ToArray(), Triangles = triangles.ToArray(), Skin = skin.ToArray(), Face = face.ToArray(), Rim = rim.ConvertAll(Fit).ToArray(), RimInner = inner.ToArray(), RimTriangles = rimTriangles.ToArray(), Volume = volume / (8f * half.X * half.Y * half.Z) };
                for (int i = 0; i < s.Triangles.Length && !Bad; i += 3) { int a = s.Triangles[i], b = s.Triangles[i + 1], c = s.Triangles[i + 2]; var o = V3X.Cross(s.Corners[b] - s.Corners[a], s.Corners[c] - s.Corners[a]); if (o.Length > 1e-3f && V3.Dot(o, s.Normals[a] + s.Normals[b] + s.Normals[c]) < -1.4f * o.Length) Bad = true; }
                s.Feet = FeetOf(s.Corners); shapes.Add((ushort)all.Count); all.Add(s); ats.Add(new V3(mid.X, mid.Y, mid.Z / len)); halves.Add(new V3(half.X, half.Y, half.Z / len));
            }
            corners.Clear(); normals.Clear(); skin.Clear(); face.Clear(); triangles.Clear(); rim.Clear(); inner.Clear(); rimTriangles.Clear();
        }

        /// <summary>The corner that is furthest out towards each corner of the box.</summary>
        private static V3[] FeetOf(V3[] corners)
        {
            var feet = new List<V3>(); for (int i = 0; i < 8; i++) { var way = new V3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1); var best = corners[0]; foreach (var c in corners) if (V3.Dot(c, way) > V3.Dot(best, way)) best = c; if (!feet.Exists(f => (f - best).Length < 0.05f)) feet.Add(best); }
            return feet.ToArray();
        }

        // ---- metal and glass: layers of torn plates ----

        /// <summary>
        /// Layers across y, each torn across its length along ragged lines that neighbours share. Then every plate is bent along a line,
        /// towards the middle of the block so that it stays in its box.
        /// Shards of glass are straight and thin, the rest of the glass is dust. Metal loses about half of its volume: filled parts would be bricks.
        /// </summary>
        public void Plates(int parts, bool glass)
        {
            int layers = glass ? Math.Max(1, (int)MathF.Round(MathF.Sqrt(parts * 2.5f / len))) : Math.Max(1, (int)MathF.Round(parts / MathF.Max(len * 0.7f, 1.3f))); if (parts <= 3 && len < 1.5f) layers = parts; layers = Math.Min(layers, parts);
            while (layers > 1 && 2f * len * layers / parts > 5f) layers--; // no plate longer than three times its width
            var high = new float[layers + 1]; float all = 0f; for (int i = 1; i <= layers; i++) high[i] = all += Roll(0.5f, 1.5f); for (int i = 0; i <= layers; i++) high[i] = high[i] / all * 2f - 1f;
            for (int i = 0, left = parts; i < layers; i++) { int tiles = (int)MathF.Ceiling((float)left / (layers - i)); left -= tiles; Layer(high[i], high[i + 1], Math.Max(tiles, (int)MathF.Ceiling(len / 3f)), i == 0, i == layers - 1, glass); }
        }

        private void Layer(float low, float high, int tiles, bool lowest, bool highest, bool glass)
        {
            float tile = 2f * len / tiles, thick = high - low, skew = MathF.Min(thick * 0.38f, 0.26f); var lines = new (V3[] low, V3[] high)[tiles + 1];
            for (int t = 0; t <= tiles; t++)
            {
                bool end = t == 0 || t == tiles; int p = end ? tiles == 1 ? 2 + (t > 0 ? 1 : 0) : 2 : (t & 1) == 1 ? 4 : 3; float z = -len + tile * t, sign = Roll() < 0.5f ? 1f : -1f, slope = end ? 0f : Roll(-0.26f, 0.26f) * MathF.Min(tile, 1.6f); var a = new V3[p]; var b = new V3[p]; if (!end) z += Roll(-0.16f, 0.16f) * tile;
                for (int i = 0; i < p; i++)
                {
                    float x = -1f + 2f * i / (p - 1), jag = end ? 0f : sign * ((i & 1) == 0 ? 1f : -1f) * Roll(0.12f, 0.42f) * MathF.Min(tile, 1.6f) + slope * x; if (i > 0 && i < p - 1) x += Roll(-0.22f, 0.22f); else x *= 1f - Roll(0f, tile > 3.5f ? 0.08f : end ? 0.45f : 0.25f); float y = z + jag; if (end) y *= 1f - Roll(0f, 0.45f) / len;
                    a[i] = new V3(x, low, y); b[i] = new V3(x + Roll(-skew, skew), high, y + Roll(-skew, skew)); a[i] = In(a[i]); b[i] = In(b[i]);
                }
                lines[t] = (a, b);
            }
            for (int t = 0; t < tiles; t++)
            {
                var a = new List<V3>(); var b = new List<V3>(); var painted = new List<bool>(); var (la, lb) = lines[t]; var (ha, hb) = lines[t + 1]; int room = 7 - la.Length - ha.Length; if (glass) room = Math.Min(room, 0);
                void Add(V3 p, V3 q, bool s) { a.Add(p); b.Add(q); painted.Add(s); }
                void Side(float x, V3 from, V3 to) { if (room-- < 1) return; float k = Roll(0.3f, 0.7f), in1 = x * (1f - Roll(0.02f, 0.40f)), z = from.Z + (to.Z - from.Z) * k; Add(In(new V3(in1, low, z)), In(new V3(in1 + Roll(-skew, skew), high, z + Roll(-skew, skew))), true); }
                for (int i = 0; i < la.Length; i++) Add(la[i], lb[i], t == 0); Side(1f, la[^1], ha[^1]); for (int i = ha.Length - 1; i >= 0; i--) Add(ha[i], hb[i], t == tiles - 1); Side(-1f, ha[0], la[0]);
                Plate(a.ToArray(), b.ToArray(), painted.ToArray(), lowest, highest, glass);
            }
        }

        private void Plate(V3[] a, V3[] b, bool[] painted, bool lowest, bool highest, bool glass)
        {
            int n = a.Length; Array.Reverse(a); Array.Reverse(b); Array.Reverse(painted); // now they go round as a face that looks up
            if (glass) { float y = Roll(a[0].Y, b[0].Y), thin = Roll(0.03f, 0.06f); for (int i = 0; i < n; i++) { a[i].Y = MathF.Max(y - thin, -1f); b[i].Y = MathF.Min(y + thin, 1f); } }
            else
            {
                // Filled to the last litre, eight parts of a cubic metre are eight bricks. So most plates are thinner than their layer, and one in four is a thick lump.
                float low = a[0].Y, high = b[0].Y, thick = high - low; if (Roll() > 0.25f) thick = MathF.Min(thick, MathF.Max(thick * 0.35f, Roll(0.12f, 0.30f))); float at = highest ? high : lowest ? low + thick : Roll(low + thick, high); if (lowest && highest) at = Roll(low + thick, high); low = at - thick;
                // Torn metal is drawn thin in some places and folded over in others.
                for (int i = 0; i < n; i++) { float o = Roll(-0.55f, 0.6f) * MathF.Min(thick, 0.5f) * (painted[i] ? 0.5f : 1f); a[i].Y = low; b[i].Y = at; if (highest) a[i].Y = MathF.Max(low - o, -1f); else b[i].Y = MathF.Min(at + o, 1f); }
            }
            int from = -1, to = -1; float best = 0f; // the line it is bent along: through two corners, and well inside
            for (int i = 0; i < n && !glass; i++) for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue; float mean = 0f, back = 0f; for (int k = 0; k < n; k++) { if (k == i || k == j) continue; float o = Off(b, i, j, k); bool ahead = k > i && k < j; if (ahead) mean = MathF.Max(mean, -o); else back = MathF.Max(back, o); if (ahead ? o > -0.05f : o < 0.05f) { mean = -9f; break; } }
                float w = MathF.Min(mean, back) * Roll(0.5f, 1f); if (w > best) { best = w; from = i; to = j; }
            }
            if (from >= 0)
            {
                float mid = (a[0].Y + b[0].Y) * 0.5f, dir = mid > 0.05f ? -1f : mid < -0.05f ? 1f : Roll() < 0.5f ? 1f : -1f, far = 0f, fold = Roll(0.35f, 1.1f); bool both = Roll() < 0.5f; var down = new float[n];
                for (int k = 0; k < n; k++) { float o = Off(b, from, to, k); if (!both && o > 0f) o = 0f; down[k] = MathF.Abs(o) * fold + (Roll() < 0.35f ? Roll(0f, 0.16f) : 0f); far = MathF.Max(far, down[k]); }
                float room = 2f; for (int k = 0; k < n; k++) room = MathF.Min(room, dir < 0f ? a[k].Y + 1f : 1f - b[k].Y); float k1 = far > room ? room / far : 1f; for (int k = 0; k < n; k++) { a[k].Y += dir * down[k] * k1; b[k].Y += dir * down[k] * k1; }
                if (room < 0.05f) for (int k = 0; k < n; k++) b[k].Y -= MathF.Min(down[k], 0.3f) * 0.3f; // as thick as the block: only one side gives way
            }
            var rings = new List<List<int>>(); if (from < 0) { var r = new List<int>(); for (int i = 0; i < n; i++) r.Add(i); rings.Add(r); } else { var r = new List<int>(); for (int i = from; i <= to; i++) r.Add(i); var q = new List<int>(); for (int i = to; i <= from + n; i++) q.Add(i % n); rings.Add(r); rings.Add(q); }
            // The two sides are torn a little differently. Where that would turn a triangle over, they are the same.
            foreach (var r in rings) if (Turned(a, Ears(b, r))) { for (int i = 0; i < n; i++) a[i] = new V3(b[i].X, a[i].Y, b[i].Z); break; }
            foreach (var r in rings)
            {
                var cut = Ears(b, r); var top = new V3[r.Count]; var under = new V3[r.Count]; var ct = new int[cut.Length]; var cu = new int[cut.Length]; for (int i = 0; i < r.Count; i++) { top[i] = b[r[i]]; under[i] = a[r[i]]; }
                for (int i = 0; i < cut.Length; i += 3) { int x = r.IndexOf(cut[i]), y = r.IndexOf(cut[i + 1]), z = r.IndexOf(cut[i + 2]); ct[i] = cu[i] = x; ct[i + 1] = cu[i + 2] = y; ct[i + 2] = cu[i + 1] = z; }
                Face(top, ct, highest || glass); Face(under, cu, lowest || glass);
            }
            Wall(a, b, painted); if (!glass) { var way = Ways(a, b); var hot = new V3[n]; var cool = new V3[n]; bool up = Roll() < 0.5f; for (int i = 0; i < n; i++) { V3 x = up ? b[i] : a[i], y = up ? a[i] : b[i]; hot[i] = x + way[i] * 0.015f; cool[i] = x + (y - x) * MathF.Min(1f, 0.17f / MathF.Max((y - x).Length, 0.01f)) + way[i] * 0.015f; } if (up) Rim(cool, hot, painted, true); else Rim(hot, cool, painted, false); }
            Finish();
        }
        private void Rim(V3[] low, V3[] high, bool[] painted, bool hotAbove) { int first = inner.Count; Rim(low, high, painted); if (hotAbove) for (int i = first; i < inner.Count; i++) inner[i] = !inner[i]; }
        private static bool Turned(V3[] p, int[] cut) { for (int i = 0; i < cut.Length; i += 3) if (V3X.Cross(p[cut[i + 1]] - p[cut[i]], p[cut[i + 2]] - p[cut[i]]).Y < 0f) return true; return false; }
        private static float Off(V3[] p, int i, int j, int k) { float dx = p[j].X - p[i].X, dz = p[j].Z - p[i].Z, l = MathF.Sqrt(dx * dx + dz * dz) + 1e-4f; return (dx * (p[k].Z - p[i].Z) - dz * (p[k].X - p[i].X)) / l; }

        // ---- wood: fibres along z, torn off at different lengths ----

        public void Splinters(int parts)
        {
            int fibres = Math.Max(2, (int)MathF.Round(parts / (len < 1.5f ? 1f : len < 3f ? 1.3f : 2f))); if (parts <= 3) fibres = Math.Min(parts, len > 3f ? 2 : 3); int rows = fibres < 4 ? 1 : fibres < 9 ? 2 : 3, left = parts;
            for (int r = 0, done = 0; r < rows; r++)
            {
                int columns = (fibres - done) / (rows - r); done += columns; var line = new float[columns + 1, 4]; float low = -1f + 2f * r / rows, high = -1f + 2f * (r + 1) / rows, w = 2f / columns; // first and second corner across, at either end
                for (int c = 0; c <= columns; c++) for (int k = 0; k < 4; k++) line[c, k] = -1f + w * c + (c == 0 || c == columns ? 0f : Roll(-0.42f, 0.42f) * w);
                float Wave(float x, float y, int end) => MathF.Abs(y) > 0.99f ? y : y + 0.55f / rows * MathF.Sin(x * 1.9f + y * 5f + end * 2.4f); // rows meet in a wave that turns from one end to the other, so fibres run out to points
                for (int c = 0; c < columns; c++)
                {
                    V3 P(int i, int k, int end) { float x = line[i, k + end * 2]; return new V3(x, Wave(x, k == 0 ? low : high, end), 0f); } V3[] Ring(int end) => new[] { P(c, 0, end), P(c + 1, 0, end), P(c + 1, 1, end), P(c, 1, end) };
                    int more = done - columns + c, breaks = (int)MathF.Ceiling((float)left / (fibres - more)) - 1; left -= breaks + 1; Fibre(Ring(0), Ring(1), breaks, parts < 4);
                }
            }
        }

        private void Fibre(V3[] ring, V3[] other, int breaks, bool few)
        {
            float each = 2f * len / (breaks + 1); var ends = new V3[breaks + 2][]; var tooth = new V3[breaks + 2]; float wide = MathF.Sqrt((ring[1] - ring[0] + other[1] - other[0]).Length * (ring[3] - ring[0] + other[3] - other[0]).Length) * 0.5f;
            for (int b = 0; b <= breaks + 1; b++)
            {
                bool end = b == 0 || b == breaks + 1; float z = -len + each * b + (end ? 0f : Roll(-0.25f, 0.25f) * each), reach = MathF.Min(each * 0.42f, wide * 2.2f), into = b == 0 ? 1f : -1f; var e = ends[b] = new V3[4]; int longest = (int)(Roll() * 4f); var mid = default(V3);
                for (int i = 0; i < 4; i++) { float o = end ? into * (i == longest ? Roll(0.3f, 0.6f) * (few ? 0.7f : 1f) : i == (longest + 1 & 3) ? Roll(0f, few ? 0.06f : 0.15f) : Roll(0f, 0.04f)) * MathF.Min(each, 2f) * 0.5f : i == longest ? reach : i == (longest + 2 & 3) ? -reach * Roll(0.5f, 1f) : Roll(-0.35f, 0.35f) * reach; var at = ring[i] + (other[i] - ring[i]) * Math.Clamp((z + o) / len * 0.5f + 0.5f, 0f, 1f); e[i] = In(new V3(at.X, at.Y, z + o)); mid += e[i] * 0.25f; }
                tooth[b] = In(mid + new V3(Roll(-0.2f, 0.2f) * wide, Roll(-0.2f, 0.2f) * wide, end ? into * Roll(-0.02f, 0.10f) : Roll(-0.8f, 0.8f) * reach));
            }
            int[] quad = { 0, 1, 2, 0, 2, 3 };
            for (int b = 0; b <= breaks; b++)
            {
                var p = ends[b]; var q = ends[b + 1];
                for (int i = 0; i < 4; i++) { int j = (i + 1) & 3; bool painted = MathF.Abs(ring[i].X + ring[j].X) > 1.99f || MathF.Abs(ring[i].Y + ring[j].Y) > 1.99f; Face(new[] { p[i], p[j], q[j], q[i] }, Flat(p[i], p[j], q[j], q[i]) ? quad : new[] { 0, 1, 3, 1, 2, 3 }, painted); }
                Fan(new[] { q[0], q[1], q[2], q[3] }, tooth[b + 1]); Fan(new[] { p[3], p[2], p[1], p[0] }, tooth[b]);
                var from = b < breaks ? q : p; float away = b < breaks ? -1f : 1f; var hot = new V3[4]; var cool = new V3[4]; var mid = (from[0] + from[1] + from[2] + from[3]) * 0.25f;
                for (int i = 0; i < 4; i++) { var o = from[i] - mid; o.Z = 0f; o = o.Unit(V3.Up) * 0.02f; hot[i] = from[i] + o; cool[i] = from[i] + o + new V3(0f, 0f, away * MathF.Min(0.16f, each * 0.2f)); }
                var bare = new bool[4]; if (away < 0f) Rim(cool, hot, bare, true); else Rim(hot, cool, bare, false); Finish();
            }
        }
        private static bool Flat(V3 a, V3 b, V3 c, V3 d) => (a - c).Length <= (b - d).Length;
        private void Fan(V3[] p, V3 tip) { for (int i = 0; i < p.Length; i++) Face(new[] { p[i], p[(i + 1) % p.Length], tip }, new[] { 0, 1, 2 }, false); }

        // ---- stone, crumbs, rubber: cells around points ----

        private struct Side { public List<V3> Ring; public int Other; }

        /// <summary>Each part is what lies nearest to its point. small: how much smaller every third one is. Broken faces are raised or hollow, one side fitting the other.</summary>
        public void Cells(int parts, float small, bool round, bool rough)
        {
            var at = new V3[parts]; var pull = new float[parts]; float each = MathF.Pow(8f * len / parts, 1f / 3f);
            var cells = new List<Side>[parts]; bool fits = false;
            for (int again = 0; again < 12 && !fits; again++) // a part with very many sides would cost too much
            {
                fits = true;
                for (int i = 0; i < parts; i++)
                {
                    float best = -1f; for (int k = 0; k < 12; k++) { var p = new V3(Roll(-0.92f, 0.92f), Roll(-0.92f, 0.92f), Roll(-0.95f, 0.95f) * len); float d = 9f; for (int j = 0; j < i; j++) d = MathF.Min(d, (at[j] - p).Length); if (i == 0) d = -p.Length + 9f; if (d > best) { best = d; at[i] = p; } }
                    pull[i] = parts > 2 && i % 3 == 2 ? -small * each * each * 0.45f : 0f; if (small > 0.5f) pull[i] -= at[i].Y * 0.10f * each * each; // what is on top of a burnt block is burnt most
                }
                for (int i = 0; i < parts; i++)
                {
                    var sides = cells[i] = new List<Side>(); for (int k = 0; k < 6; k++) sides.Add(new Side { Ring = Box(k), Other = -1 });
                    for (int j = 0; j < parts && sides.Count > 0; j++) if (j != i) Clip(sides, (at[j] - at[i]) * 2f, V3.Dot(at[j], at[j]) - V3.Dot(at[i], at[i]) - pull[j] + pull[i], j);
                    if (!round && Count(sides) > PieceLimits.MostCorners) fits = false;
                }
            }
            for (int i = 0; i < parts; i++) { var sides = cells[i]; if (sides.Count < 4) continue; if (round || Count(sides) > PieceLimits.MostCorners) Smooth(sides, round); else Rough(sides, i, rough); Finish(); }
        }
        private static int Count(List<Side> sides) { int n = 0; foreach (var s in sides) n += s.Ring.Count; return n; }

        private List<V3> Box(int k)
        {
            float s = (k & 1) == 0 ? 1f : -1f; var r = new List<V3>(); for (int i = 0; i < 4; i++) { float u = i == 1 || i == 2 ? 1f : -1f, v = i >= 2 ? 1f : -1f; if (s < 0f) u = -u; r.Add(k / 2 == 0 ? new V3(s, u, v * len) : k / 2 == 1 ? new V3(v, s, u * len) : new V3(u, v, s * len)); }
            return r;
        }

        /// <summary>Keep what is on the near side of a plane: dot(p, n) less than d.</summary>
        private static void Clip(List<Side> sides, V3 n, float d, int other)
        {
            float l = n.Length; n = n * (1f / l); d /= l; var edge = new List<V3>();
            for (int s = sides.Count - 1; s >= 0; s--)
            {
                var ring = sides[s].Ring; var keep = new List<V3>();
                for (int i = 0; i < ring.Count; i++)
                {
                    V3 a = ring[i], b = ring[(i + 1) % ring.Count]; float x = V3.Dot(a, n) - d, y = V3.Dot(b, n) - d; if (x <= 0f) keep.Add(a);
                    if (x <= 0f != y <= 0f) { bool swap = V3.Dot(a, new V3(1f, 1.7f, 2.3f)) > V3.Dot(b, new V3(1f, 1.7f, 2.3f)); var p = swap ? b + (a - b) * (y / (y - x)) : a + (b - a) * (x / (x - y)); keep.Add(p); edge.Add(p); } // both faces of an edge must get the very same point
                }
                if (keep.Count < 3) sides.RemoveAt(s); else sides[s] = new Side { Ring = keep, Other = sides[s].Other };
            }
            var cap = new List<V3>(); foreach (var p in edge) if (!cap.Exists(q => (q - p).Length < 1e-5f)) cap.Add(p); if (cap.Count < 3) return;
            var mid = default(V3); foreach (var p in cap) mid += p * (1f / cap.Count); V3 u = V3X.Cross(n, MathF.Abs(n.Y) < 0.9f ? V3.Up : new V3(1f, 0f, 0f)).Unit(V3.Up), v = V3X.Cross(n, u);
            cap.Sort((p, q) => MathF.Atan2(V3.Dot(p - mid, v), V3.Dot(p - mid, u)).CompareTo(MathF.Atan2(V3.Dot(q - mid, v), V3.Dot(q - mid, u)))); sides.Add(new Side { Ring = cap, Other = other });
        }

        private void Rough(List<Side> sides, int me, bool rough)
        {
            int spare = PieceLimits.MostCorners - Count(sides); Side widest = default; float most = 0f;
            sides.Sort((a, b) => Area(b.Ring).CompareTo(Area(a.Ring))); foreach (var s in sides) if (s.Other >= 0 && Area(s.Ring) > most) { most = Area(s.Ring); widest = s; }
            int band = widest.Ring == null ? 0 : widest.Ring.Count * 2; if (spare >= band) spare -= band;
            foreach (var s in sides)
            {
                var ring = s.Ring; int n = ring.Count; bool bare = s.Other >= 0; var mid = default(V3); foreach (var p in ring) mid += p * (1f / n); var out1 = Newell(ring); float wide = MathF.Sqrt(Area(ring));
                if (!rough || spare < 1) { var flat = new int[(n - 2) * 3]; for (int i = 0; i < n - 2; i++) { flat[i * 3] = 0; flat[i * 3 + 1] = i + 1; flat[i * 3 + 2] = i + 2; } Face(ring.ToArray(), flat, !bare); continue; }
                spare--; uint pair = (uint)(Math.Min(me, s.Other) * 31 + Math.Max(me, s.Other) * 57 + 3) * 0x9E3779B1u; float raise = bare ? ((pair >> 20 & 255) / 255f - 0.5f) * 0.5f * wide * (me < s.Other ? 1f : -1f) : -Roll(0.01f, 0.09f) * wide;
                var p1 = new V3[n + 1]; ring.CopyTo(p1); p1[n] = In(mid + out1 * raise); var fan = new int[n * 3]; for (int i = 0; i < n; i++) { fan[i * 3] = i; fan[i * 3 + 1] = (i + 1) % n; fan[i * 3 + 2] = n; } Face(p1, fan, !bare);
                if (ReferenceEquals(ring, widest.Ring)) { var hot = new V3[n]; var cool = new V3[n]; for (int i = 0; i < n; i++) { hot[i] = ring[i] + out1 * 0.012f; cool[i] = ring[i] + (p1[n] - ring[i]) * 0.2f + out1 * 0.012f; } Rim(hot, cool, new bool[n], false); }
            }
        }

        /// <summary>One set of corners for all faces, so that light runs round it. Also for a part with too many sides. Worn: its corners are rounded off.</summary>
        private void Smooth(List<Side> sides, bool worn)
        {
            var sum = new List<V3>();
            foreach (var s in sides)
            {
                var n = Newell(s.Ring); int[] at = new int[s.Ring.Count]; for (int i = 0; i < at.Length; i++) { var p = s.Ring[i]; int k = corners.FindIndex(q => (q - p).Length < 1e-4f); if (k < 0) { k = corners.Count; corners.Add(p); sum.Add(default); skin.Add(false); face.Add(Way(n)); } sum[k] += n; at[i] = k; if (s.Other < 0) skin[k] = true; }
                for (int i = 1; i < at.Length - 1; i++) { if (at[0] == at[i] || at[i] == at[i + 1] || at[0] == at[i + 1]) continue; triangles.Add((ushort)at[0]); triangles.Add((ushort)at[i]); triangles.Add((ushort)at[i + 1]); }
            }
            foreach (var n in sum) normals.Add(n.Unit(V3.Up));
            if (!worn) return; var mid = default(V3); foreach (var c in corners) mid += c * (1f / corners.Count); float mean = 0f; foreach (var c in corners) mean += (c - mid).Length / corners.Count;
            for (int i = 0; i < corners.Count; i++) { var o = corners[i] - mid; float r = o.Length; if (r > mean) corners[i] = mid + o * ((mean + (r - mean) * 0.55f) / r); } 
        }

        private static V3 Newell(List<V3> r) { var n = default(V3); for (int i = 0; i < r.Count; i++) n += V3X.Cross(r[i], r[(i + 1) % r.Count]); return n.Unit(V3.Up); }
        private static float Area(List<V3> r) { var n = default(V3); for (int i = 0; i < r.Count; i++) n += V3X.Cross(r[i], r[(i + 1) % r.Count]); return n.Length * 0.5f; }

        /// <summary>A plain crooked lump of eight corners for what is only a few pixels large.</summary>
        public void Far(int number)
        {
            Start((uint)number * 131u + 9u, 1f, false); for (int i = 0; i < 8; i++) corners.Add(new V3(((i & 1) * 2 - 1) * Roll(0.45f, 1f), ((i >> 1 & 1) * 2 - 1) * Roll(0.7f, 1f), ((i >> 2) * 2 - 1) * Roll(0.45f, 1f)));
            foreach (var c in corners) { normals.Add(c.Unit(V3.Up)); skin.Add((normals.Count & 1) == 0); face.Add(1); }
            foreach (int i in new[] { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 }) quad4.Add(i); for (int q = 0; q < 24; q += 4) { foreach (int k in new[] { 0, 1, 2, 0, 2, 3 }) triangles.Add((ushort)quad4[q + k]); } quad4.Clear(); Finish(); shapes.Clear(); ats.Clear(); halves.Clear();
        }
        private readonly List<int> quad4 = new List<int>();
    }
}
