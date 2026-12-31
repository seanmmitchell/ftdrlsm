using System;
using System.Diagnostics;

namespace FtdExplosionRealism.Core
{
    /// <summary>
    /// Finds where a blast inside a hull gets out. It copies a cube of cells around the blast once, floods outwards through
    /// cells without a whole block, and joins the places where the flood reaches open air into vents.
    /// Works in slices, allocates nothing after its constructor, main thread only. Uses the hull's own axes, 1 m cells.
    /// </summary>
    public sealed class VentFinder : IHull
    {
        private enum Phase { Idle, Read, Start, Flood, Join }

        private const int MostSide = 25, MostCells = MostSide * MostSide * MostSide, MostFlood = 800, MostHoles = 3000, MostFaces = 4096, MostFresh = 2048;
        /// <summary>A cell is outside when this many of its six axes are clear, see Open. With two, a cell between two holes would count.</summary>
        private const int Outside = 3;
        /// <summary>Cells a ray looks beyond the cube. Far: for the cell where the blast is, for lost rays that would decide a cell (see Open), and for Seams. Longer ones do not count as clear, or a long hold would look like open air.</summary>
        private const int Beyond = 16, Far = 200;
        private static readonly int[] DX = { 1, -1, 0, 0, 0, 0 }, DY = { 0, 0, 1, -1, 0, 0 }, DZ = { 0, 0, 0, 0, 1, -1 };

        private readonly byte[] cell = new byte[MostCells], matter = new byte[MostCells], fresh = new byte[MostCells];
        private readonly byte[] axes = new byte[MostCells];               // 0 not known yet, 1 enclosed, 2 outside
        private readonly byte[] edge = new byte[6 * MostSide * MostSide]; // rays beyond the cube: 0 not known yet, or Free, Shut, Lost, Endless
        private readonly short[] distance = new short[MostCells];         // metres from the blast + 1, 0 not reached
        private readonly byte[] used = new byte[MostCells * 6];           // faces where the flood gets out: 1 found, 2 joined to a vent
        private readonly int[] queue = new int[MostCells], face = new int[MostFaces], stack = new int[MostFaces], freshAt = new int[MostFresh], step = new int[6], kinds = new int[8];
        private IHull? hull; private Phase phase; private V3 at; private int stacked, near;
        private int half, side, cx, cy, cz, column, head, tail, faces, joined, freshCount, x0, y0, z0, x1, y1, z1;

        /// <summary>A vent while its faces are being joined: sums over those that look the same way. Places are doubled, so they stay whole numbers.</summary>
        private struct Faces { public int Area, Fresh, X, Y, Z; public V3 Middle => new V3(X * 0.5f / Area, Y * 0.5f / Area, Z * 0.5f / Area); }
        private readonly Faces[] ways = new Faces[6];

        /// <summary>Best first. Valid when Work returned true.</summary>
        public readonly Vent[] Vents = new Vent[Limits.MostVents];
        public int Count { get; private set; }
        /// <summary>Free: outside with nothing near. Skin: outside against a hull. Inside with Count 0: sealed. A blast on the skin that breaks through stays Skin and has vents.</summary>
        public Contact Contact { get; private set; }
        /// <summary>Unit vector away from the blocks that are near, or zero.</summary>
        public V3 Normal { get; private set; }
        /// <summary>Cells of enclosed air the fire reached. About 0 for a crater that does not go through.</summary>
        public int Room { get; private set; }
        public bool Busy => phase != Phase.Idle;
        /// <summary>Still copying cells. What is reported with Broke now is part of the first answer.</summary>
        public bool Reading => phase == Phase.Read;

        /// <summary>A quick answer for the frame in which the blast happens, before any block has died. A few hundred cell reads.</summary>
        public static Contact Peek(IHull hull, int x, int y, int z, out V3 normal)
        {
            normal = default; return Nearest(hull, new V3(x, y, z), out x, out y, out z) ? Classify(hull, x, y, z, 2, out normal) : Contact.Inside;
        }

        /// <summary>
        /// The cell a blast fills first: its own, or the nearest one within 2 m without a whole block, because a shell that hits
        /// a plate goes off inside the plate's cell. False if it is walled in.
        /// </summary>
        public static bool Nearest(IHull hull, V3 at, out int x, out int y, out int z)
        {
            int mx = x = Round(at.X), my = y = Round(at.Y), mz = z = Round(at.Z); if (hull.Cell(x, y, z) != Cells.Whole) return true;
            float best = float.MaxValue; int open = -1;
            for (int a = -2; a <= 2; a++) for (int b = -2; b <= 2; b++) for (int c = -2; c <= 2; c++)
            {
                var way = new V3(mx + a, my + b, mz + c) - at; float d = V3.Dot(way, way); if (d > best + 0.2f || hull.Cell(mx + a, my + b, mz + c) == Cells.Whole) continue;
                int n = -1; // the same distance on both sides of a plate: the hit came from the open side
                if (d > best - 0.2f) { if (open < 0) open = Axes(hull, x, y, z); n = Axes(hull, mx + a, my + b, mz + c); if (n <= open) continue; }
                best = d; open = n; x = mx + a; y = my + b; z = mz + c;
            }
            return best < float.MaxValue;
        }

        // Straight up, to four sides, and halfway between: a magazine below the waterline finds the side of the ship above the water.
        private static readonly int[] SX = { 0, 1, -1, 0, 0, 1, -1, 0, 0 }, SY = { 1, 0, 0, 0, 0, 1, 1, 1, 1 }, SZ = { 0, 0, 0, 1, -1, 0, 0, 1, -1 };
        /// <summary>The most that Seams can find.</summary>
        public const int MostSeams = 9;

        /// <summary>
        /// Where a blast that nothing let out presses gas through the joints of the plating: where the skin is near and thin, never through
        /// the keel. Best first, in the hull's axes, small and with nothing torn. 0 when the skin is too far away for that.
        /// </summary>
        public static int Seams(IHull hull, V3 at, float size, Vent[] into)
        {
            hull.Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1); int count = 0; float reach = MathF.Min(size, 16f); Span<float> cost = stackalloc float[MostSeams]; var cell = new V3(Round(at.X), Round(at.Y), Round(at.Z));
            for (int d = 0; d < MostSeams && count < into.Length; d++)
            {
                int x = Round(at.X), y = Round(at.Y), z = Round(at.Z), skin = -1, plates = 0; var way = new V3(SX[d], SY[d], SZ[d]); float pace = way.Length;
                for (int k = 0; k < Far && x >= x0 && x <= x1 && y >= y0 && y <= y1 && z >= z0 && z <= z1; k++, x += SX[d], y += SY[d], z += SZ[d]) if (hull.Cell(x, y, z) == Cells.Whole) { skin = k; plates++; if (k * pace > reach) break; }
                if (skin < 0 || skin * pace > reach) continue;
                float worth = skin * pace + 1.5f * plates - (d == 0 ? 2f : 0f); int p = count++; for (; p > 0 && cost[p - 1] > worth; p--) { cost[p] = cost[p - 1]; into[p] = into[p - 1]; }
                cost[p] = worth; into[p] = new Vent { At = cell + way * (skin + 0.6f), Normal = way.Unit(V3.Up), Area = 1.2f, Distance = skin * pace + 2f * plates };
            }
            return count;
        }

        /// <summary>Start on a blast. at: in the hull's axes. size: the blast's, which decides how far to look.</summary>
        public void Begin(IHull hull, V3 at, float size)
        {
            this.hull = hull; this.at = at; half = size > 8f ? 12 : 8; side = 2 * half + 1; cx = Round(at.X); cy = Round(at.Y); cz = Round(at.Z);
            step[0] = side * side; step[1] = -step[0]; step[2] = side; step[3] = -side; step[4] = 1; step[5] = -1;
            hull.Bounds(out x0, out y0, out z0, out x1, out y1, out z1);
            int all = side * side * side; Array.Clear(cell, 0, all); Array.Clear(fresh, 0, all); freshCount = column = 0; Forget(); phase = Phase.Read;
        }

        /// <summary>Drop the work, for example because the craft is gone.</summary>
        public void Cancel() { hull = null; phase = Phase.Idle; Count = 0; }

        /// <summary>Go on until Stopwatch.GetTimestamp() passes this. True when the answer is complete.</summary>
        public bool Work(long until)
        {
            int unit = 0;
            while (phase != Phase.Idle)
            {
                switch (phase)
                {
                    case Phase.Read: Read(); if (++column == side * side) phase = Phase.Start; break;
                    case Phase.Start: Start(); break;
                    case Phase.Flood: if (head < tail && head < MostHoles) Spread(queue[head++]); else { joined = 0; phase = Phase.Join; } break;
                    case Phase.Join: if (!Join()) { Sort(); phase = Phase.Idle; } break;
                }
                if ((++unit & 3) == 0 && Stopwatch.GetTimestamp() > until) break;
            }
            return phase == Phase.Idle;
        }

        /// <summary>A block in this cell died after Begin, or shortly before because of this blast. Follow with Again once all are reported.</summary>
        public void Broke(int x, int y, int z, byte matter)
        {
            x += half - cx; y += half - cy; z += half - cz; if (hull == null || (uint)x >= side || (uint)y >= side || (uint)z >= side) return;
            int i = Index(x, y, z); cell[i] = Cells.Broken; this.matter[i] = matter; if (fresh[i] != 0 || freshCount == MostFresh) return;
            fresh[i] = 1; freshAt[freshCount++] = i;
        }

        /// <summary>Solve once more with the cells already read. Then call Work as before.</summary>
        public void Again() { if (hull == null || phase == Phase.Read) return; Forget(); phase = Phase.Start; }

        // ---- cells ----

        private static int Round(float v) => (int)MathF.Round(v);
        private int Index(int x, int y, int z) => (x * side + y) * side + z;

        // What the static helpers see: the cube with what was reported to it, and the real hull around it.
        void IHull.Bounds(out int a, out int b, out int c, out int d, out int e, out int f) { a = x0; b = y0; c = z0; d = x1; e = y1; f = z1; }
        void IHull.Column(int x, int y, int from, int to, byte[] cell, byte[] matter, int at) => throw new NotSupportedException();
        byte IHull.Cell(int x, int y, int z)
        {
            int a = x - cx + half, b = y - cy + half, c = z - cz + half; return (uint)a < side && (uint)b < side && (uint)c < side ? cell[Index(a, b, c)] : hull!.Cell(x, y, z);
        }

        private void Forget()
        {
            int all = side * side * side; Array.Clear(axes, 0, all); Array.Clear(distance, 0, all); Array.Clear(edge, 0, 6 * side * side);
            for (int i = 0; i < faces; i++) used[face[i]] = 0;
            head = tail = faces = Count = Room = stacked = 0; Contact = Contact.Free; Normal = default;
        }

        private void Read()
        {
            int x = column / side, y = column % side, wx = cx + x - half, wy = cy + y - half; if (wx < x0 || wx > x1 || wy < y0 || wy > y1) return;
            int from = Math.Max(z0, cz - half), to = Math.Min(z1, cz + half); if (from <= to) hull!.Column(wx, wy, from, to, cell, matter, Index(x, y, from - cz + half));
        }

        /// <summary>Clear axes of any cell, by looking all the way.</summary>
        private static int Axes(IHull hull, int x, int y, int z)
        {
            hull.Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1); int clear = 0;
            for (int d = 0; d < 6; d++)
            {
                int a = x, b = y, c = z;
                for (int k = 0; k < Far; k++)
                {
                    a += DX[d]; b += DY[d]; c += DZ[d]; if (a < x0 || a > x1 || b < y0 || b > y1 || c < z0 || c > z1) { clear++; break; }
                    if (hull.Cell(a, b, c) == Cells.Whole) break;
                }
            }
            return clear;
        }

        private static Contact Classify(IHull hull, int x, int y, int z, int reach, out V3 normal)
        {
            var sum = default(V3); float all = 0f;
            for (int a = -reach; a <= reach; a++) for (int b = -reach; b <= reach; b++) for (int c = -reach; c <= reach; c++)
            {
                int d = a * a + b * b + c * c; if (d == 0 || hull.Cell(x + a, y + b, z + c) != Cells.Whole) continue;
                float w = 1f / d; all += w; sum -= new V3(a, b, c) * (w / MathF.Sqrt(d));
            }
            normal = sum.Length > all * 0.1f ? sum.Unit(default) : default; // two walls facing each other have no direction
            return Axes(hull, x, y, z) < Outside ? Contact.Inside : all > 0f ? Contact.Skin : Contact.Free;
        }

        private const byte Free = 1, Shut = 2, Lost = 3, Endless = 4;
        /// <summary>
        /// Whether the ray from this cell of the cube is free of blocks, ends at one, or goes further than we look. What this blast broke
        /// still counts as whole: a room stays a room when half its walls are gone, so the way out is where the walls were.
        /// </summary>
        private byte Ray(int d, int x, int y, int z, int beyond = Beyond)
        {
            int i = Index(x, y, z), n = d < 2 ? y * side + z : d < 4 ? x * side + z : x * side + y; n += d * side * side; if (edge[n] == Shut) return Shut;
            while (true) { x += DX[d]; y += DY[d]; z += DZ[d]; if ((uint)x >= side || (uint)y >= side || (uint)z >= side) break; i += step[d]; if (cell[i] == Cells.Whole || fresh[i] != 0) return Shut; }
            if (edge[n] != 0 && (edge[n] != Lost || beyond == Beyond)) return edge[n];
            x += cx - half; y += cy - half; z += cz - half; byte end = beyond == Beyond ? Lost : Endless;
            for (int k = 0; k < beyond; k++, x += DX[d], y += DY[d], z += DZ[d])
            {
                if (x < x0 || x > x1 || y < y0 || y > y1 || z < z0 || z > z1) { end = Free; break; }
                if (hull!.Cell(x, y, z) == Cells.Whole) { end = Shut; break; }
            }
            return edge[n] = end;
        }

        /// <summary>
        /// Outside: three clear axes. On the deck of a long ship, beside a tower, only up and one side are clear and the rays along the deck
        /// get lost, so that counts too. In a long hold rays get lost as well, but there is a deck above. In the middle of a very large ship all
        /// rays but one may get lost: when they would decide it, they are followed to the end. Each only once, and in a hold there are too few.
        /// </summary>
        private bool Open(int i)
        {
            if (axes[i] != 0) return axes[i] == 2;
            int x = i / (side * side), y = i / side % side, z = i % side, n = 0, lost = 0; bool up = false, beside = false;
            for (int d = 0; d < 6; d++) { byte r = Ray(d, x, y, z); if (r >= Lost) lost++; else if (r == Free) { n++; if (d == 2) up = true; else if (d != 3) beside = true; } }
            bool open = n >= Outside || up && beside && lost > 0;
            if (!open && n + lost >= Outside) { n = 0; for (int d = 0; d < 6; d++) if (Ray(d, x, y, z, Far) == Free) n++; open = n >= Outside; }
            axes[i] = open ? (byte)2 : (byte)1; return open;
        }

        // ---- the search ----

        private void Start()
        {
            phase = Phase.Flood; int start = -1;
            if (Nearest(this, at, out int x, out int y, out int z))
            {
                Contact = Classify(this, x, y, z, 3, out var normal); Normal = normal; int i = Index(x - cx + half, y - cy + half, z - cz + half);
                if (Contact == Contact.Inside) { start = i; distance[i] = 1; queue[tail++] = i; }
            }
            else Contact = Contact.Inside;
            // Where the blast itself broke a block it went through, so the search starts there too. That finds the breach of a hit
            // from outside, and one at the far end of a large hall.
            for (int k = 0; k < freshCount; k++)
            {
                int i = freshAt[k]; if (i == start || Open(i)) continue;
                distance[i] = (short)(1f + (new V3(i / (side * side) - half + cx, i / side % side - half + cy, i % side - half + cz) - at).Length); queue[tail++] = i;
            }
        }

        /// <summary>After MostFlood cells the search only finishes what it has reached and follows holes, so that a vent is not cut short.</summary>
        private void Spread(int i)
        {
            bool full = head > MostFlood; int x = i / (side * side), y = i / side % side, z = i % side; if (cell[i] == Cells.Air) Room++;
            for (int d = 0; d < 6; d++)
            {
                if ((uint)(x + DX[d]) >= side || (uint)(y + DY[d]) >= side || (uint)(z + DZ[d]) >= side) continue;
                int j = i + step[d]; if (cell[j] == Cells.Whole || distance[j] != 0) continue;
                if (!Open(j)) { if (full && cell[j] != Cells.Broken) continue; distance[j] = (short)(distance[i] + 1); queue[tail++] = j; }
                else if (faces < MostFaces) { used[i * 6 + d] = 1; face[faces++] = i * 6 + d; }
            }
        }

        /// <summary>One face of a vent, with the faces that touch it put on the stack. False when all are done.</summary>
        private bool Join()
        {
            if (stacked == 0)
            {
                while (joined < faces && used[face[joined]] != 1) joined++; if (joined == faces) return false;
                near = int.MaxValue; Array.Clear(ways, 0, 6); Array.Clear(kinds, 0, kinds.Length); used[face[joined]] = 2; stack[stacked++] = face[joined];
            }
            int k = stack[--stacked], i = k / 6, d = k % 6, x = i / (side * side), y = i / side % side, z = i % side;
            ref var w = ref ways[d]; w.Area++; w.X += 2 * x + DX[d]; w.Y += 2 * y + DY[d]; w.Z += 2 * z + DZ[d];
            if ((fresh[i] | fresh[i + step[d]]) != 0) w.Fresh++; near = Math.Min(near, distance[i] - 1); if (cell[i] == Cells.Broken) kinds[matter[i] & 7] += 4;
            for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
            {
                if ((uint)(x + a) >= side || (uint)(y + b) >= side || (uint)(z + c) >= side) continue; int j = Index(x + a, y + b, z + c); if (cell[j] == Cells.Whole) { kinds[matter[j] & 7]++; continue; }
                for (int e = 0; e < 6; e++) if (used[j * 6 + e] == 1 && (e ^ 1) != d) { used[j * 6 + e] = 2; stack[stacked++] = j * 6 + e; }
            }
            if (stacked == 0) Close(); return true;
        }

        /// <summary>
        /// Usually one vent. But a blast near the edge of the deck tears open the side and the deck above, and these holes touch at the
        /// corner: they are two ways out, not one that points in between. On a slope of steps the two kinds of faces lie among each other.
        /// </summary>
        private void Close()
        {
            int a = 0; for (int d = 1; d < 6; d++) if (ways[d].Area > ways[a].Area) a = d;
            for (int d = 0; d < 6; d++) if (d != a && (d ^ 1) != a && ways[d].Area >= 3 && ways[d].Area * 4 > ways[a].Area && (ways[d].Middle - ways[a].Middle).Length > 2.2f) { Add(1 << d); ways[d] = default; }
            Add(63);
        }

        /// <summary>One vent of the faces that look in these directions.</summary>
        private void Add(int which)
        {
            var g = default(Faces); var way = default(V3);
            for (int d = 0; d < 6; d++) { if ((which >> d & 1) == 0) continue; ref var f = ref ways[d]; g.Area += f.Area; g.Fresh += f.Fresh; g.X += f.X; g.Y += f.Y; g.Z += f.Z; way += new V3(DX[d], DY[d], DZ[d]) * f.Area; }
            if (way.Length < 0.5f) return; // opposite sides of the same cells: no way out
            int kind = 0; for (int i = 1; i < kinds.Length; i++) if (kinds[i] > kinds[kind]) kind = i;
            var v = new Vent { At = g.Middle + new V3(cx - half, cy - half, cz - half), Normal = way.Unit(V3.Up), Area = g.Area, Fresh = g.Fresh, Distance = near, Matter = (Matter)kind };
            int p = Count; if (p < Vents.Length) Count++; else { p = 0; for (int i = 1; i < Vents.Length; i++) if (Worth(Vents[i]) < Worth(Vents[p])) p = i; if (Worth(Vents[p]) >= Worth(v)) return; }
            Vents[p] = v;
        }

        private static float Worth(in Vent v) => v.Area / (1f + 0.25f * v.Distance);

        private void Sort() { for (int i = 1; i < Count; i++) for (int k = i; k > 0 && Worth(Vents[k]) > Worth(Vents[k - 1]); k--) (Vents[k], Vents[k - 1]) = (Vents[k - 1], Vents[k]); }
    }
}
