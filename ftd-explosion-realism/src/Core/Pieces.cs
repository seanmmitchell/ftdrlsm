using System;

namespace FtdExplosionRealism.Core
{
    /// <summary>
    /// The pieces of killed blocks: rigid bodies with their own small physics. They feel gravity, air, wind, sea, blasts, craft and land,
    /// and nothing feels them. Called from one thread, which shares the moving with Crew if there is one. No memory made after the constructor, and no work while Count is 0. See PIECES.md.
    ///
    /// Time. They move in fixed steps, so at any frame they are behind by up to one step. Pose gives the place to draw: what still flies is
    /// shown one step late against the craft it came from, so it never shows inside the thing it is about to hit, and never jitters.
    /// </summary>
    public sealed class Pieces
    {
        /// <summary>One step, and the most of them in a call.</summary>
        private const float Dt = 1f / 60f; private const int MostSteps = 6;
        private const float G = 9.81f, Fastest = 90f, Fades = 0.6f, Asleep = 1e3f;

        public Pieces(PieceLimits limits, PieceShapes shapes, float amount = 1f)
        {
            Limits = limits; Shapes = shapes; Amount = amount; int n = limits.Pieces; List = new Chunk[n]; more = new More[n]; free = new int[n]; Skin = new Corner[n * PieceLimits.MostCorners]; order = new int[MostParts]; busy = new int[n]; share = Share; for (int i = 0; i < Hands; i++) hands[i] = new Hand(n / Hands + 1); Clear();
        }

        public PieceLimits Limits { get; } public PieceShapes Shapes { get; }
        /// <summary>The player's setting: multiplies the number of parts per block.</summary>
        public float Amount { get; }

        /// <summary>Set by the owner before each Step. A slot must keep its craft for as long as Uses says so.</summary>
        public readonly Carrier[] Carriers = new Carrier[PieceLimits.MostCarriers];
        /// <summary>Look at Used. Only for the writer, PieceDirector and tests.</summary>
        public Chunk[] List { get; }
        public int Count { get; private set; }
        /// <summary>Awake: that still move by themselves. Reads: cells of craft read in the last step. Refused: blocks turned away since the start.</summary>
        public int Awake { get; private set; } public int Reads { get; private set; } public int Refused { get; private set; }
        /// <summary>Questions about sea and land asked in the last step.</summary>
        public int Asks { get; private set; }

        /// <summary>What happened in the last Step.</summary>
        public readonly PieceEvent[] Events = new PieceEvent[PieceLimits.MostEvents]; public int EventCount { get; private set; }

        /// <summary>What does not change while a piece lives, worked out once for the writer: direction of each corner after stretching, and texture.</summary>
        internal struct Corner { public V3 Normal; public uint Uv; }
        internal readonly Corner[] Skin;

        /// <summary>Only for the physics. Drift: speed of the craft it came from. Air: how much air holds it back, per metre. Turns: one over its inertia along its own axes. Cool: seconds. Under: metres from its middle to what it lies on. Deep: height against the sea at which it is given up.</summary>
        private struct More { public V3 Drift, Turns; public float Air, Cool, Under, Since, Look, Deep; public uint Near; public int Block; public bool Free, Asked, Splashed; public byte Splits; }
        /// <summary>
        /// What one thread needs while it moves its share of the pieces. The shares are always the same, however many threads there are, so the
        /// result is too. What would touch other pieces, dropping and splitting, is written down and done afterwards.
        /// </summary>
        private sealed class Hand
        {
            public int First, Count, Reads, Most, Awake, Drops, Splits, Events; public readonly int[] Drop, Split; public readonly V3[] Way, There; public V3 Out, OutThere;
            // Cells just read, because the feet of one piece are often in the same ones.
            public readonly Known[] Known = new Known[4]; public int KnownAt; public readonly V3[] Foot = new V3[5]; public readonly float[] Lead = new float[5];
            public readonly PieceEvent[] Notes = new PieceEvent[PieceLimits.MostEvents]; public readonly float[] Worth = new float[PieceLimits.MostEvents];
            public Hand(int pieces) { Drop = new int[pieces]; Split = new int[pieces]; Way = new V3[pieces]; There = new V3[pieces]; }
            public bool Spare(int cells) => Reads + cells <= Most;
            public void Note(in PieceEvent e, float worth) { Events = Keep(Notes, Worth, Events, e, worth); }
        }
        private struct Known { public int X, Y, Z, Of; public byte Cell; }
        private const int Hands = 8; private readonly Hand[] hands = new Hand[Hands]; private readonly int[] busy; private readonly Action<int> share; private float seconds, before; private int steps; private Gusts? blowing;
        /// <summary>Threads that help in Step, or null. The owner ends them.</summary>
        public Crew? Crew;

        private readonly More[] more; private readonly int[] free; private int freeCount, broken, turn, block; private float owed;
        private const int MostParts = 16; private readonly int[] order;

        private struct Way { public float Bounce, Rub; }
        private static float DensityOf(Matter m) => m switch { Matter.Metal => 7.8f, Matter.Alloy => 2.7f, Matter.Wood => 0.55f, Matter.Rubber => 0.85f, _ => 2.4f };
        private static Way WayOf(in Chunk c) => c.Fate == Fate.Burned ? new Way { Bounce = 0.05f, Rub = 0.35f } : c.Matter switch { Matter.Metal => new Way { Bounce = 0.25f, Rub = 0.35f }, Matter.Alloy => new Way { Bounce = 0.3f, Rub = 0.35f }, Matter.Wood => new Way { Bounce = 0.3f, Rub = 0.5f }, Matter.Glass => new Way { Bounce = 0.1f, Rub = 0.3f }, Matter.Rubber => new Way { Bounce = 0.6f, Rub = 0.8f }, _ => new Way { Bounce = 0.2f, Rub = 0.6f } };

        private static float Roll(ref uint dice) { dice = dice * 747796405u + 2891336453u; uint w = (dice >> (int)(dice >> 28) + 4 ^ dice) * 277803737u; return ((w >> 22 ^ w) & 0xffffff) / 16777216f; }
        private static V3 Ball(ref uint dice) { float y = Roll(ref dice) * 2f - 1f, a = Roll(ref dice) * 6.2832f, r = MathF.Sqrt(1f - y * y); return new V3(MathF.Cos(a) * r, y, MathF.Sin(a) * r); }
        private static V3 Times(V3 a, V3 b) => new V3(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
        private static bool Sound(in Pose p) => p.At.Finite && p.Right.Finite && p.Up.Finite && p.Ahead.Finite;
        private static bool Sound(in Q4 q) { float s = q.X + q.Y + q.Z + q.W; return !float.IsNaN(s) && !float.IsInfinity(s); }

        // ---- a block goes to pieces ----

        /// <summary>
        /// Break a block. Returns the number of pieces. 0: no room or too small to see, and the caller leaves the game's own piece alone.
        /// </summary>
        public int Break(in Wreck wreck, Gusts gusts, V3 eye) { int n = Shatter(wreck, gusts, eye); if (n == 0) Refused++; return n; }

        private int Shatter(in Wreck w, Gusts gusts, V3 eye)
        {
            float big = w.Size.Length, wide = MathF.Max(w.Size.X, MathF.Max(w.Size.Y, w.Size.Z)), narrow = MathF.Min(w.Size.X, MathF.Min(w.Size.Y, w.Size.Z)), far = MathF.Max((w.Box.At - eye).Length, 1f);
            if (!Sound(w.Box) || !w.Speed.Finite || !w.Spin.Finite || !w.InCraft.Finite || !eye.Finite || !(narrow > 0.01f) || !(big < 100f) || (uint)w.Carrier >= Carriers.Length) return 0;
            if (far > Limits.Range || wide / far < 0.003f || broken >= Limits.BlocksPerFrame) return 0;

            // The blast that does most to it.
            float push = 0f, close = 0f; int by = -1; var from = w.Box.At;
            if (w.Fate == Fate.Blown) for (int i = 0; i < gusts.Count; i++) { ref var g = ref gusts.List[i]; if (!g.At.Finite || !(g.Size > 0f)) continue; float p = Push(g, w.Box.At, out float c); if (p > push) { push = p; close = c; by = i; } }
            if (by >= 0) from = gusts.List[by].At; else if (w.Fate == Fate.Blown) { push = 14f; close = 0.6f; } // it went up by itself

            // How many: what the matter allows, more when close and large, fewer when the pool fills.
            float few, many; bool burnt = w.Fate == Fate.Burned, blown = w.Fate == Fate.Blown;
            switch (w.Matter) { case Matter.Metal: case Matter.Alloy: few = 3.5f; many = 9f; break; case Matter.Wood: few = 6f; many = 12f; break; case Matter.Glass: few = 4f; many = 8f; break; case Matter.Rubber: few = 2f; many = 4f; break; default: few = 5f; many = 12f; break; }
            float volume = w.Size.X * w.Size.Y * w.Size.Z, k = MathF.Min(MathF.Pow(volume, 0.3f), 2f), room = 1f - (float)Count / List.Length, want = blown ? few + (many - few) * close : burnt ? 7f : w.Fate == Fate.Cut ? 3f : MathF.Min(few, 5f);
            int parts = (int)(want * k * Amount * MathF.Min(1f, 0.35f + room * 1.3f) + 0.5f); parts = Math.Min(Math.Max(parts, 2), Math.Min(Limits.PerBlock, MostParts));
            if (freeCount < parts) Yield(wide * 0.3f / far * 0.5f, parts - freeCount, eye);
            parts = Math.Min(parts, freeCount); if (parts < 1) return 0;

            var cut = Shapes.Cut(w.Matter, burnt, w.Size, parts, w.Seed); int all = Math.Min(cut.Shapes.Length, MostParts), n = 0; uint dice = w.Seed * 0x9E3779B1u + 11u; var whole = Q4.From(w.Box) * cut.Turn; var half = cut.Size * 0.5f; block++;
            // A slope: what sticks up is left out until the volume fits. Few places: the smallest are left out.
            float full = 0f; for (int i = 0; i < all; i++) { order[i] = i; full += Weight(cut, i); } float keep = Math.Clamp(w.Fill, 0.1f, 1f) * full;
            for (int i = 1; i < all; i++) for (int j = i; j > 0 && Rank(cut, order[j], w.Fill) > Rank(cut, order[j - 1], w.Fill); j--) (order[j], order[j - 1]) = (order[j - 1], order[j]);
            for (int o = 0; o < all && n < parts && freeCount > 0; o++)
            {
                int i = order[o]; if (n > 0 && keep < Weight(cut, i) * 0.4f) continue; keep -= Weight(cut, i);
                int slot = free[--freeCount]; Count++; n++; ref var c = ref List[slot]; ref var m = ref more[slot]; var shape = Shapes.All[cut.Shapes[i]]; var off = cut.Turn.Turn(Times(cut.At[i], half));
                c = new Chunk { Used = true, Shape = cut.Shapes[i], Turn = whole, Half = Times(cut.Half[i], half), Scale = 1f, At = w.Box.Point(off), Grain = w.InCraft + off, Paint = w.Paint, Seed = w.Seed + (uint)i * 7919u, Carrier = (sbyte)w.Carrier, Look = w.Look, Matter = w.Matter, Fate = w.Fate, OverSea = Blast.Nothing, OverLand = Blast.Nothing };
                m = new More { Drift = w.Speed, Block = block, Look = Roll(ref dice) * 0.5f, Since = Roll(ref dice) * 0.1f }; c.Density = DensityOf(w.Matter) * (burnt ? 0.35f : 1f); Weigh(ref c, ref m); Dress(slot, shape);
                Launch(ref c, ref m, w, gusts, by, from, push, close, off, ref dice);
            }
            if (n > 0) { broken++; if (!burnt && (w.Matter == Matter.Stone || w.Matter == Matter.Glass)) Note(new PieceEvent { Deed = PieceDeed.Dust, At = w.Box.At, Speed = w.Speed + (w.Box.At - from).Unit(V3.Up) * (push * 0.2f), Size = wide, Matter = w.Matter, OverSea = Blast.Nothing, OverLand = Blast.Nothing }, wide / far * 2f); }
            return n;
        }

        private float Weight(in PieceCut cut, int i) { var h = cut.Half[i]; return h.X * h.Y * h.Z * Shapes.All[cut.Shapes[i]].Volume; }
        private float Rank(in PieceCut cut, int i, float fill) => fill > 0.9f ? Weight(cut, i) : -V3.Dot(cut.Turn.Turn(cut.At[i]), new V3(0f, 1f, 1f));

        /// <summary>Speed a blast gives to a plate of steel about 2 cm thick here, and how close it is, 1 to 0.</summary>
        private static float Push(in Gust g, V3 at, out float close)
        {
            float d = (at - g.At).Length; close = Math.Clamp(1f - d / g.Size, 0f, 1f); if (d > g.Size + 2f) return 0f;
            return 72f * MathF.Sqrt(MathF.Min(g.Size, 40f) / 10f) * MathF.Pow(MathF.Max(close, 0.12f), 1.2f) * (g.Medium == Medium.Deep ? 0.35f : 1f);
        }

        /// <summary>Weight, inertia and air resistance. A body burnt small weighs less, but these are kept from its birth.</summary>
        private void Weigh(ref Chunk c, ref More m)
        {
            var h = c.Half; float x = MathF.Max(h.X, 0.01f), y = MathF.Max(h.Y, 0.01f), z = MathF.Max(h.Z, 0.01f), mass = MathF.Max(8f * x * y * z * Shapes.All[c.Shape].Volume * c.Density, 1e-4f);
            c.Light = 1f / mass; c.Radius = h.Length; m.Turns = new V3(3f / (mass * (y * y + z * z + 0.01f)), 3f / (mass * (x * x + z * z + 0.01f)), 3f / (mass * (x * x + y * y + 0.01f)));
            float area = 2f * (x * y + y * z + z * x); m.Air = 0.00066f * area * c.Light; m.Cool = (0.35f + 5f * MathF.Min(x, MathF.Min(y, z))) * (c.Fate == Fate.Burned ? 1.2f : 1f);
            m.Under = MathF.Min(x, MathF.Min(y, z));
        }

        /// <summary>Direction and texture of every corner. The pattern starts where the hull's ends, less whole tiles, so that small numbers stay fine.</summary>
        private void Dress(int slot, PieceShape s)
        {
            ref var c = ref List[slot]; var h = c.Half; var one = new V3(1f / MathF.Max(h.X, 0.005f), 1f / MathF.Max(h.Y, 0.005f), 1f / MathF.Max(h.Z, 0.005f)); int at = slot * PieceLimits.MostCorners; var g = c.Grain; g = new V3(g.X - MathF.Floor(g.X / 4f) * 4f, g.Y - MathF.Floor(g.Y / 4f) * 4f, g.Z - MathF.Floor(g.Z / 4f) * 4f);
            for (int i = 0; i < s.Corners.Length; i++)
            {
                var p = Times(s.Corners[i], h) + g; float u, v; switch (s.Face[i]) { case 0: u = p.Z; v = p.Y; break; case 1: u = p.X; v = p.Z; break; case 2: u = p.X; v = p.Y; break; default: u = p.X + p.Z - g.X; v = p.Y; break; }
                Skin[at + i] = new Corner { Normal = Times(s.Normals[i], one).Unit(V3.Up), Uv = PieceWriter.Halves(u, v) };
            }
        }

        private void Launch(ref Chunk c, ref More m, in Wreck w, Gusts gusts, int by, V3 from, float push, float close, V3 off, ref uint dice)
        {
            float thin = MathF.Min(c.Half.X, MathF.Min(c.Half.Y, c.Half.Z)), light = Math.Clamp(MathF.Sqrt(0.09f / MathF.Max(thin * c.Density, 0.02f)), 0.5f, 1.4f), r = Roll(ref dice); c.Speed = w.Speed + V3X.Cross(w.Spin, w.Box.Turn(off)); c.Spin = w.Spin; m.Drift = c.Speed;
            switch (c.Fate)
            {
                case Fate.Blown:
                    var way = (c.At - from).Unit(Ball(ref dice)); if (by < 0) way = (way + V3.Up * 0.5f).Unit(V3.Up);
                    if (by >= 0 && gusts.List[by].Vents > 0) way = Out(gusts, by, c.At, way);
                    float fast = push * light * (0.5f + 2f * r * r * r); /* most lag behind the fire, a few outrun it */ fast = MathF.Max(fast, 2.5f); var v = (way * 0.85f + Ball(ref dice) * (0.10f + 0.35f * Roll(ref dice))) * fast; if (v.Length > Fastest) v = v * (Fastest / v.Length);
                    c.Speed += v; c.Spin += Ball(ref dice) * MathF.Min(fast * (0.25f + 0.75f * Roll(ref dice)) / MathF.Max(c.Radius, 0.2f) * 0.6f, 25f); c.Life = 6f + 6f * Roll(ref dice);
                    bool metal = c.Matter == Matter.Metal || c.Matter == Matter.Alloy; float hot = close * 1.3f - 0.15f + 0.4f * (Roll(ref dice) - 0.5f); c.Heat = Math.Clamp(metal ? hot : c.Matter == Matter.Wood || c.Matter == Matter.Rubber ? hot * 0.8f : hot * 0.25f, 0f, 1f); c.Char = Math.Clamp(close * 0.75f * (0.4f + 0.6f * Roll(ref dice)), 0f, 0.7f);
                    break;
                case Fate.Burned: // hangs on a moment. What is low gives way first, or it would have to pass through the rest
                    float up = w.Box.Turn(off).Y / MathF.Max(MathF.Abs(w.Box.Right.Y) * w.Size.X + MathF.Abs(w.Box.Up.Y) * w.Size.Y + MathF.Abs(w.Box.Ahead.Y) * w.Size.Z, 0.1f) + 0.5f;
                    c.Hold = 0.15f + 0.75f * Math.Clamp(up, 0f, 1f) * (0.7f + 0.3f * r) + 0.12f * r; c.Life = 8f + 5f * r; c.Heat = 0.75f + 0.25f * Roll(ref dice); c.Char = 0.55f; m.Free = true; break;
                case Fate.Cut: c.Speed += w.Box.Turn(off).Unit(V3.Up) * (0.3f + 0.4f * r); c.Spin += Ball(ref dice) * 0.5f; c.Heat = 1f; c.Char = 0.05f; c.Life = 8f + 4f * r; break;
                default: c.Speed += (w.Box.Turn(off).Unit(V3.Up) + Ball(ref dice) * 0.8f) * (1.2f + 3.2f * r); c.Spin += Ball(ref dice) * (2f + 6f * r); c.Life = 7f + 5f * r; break;
            }
            if (c.Hold > 0f) { ref var h = ref Carriers[c.Carrier]; if (h.Here && Sound(h.Pose)) { c.Rides = true; c.At = h.Pose.Into(c.At - h.Pose.At); c.Turn = Q4.From(h.Pose).Back * c.Turn; } else c.Hold = 0f; }
            if (!c.At.Finite || !c.Speed.Finite || !c.Spin.Finite || !Sound(c.Turn)) c.Life = -9f; // Step takes it away
        }

        /// <summary>In a hull the blast goes where it can get out, and takes along what is loose.</summary>
        private static V3 Out(Gusts gusts, int g, V3 at, V3 way)
        {
            int best = -1; float near = float.MaxValue; int first = g * FtdExplosionRealism.Core.Limits.MostVents; for (int i = 0; i < gusts.List[g].Vents; i++) { float d = (gusts.Vents[first + i].At - at).Length - MathF.Sqrt(gusts.Vents[first + i].Area) * 0.5f; if (d < near) { near = d; best = first + i; } }
            if (best < 0 || !gusts.Vents[best].At.Finite || !gusts.Vents[best].Normal.Finite) return way; ref var v = ref gusts.Vents[best]; float share = (gusts.List[g].Contact == Contact.Inside ? 0.75f : 0.4f) * Math.Clamp(1.2f - MathF.Max(near, 0f) / gusts.List[g].Size, 0f, 1f);
            var off = at - v.At; off -= v.Normal * V3.Dot(off, v.Normal); float wide = MathF.Sqrt(v.Area) * 0.45f, beside = off.Length; if (beside > wide) off = off * (wide / beside); // each keeps to its own place in the opening, or they would all fly to one point
            return (way * (1f - share) + (v.At + off + v.Normal * 1.5f - at).Unit(v.Normal) * share).Unit(way);
        }

        /// <summary>The pool is full: pieces worth less than this shrink away, so that there is room in a moment.</summary>
        private void Yield(float worth, int need, V3 eye)
        {
            for (int i = 0; i < List.Length && need > 0; i++) { ref var c = ref List[i]; if (!c.Used || c.Hold > 0f || c.Age > c.Life) continue; if (Worth(c, eye) < worth) { c.Life = c.Age - Fades * 0.8f; need--; } }
        }
        private float Worth(in Chunk c, V3 eye)
        {
            var at = c.Rides ? Carriers[c.Carrier].Pose.Point(c.At) : c.At; return c.Radius * c.Scale / MathF.Max((at - eye).Length, 1f) * (c.Rides || c.Still >= Asleep ? 0.5f : 1f) * Math.Clamp((c.Life - c.Age) / 6f, 0f, 1f);
        }

        // ---- time ----

        /// <summary>Let time pass, at most 0.1 s. With 0 seconds nothing moves.</summary>
        public void Step(float seconds, V3 eye, V3 wind, Gusts gusts, IPieceGround ground)
        {
            Fresh(); Reads = Awake = Asks = broken = 0; if (Count == 0 || !(seconds > 0f)) { if (Count == 0) owed = 0f; shown = true; return; }
            seconds = MathF.Min(seconds, 0.1f); if (!eye.Finite) eye = default; if (!wind.Finite) wind = default; this.eye = eye; this.wind = wind;
            owed += seconds; before = owed; steps = Math.Min((int)(owed / Dt + 1e-3f), MostSteps); owed = MathF.Max(owed - steps * Dt, 0f); if (owed > Dt) owed = 0f;
            for (int i = 0; i < Carriers.Length; i++) Measure(ref Carriers[i], ref reach[i]);
            for (int g = 0; g < gusts.Count; g++) if (gusts.List[g].Age < 1e-4f && gusts.List[g].At.Finite && gusts.List[g].Size > 0f) Kick(gusts.List[g], before);
            Ask(ground); int n = 0, at = turn = (turn + 37) % List.Length; for (int left = Count; left > 0; at = at + 1 == List.Length ? 0 : at + 1) if (List[at].Used) { busy[n++] = at; left--; }
            for (int i = 0; i < Hands; i++) { var h = hands[i]; h.First = n * i / Hands; h.Count = n * (i + 1) / Hands - h.First; h.Most = Limits.Reads / Hands; h.Reads = h.Awake = h.Drops = h.Splits = h.Events = 0; for (int k = 0; k < h.Known.Length; k++) h.Known[k].Of = -1; }
            this.seconds = seconds; blowing = gusts; if (Crew != null && n >= Few) Crew.Run(share, Hands); else for (int i = 0; i < Hands; i++) Share(i); blowing = null;
            foreach (var h in hands)
            {
                Reads += h.Reads; Awake += h.Awake; for (int i = 0; i < h.Events; i++) Note(h.Notes[i], h.Worth[i]);
                for (int i = 0; i < h.Splits; i++) { int k = h.Split[i]; if (List[k].Used && !List[k].Rides) Split(ref List[k], ref more[k], h.Way[i], h.There[i]); }
                for (int i = 0; i < h.Drops; i++) Drop(h.Drop[i]);
            }
            shown = true;
        }
        private const int Few = 24; // fewer are done before the others have woken up

        /// <summary>Time passes for the pieces of one hand.</summary>
        private void Share(int which)
        {
            var w = hands[which]; var gusts = blowing!; float seconds = this.seconds; for (int n = w.First; n < w.First + w.Count; n++)
            {
                int at = busy[n]; ref var c = ref List[at]; ref var m = ref more[at]; if (c.Age == 0f && !c.Rides) c.At -= m.Drift * before; /* born now, but the steps start in the past */ c.Age += seconds; c.Heat *= MathF.Max(0f, 1f - seconds / m.Cool); if (c.Heat < 0.02f) c.Heat = 0f;
                if (c.Age > c.Life) { float rest = c.Life + Fades - c.Age; if (!(rest > 0f)) { w.Drop[w.Drops++] = at; continue; } c.Scale *= rest / (rest + seconds); }
                if (c.Hold > 0f) Hang(ref c, ref m, seconds); else if (c.Rides || c.Still >= Asleep) Lie(w, ref c, ref m, seconds);
                else
                {
                    w.Awake++; Near(ref c, ref m); if (c.Age < 1.2f && gusts.Count > 0) Jet(ref c, ref m, gusts, seconds); bool small = c.Radius / MathF.Max((c.At - eye).Length, 1f) < 0.006f; w.Out = default;
                    for (int s = steps; s > 0 && c.Still < Asleep && !c.Rides; s--) Move(w, ref c, ref m, owed + (s - 1) * Dt, small);
                    if (w.Out.X != 0f || w.Out.Y != 0f || w.Out.Z != 0f) { w.Split[w.Splits] = at; w.Way[w.Splits] = w.Out; w.There[w.Splits++] = w.OutThere; }
                    if (c.Fate == Fate.Burned) { Crumble(ref c, seconds); c.Char = MathF.Min(1f, c.Char + seconds * 2f); }
                }
                if (!c.At.Finite || !c.Speed.Finite || !c.Spin.Finite || !Sound(c.Turn) || !(c.Scale >= 0f)) { w.Drop[w.Drops++] = at; continue; }
                Smoke(w, ref c, ref m, seconds);
            }
        }
        private V3 eye, wind; private bool shown;

        private void Drop(int i) { ref var c = ref List[i]; if (!c.Used) return; c = default; free[freeCount++] = i; Count--; }

        /// <summary>Hangs where the block was, glows and gives way.</summary>
        private void Hang(ref Chunk c, ref More m, float seconds)
        {
            ref var h = ref Carriers[c.Carrier]; if (!h.Here) return; c.Hold -= seconds; c.Char = MathF.Min(1f, c.Char + seconds * 2.5f); c.Heat = MathF.Max(c.Heat, 0.7f); c.Scale = MathF.Max(c.Scale - seconds * 0.16f, 0.90f); // it shrinks, and the cracks glow
            float slow = 0.10f + 0.35f * MathF.Max(0f, 0.35f - c.Hold); c.At -= h.Pose.Into(V3.Up) * (slow * seconds); if (c.Hold > 0f) return;
            uint dice = c.Seed + 3u; Rise(ref c, h, 0f); var side = Ball(ref dice); side.Y = 0f; c.Hold = 0f; c.Speed = h.SpeedAt(c.At) + side * (0.1f + 0.45f * Roll(ref dice)) - V3.Up * slow; m.Drift = c.Speed; c.Spin = h.Spin + Ball(ref dice) * (0.6f + 1.4f * Roll(ref dice)); c.At -= c.Speed * owed;
        }

        /// <summary>From the axes of its craft into the world, as it was so many seconds ago.</summary>
        private static void Rise(ref Chunk c, in Carrier h, float ago) { c.At = h.Pose.Point(c.At); c.Speed = h.SpeedAt(c.At); c.Spin = h.Spin; c.At -= c.Speed * ago; c.Turn = Q4.From(h.Pose) * c.Turn; c.Rides = false; c.Still = 0f; }

        /// <summary>What is burnt through gets smaller all the time.</summary>
        private static void Crumble(ref Chunk c, float seconds) => c.Scale = MathF.Max(c.Scale - seconds * 0.22f * (0.6f + 0.8f * (c.Seed & 255) / 255f), MathF.Min(c.Scale, 0.3f));

        /// <summary>Lies still. Twice a second it looks whether there is still something below it.</summary>
        private void Lie(Hand w, ref Chunk c, ref More m, float seconds)
        {
            if (c.Fate == Fate.Burned) Crumble(ref c, seconds * 0.6f); m.Look -= seconds; if (m.Look > 0f) return; m.Look = 0.5f; if (!c.Rides) return; ref var h = ref Carriers[c.Carrier]; if (!h.Here || h.Grid == null || !w.Spare(1)) return;
            var below = c.At - h.Pose.Into(V3.Up) * (m.Under * c.Scale + 0.25f); if (Read(w, h.Grid, c.Carrier, below) == Cells.Whole) return;
            below = c.At - h.Pose.Into(V3.Up) * (c.Radius * c.Scale + 0.1f); if (Read(w, h.Grid, c.Carrier, below) == Cells.Whole) return; Rise(ref c, h, owed); m.Drift = c.Speed; m.Free = true;
        }

        /// <summary>A new blast throws what flies or lies near it.</summary>
        private void Kick(in Gust g, float before)
        {
            for (int i = 0; i < List.Length; i++)
            {
                ref var c = ref List[i]; if (!c.Used || c.Hold > 0f || c.Age <= 0f) continue; var at = c.Rides ? Carriers[c.Carrier].Pose.Point(c.At) : c.At; if ((at - g.At).Length > g.Size * 1.2f) continue; if (c.Rides) { if (!Carriers[c.Carrier].Here) continue; Rise(ref c, Carriers[c.Carrier], before); } if (c.Still >= Asleep) c.Still = 0f;
                uint dice = c.Seed + (uint)i; float p = Push(g, at, out _) * 0.6f; var way = ((at - g.At).Unit(V3.Up) + V3.Up * 0.35f + Ball(ref dice) * 0.2f) * p; c.Speed += way; float over = (c.Speed - more[i].Drift).Length; if (over > Fastest) c.Speed = more[i].Drift + (c.Speed - more[i].Drift) * (Fastest / over); c.Spin += Ball(ref dice) * MathF.Min(p, 12f);
            }
        }

        /// <summary>Gas that rushes out of an opening takes pieces along: towards the opening from within, and out along its axis in front of it.</summary>
        private void Jet(ref Chunk c, ref More m, Gusts gusts, float seconds)
        {
            if (c.Fate == Fate.Burned) return; float thin = MathF.Min(c.Half.X, MathF.Min(c.Half.Y, c.Half.Z)), hold = 1f - MathF.Exp(-seconds * Math.Clamp(1.1f / MathF.Max(thin * MathF.Sqrt(c.Density) * 4f, 0.05f), 1.2f, 9f) * (0.45f + 1.1f * (c.Seed >> 9 & 255) / 255f));
            for (int g = 0; g < gusts.Count; g++)
            {
                ref var b = ref gusts.List[g]; if (b.Age > 0.4f || b.Vents < 1 || !((c.At - b.At).Length < b.Size * 2.5f)) continue; float gas = 70f * MathF.Exp(-b.Age / 0.2f) * MathF.Min(1f, MathF.Sqrt(b.Size / 8f));
                int best = -1; float near = float.MaxValue; for (int i = g * FtdExplosionRealism.Core.Limits.MostVents, n = i + b.Vents; i < n; i++)
                {
                    var q = c.At - gusts.Vents[i].At; float f = V3.Dot(q, gusts.Vents[i].Normal), d = q.Length; if (f > -0.3f && (q - gusts.Vents[i].Normal * f).Length > MathF.Sqrt(MathF.Max(gusts.Vents[i].Area, 0.3f) / MathF.PI) * 1.1f + f * 0.47f || f < -b.Size) continue; // 25 degrees
                    if (d < near) { near = d; best = i; }
                }
                if (best < 0) continue; ref var v = ref gusts.Vents[best]; var to = c.At - v.At; float along = V3.Dot(to, v.Normal), wide = MathF.Sqrt(MathF.Max(v.Area, 0.3f) / MathF.PI);
                var blow = along > -0.3f ? v.Normal * (gas / (1f + along / (3f * wide + 2f))) + (to - v.Normal * along) * 0.6f : (v.Normal * (0.6f * wide) - to).Unit(v.Normal) * (gas * (0.25f + 0.75f * wide / MathF.Max(near, wide)));
                var gain = blow + m.Drift - c.Speed; if (gain.Finite && V3.Dot(gain, blow) > 0f) c.Speed += gain * hold;
            }
        }

        // ---- sea and land ----

        private readonly int[] asks = new int[64]; private readonly float[] soon = new float[64];

        /// <summary>Ask how far down sea and land are, for those that may arrive first. In between a piece goes on from its last answer.</summary>
        private void Ask(IPieceGround ground)
        {
            int most = Math.Min(Limits.Asks, asks.Length), n = 0, left = Count;
            for (int i = 0; i < List.Length && left > 0; i++)
            {
                ref var c = ref List[i]; if (!c.Used) continue; left--; if (c.Rides || c.Still >= Asleep || c.Age < c.AskAt) continue; ref var m = ref more[i];
                float when = m.Asked ? Arrives(MathF.Min(c.Wet ? 0f : c.OverSea, c.OverLand), c.Speed.Y) + (c.Wet ? 1f : 0f) : -1f; if (n == most && when >= soon[n - 1]) continue; if (n < most) n++;
                int k = n - 1; for (; k > 0 && soon[k - 1] > when; k--) { soon[k] = soon[k - 1]; asks[k] = asks[k - 1]; } soon[k] = when; asks[k] = i;
            }
            for (int k = 0; k < n; k++)
            {
                ref var c = ref List[asks[k]]; ref var m = ref more[asks[k]]; if (m.Asked && c.AskAt > c.Age) continue; bool first = !m.Asked; float sea = ground.OverSea(c.At), land = ground.OverLand(c.At); if (float.IsNaN(sea)) sea = Blast.Nothing; if (float.IsNaN(land)) land = Blast.Nothing; Asks++; Told(ref c, ref m, sea, land);
                if (first) for (int i = 0; i < List.Length; i++) { ref var o = ref List[i]; if (o.Used && !more[i].Asked && more[i].Block == m.Block && !o.Rides) { float up = o.At.Y - c.At.Y; Told(ref o, ref more[i], sea >= Blast.Nothing ? sea : sea + up, land >= Blast.Nothing ? land : land + up); } } // its sisters are close by, and get answers of their own later
            }
        }
        private static void Told(ref Chunk c, ref More m, float sea, float land)
        {
            if (!m.Asked) { m.Deep = MathF.Min(sea, 0f) - 6f; if (sea < 0f) { c.Wet = m.Splashed = true; c.Heat = 0f; } } // born under water: it breaks no surface
            c.OverSea = sea; c.OverLand = land; m.Asked = true; float t = Arrives(MathF.Min(c.Wet ? Blast.Nothing : sea, land), c.Speed.Y); c.AskAt = c.Age + (c.Wet ? 0.2f : Math.Clamp(t * 0.5f, 0.03f, 0.8f));
        }
        private static float Arrives(float down, float rise) => down <= 0f ? 0f : down > 5000f ? 30f : (rise + MathF.Sqrt(MathF.Max(rise * rise + 2f * G * down, 0f))) / G;

        // ---- one step of one piece ----

        private struct Reach { public V3 Mid; public float Radius; public V3 Low, High; public bool On; }
        private readonly Reach[] reach = new Reach[PieceLimits.MostCarriers];
        private static void Measure(ref Carrier h, ref Reach r)
        {
            r.On = false; if (!h.Here || h.Grid == null || !Sound(h.Pose)) return; if (!h.Speed.Finite) h.Speed = default; if (!h.Spin.Finite) h.Spin = default; if (!h.Centre.Finite) h.Centre = h.Pose.At;
            h.Grid.Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1); if (x1 < x0 || y1 < y0 || z1 < z0) return; r.Low = new V3(x0 - 0.5f, y0 - 0.5f, z0 - 0.5f); r.High = new V3(x1 + 0.5f, y1 + 0.5f, z1 + 0.5f); r.Mid = h.Pose.Point((r.Low + r.High) * 0.5f); r.Radius = (r.High - r.Low).Length * 0.5f; r.On = true;
        }

        /// <summary>Which craft it may touch in this call.</summary>
        private void Near(ref Chunk c, ref More m) { m.Near = 0; for (int i = 0; i < reach.Length; i++) if (reach[i].On && (c.At - reach[i].Mid).Length < reach[i].Radius + c.Radius + (c.Speed - Carriers[i].Speed).Length * 0.12f + 1f) m.Near |= 1u << i; }

        /// <param name="late">Seconds from the end of this step to the moment at which the poses of the craft hold.</param>
        private void Move(Hand w, ref Chunk c, ref More m, float late, bool small)
        {
            var v = c.Speed; v.Y -= G * Dt; float size = c.Radius * c.Scale;
            float lee = c.Fate == Fate.Burned ? Math.Clamp(1.6f - 0.4f * c.Age, 0f, 1f) : 0f; /* in the lee of its craft what burns off falls straight */ var gas = v - (c.Wet ? default : wind * (1f - lee) + m.Drift * lee); float fast = gas.Length, brake = m.Air * fast * Dt / MathF.Max(c.Scale, 0.2f);
            if (m.Air > 0.004f && fast > 3f && !c.Wet) { var h = c.Half; var flat = c.Turn.Turn(h.X < h.Y && h.X < h.Z ? new V3(1f, 0f, 0f) : h.Y < h.Z ? new V3(0f, 1f, 0f) : new V3(0f, 0f, 1f)); float lift = MathF.Min(brake * 1.5f, 0.3f) * V3.Dot(gas, flat); v -= flat * lift; brake *= 0.5f; c.Spin += V3X.Cross(flat, gas) * (MathF.Min(m.Air, 0.02f) * 6f * Dt); } // light and flat: it slips sideways and flutters
            v -= gas * MathF.Min(brake, 0.5f); c.Spin = c.Spin * (1f - 0.25f * Dt); float spin = c.Spin.Length; if (spin > 30f) c.Spin = c.Spin * (30f / spin);
            if (c.OverSea < size && m.Asked && c.OverSea < 5000f) Swim(w, ref c, ref m, ref v, size);
            c.Speed = v; c.At += v * Dt; c.Turn = c.Turn.After(c.Spin, Dt); if (c.OverSea < 5000f) c.OverSea += v.Y * Dt; if (c.OverLand < 5000f) c.OverLand += v.Y * Dt;
            bool touch = false; for (int i = 0; m.Near >> i != 0; i++) if ((m.Near >> i & 1) != 0 && !(small && w.Reads > w.Most * 3 / 4)) touch |= Touch(w, ref c, ref m, i, late);
            if (c.OverLand < size && m.Asked && c.OverLand < 5000f && !c.Rides) touch |= Ground(w, ref c, ref m, size);
            if (!touch) c.Still = 0f;
        }

        private void Swim(Hand w, ref Chunk c, ref More m, ref V3 v, float size)
        {
            float under = Math.Clamp((size - c.OverSea) / (2f * size + 0.01f), 0f, 1f); if (c.OverSea < 0f && !c.Wet)
            {
                c.Wet = true; c.AskAt = c.Age; float hit = MathF.Max(-v.Y, 0f); if (!m.Splashed) { m.Splashed = true; w.Note(new PieceEvent { Deed = PieceDeed.Splash, At = new V3(c.At.X, c.At.Y - c.OverSea, c.At.Z), Speed = v, Size = size * 2f, Heat = c.Heat, Matter = c.Matter, OverSea = 0f, OverLand = c.OverLand }, size / MathF.Max((c.At - eye).Length, 1f) * (2f + hit * 0.2f)); }
                v = v * 0.45f; c.Spin = c.Spin * 0.4f; c.Heat = 0f;
            }
            float slow = MathF.Exp(-Dt * under * (1.6f + 0.5f * v.Length)); v.Y += G * Dt * under / MathF.Max(c.Density, 0.35f); v = v * slow; c.Spin = c.Spin * MathF.Exp(-Dt * under * 2.5f);
            if (c.OverSea < m.Deep && c.Age < c.Life) c.Life = c.Age; else if (c.Density < 1f && under > 0f) c.Life = MathF.Max(c.Life, MathF.Min(c.Age + 1f, 16f)); // what floats stays longer
        }

        private bool Ground(Hand w, ref Chunk c, ref More m, float size)
        {
            float low = Lowest(c, V3.Up, out var foot); if (low < c.OverLand) return false; float up = low - c.OverLand; c.At.Y += up; c.OverLand += up; if (c.OverSea < 5000f) c.OverSea += up; Hit(w, ref c, ref m, foot, V3.Up, default, default, 1f);
            // The other feet that are down too, or it would rock for ever.
            foreach (var f in Shapes.All[c.Shape].Feet) { var p = c.Turn.Turn(Times(f, c.Half) * c.Scale); if (p.Y < 0.03f - low && (p - foot).Length > 0.02f) Hit(w, ref c, ref m, p, V3.Up, default, default, 0.7f); }
            return Settle(w, ref c, ref m, -1, default, default, 0f);
        }

        /// <summary>How far it reaches down against this direction, and which point does.</summary>
        private float Lowest(in Chunk c, V3 up, out V3 foot) { float low = 0f; foot = default; foreach (var f in Shapes.All[c.Shape].Feet) { var p = c.Turn.Turn(Times(f, c.Half) * c.Scale); float d = -V3.Dot(p, up); if (d > low) { low = d; foot = p; } } return low; }

        private static int Round(float v) => (int)MathF.Floor(v + 0.5f);
        private byte Read(Hand w, IHull grid, int of, V3 p) => Read(w, grid, of, Round(p.X), Round(p.Y), Round(p.Z));
        private byte Read(Hand w, IHull grid, int of, int x, int y, int z)
        {
            ref var r = ref reach[of]; if (x < r.Low.X || y < r.Low.Y || z < r.Low.Z || x > r.High.X || y > r.High.Y || z > r.High.Z) return Cells.Air;
            var known = w.Known; for (int i = 0; i < known.Length; i++) { ref var k = ref known[i]; if (k.X == x && k.Y == y && k.Z == z && k.Of == of) return k.Cell; }
            if (w.Reads >= w.Most) return Cells.Air; w.Reads++; byte cell = grid.Cell(x, y, z); w.KnownAt = w.KnownAt + 1 & 3; known[w.KnownAt] = new Known { X = x, Y = y, Z = z, Of = of, Cell = cell }; return cell;
        }

        /// <summary>
        /// Against the blocks of one craft, in its axes. The four feet that lead the way are tested, and for a fast one up to three points along its way:
        /// 90 m/s is 1.5 m in one step.
        /// </summary>
        private bool Touch(Hand w, ref Chunk c, ref More m, int of, float late)
        {
            var foot = w.Foot; var lead = w.Lead;             ref var h = ref Carriers[of]; ref var r = ref reach[of]; var grid = h.Grid!; var there = h.SpeedAt(c.At); var at = h.Pose.Into(c.At + there * late - h.Pose.At); float size = c.Radius * c.Scale;
            var way = h.Pose.Into(c.Speed - there); var step = way * Dt; float far = step.Length, reachOut = size + MathF.Min(far, 3f);
            if (at.X < r.Low.X - reachOut || at.Y < r.Low.Y - reachOut || at.Z < r.Low.Z - reachOut || at.X > r.High.X + reachOut || at.Y > r.High.Y + reachOut || at.Z > r.High.Z + reachOut) { m.Free = true; return false; }
            if (!w.Spare(12)) return false; var from = at - step; // where its middle was: out in the open
            if (!m.Free) { if (Read(w, grid, of, at - step) == Cells.Whole) return false; m.Free = true; } // born inside a block: it does not count until it was out once
            if (far > 0.4f) // along its way, so that no wall is missed
            {
                int n = Math.Min(3, (int)(far / 0.45f)); for (int i = 1; i <= n; i++) { float back = 1f - i / (n + 1f); var p = at - step * back; if (Read(w, grid, of, p) != Cells.Whole) continue; at = p; c.At -= h.Pose.Turn(step * back); break; }
            }
            // The feet that go first. Weight counts too, or something at rest would not know what it stands on.
            var down = h.Pose.Into(V3.Up) * -1.5f + way; var shape = Shapes.All[c.Shape]; int held = 1; foot[0] = default; var feet = shape.Feet; float grow = c.Scale * 0.92f;
            var ax = h.Pose.Into(c.Turn.Turn(new V3(c.Half.X * grow, 0f, 0f))); var ay = h.Pose.Into(c.Turn.Turn(new V3(0f, c.Half.Y * grow, 0f))); var az = h.Pose.Into(c.Turn.Turn(new V3(0f, 0f, c.Half.Z * grow))); float dx = V3.Dot(ax, down), dy = V3.Dot(ay, down), dz = V3.Dot(az, down);
            for (int i = 0; i < feet.Length; i++)
            {
                var f = feet[i]; float d = f.X * dx + f.Y * dy + f.Z * dz; if (held == 5 && d <= lead[4]) continue; if (held < 5) held++;
                int k = held - 1; for (; k > 1 && lead[k - 1] < d; k--) { lead[k] = lead[k - 1]; foot[k] = foot[k - 1]; } lead[k] = d; foot[k] = new V3(ax.X * f.X + ay.X * f.Y + az.X * f.Z, ax.Y * f.X + ay.Y * f.Y + az.Y * f.Z, ax.Z * f.X + ay.Z * f.Y + az.Z * f.Z);
            }
            V3 push = default; bool hit = false; float share = 1f;
            for (int i = 0; i < held; i++)
            {
                var p = at + foot[i]; int x = Round(p.X), y = Round(p.Y), z = Round(p.Z); if (Read(w, grid, of, x, y, z) != Cells.Whole) continue;
                if (!Side(w, grid, of, x, y, z, p, p - from, out var n, out float deep)) continue; // walled in on all sides that matter: nobody sees it
                hit = true; if (n.X * push.X >= 0f && MathF.Abs(push.X) < MathF.Abs(n.X * deep)) push.X = n.X * deep; if (n.Y * push.Y >= 0f && MathF.Abs(push.Y) < MathF.Abs(n.Y * deep)) push.Y = n.Y * deep; if (n.Z * push.Z >= 0f && MathF.Abs(push.Z) < MathF.Abs(n.Z * deep)) push.Z = n.Z * deep;
                Hit(w, ref c, ref m, h.Pose.Turn(foot[i]), h.Pose.Turn(n), there, h.Spin, share); share = 0.7f;
            }
            if (!hit) return false; c.At += h.Pose.Turn(push); return Settle(w, ref c, ref m, of, there, h.Spin, late);
        }

        /// <summary>Through which side of a whole block a point stuck in: the one that lies between it and where the middle of the piece was. Only a side with nothing behind it.</summary>
        private bool Side(Hand hand, IHull grid, int of, int x, int y, int z, V3 p, V3 way, out V3 normal, out float deep)
        {
            float fx = p.X - x, fy = p.Y - y, fz = p.Z - z; bool slow = V3.Dot(way, way) < 1e-4f; int tried = 0; normal = default; deep = 0f;
            for (int k = 0; k < 3; k++)
            {
                int best = -1; float least = float.MaxValue; for (int d = 0; d < 6; d++)
                {
                    if ((tried >> d & 1) != 0) continue; float f = d < 2 ? fx : d < 4 ? fy : fz, w = d < 2 ? way.X : d < 4 ? way.Y : way.Z, s = (d & 1) == 0 ? 1f : -1f, e = 0.5f - s * f, t = slow ? e : w * s < -1e-3f ? e / (-w * s) : 1e3f + e; if (t < least) { least = t; best = d; deep = e; }
                }
                tried |= 1 << best; float q = (best & 1) == 0 ? 1f : -1f; normal = best < 2 ? new V3(q, 0f, 0f) : best < 4 ? new V3(0f, q, 0f) : new V3(0f, 0f, q);
                if (Read(hand, grid, of, x + (int)normal.X, y + (int)normal.Y, z + (int)normal.Z) != Cells.Whole) { deep = MathF.Min(deep, 1f); return true; }
            }
            return false;
        }

        /// <summary>Bounce and friction at one point, against a surface that moves.</summary>
        private void Hit(Hand hand, ref Chunk c, ref More m, V3 foot, V3 n, V3 there, V3 turning, float share)
        {
            var w = WayOf(c); var v = c.Speed + V3X.Cross(c.Spin - turning, foot) - there; float into = V3.Dot(v, n); if (into >= 0f) return; float hard = -into; var arm = V3X.Cross(foot, n); float heavy = 1f / (c.Light + V3.Dot(arm, Lever(c, m, arm)));
            float j = hard * (1f + (hard > 1.2f ? w.Bounce : 0f)) * heavy * share; var slide = v - n * into; float slip = slide.Length; var impulse = n * j; if (slip > 1e-3f) impulse -= slide * (MathF.Min(w.Rub * j, slip * heavy * 0.8f) / slip);
            c.Speed += impulse * c.Light; c.Spin += Lever(c, m, V3X.Cross(foot, impulse)); if (hard < 3f || share < 1f) return;
            float seen = c.Radius * c.Scale / MathF.Max((c.At - eye).Length, 1f); bool soft = c.Matter == Matter.Stone || c.Fate == Fate.Burned;
            if (soft) hand.Note(new PieceEvent { Deed = PieceDeed.Dust, At = c.At + foot, Speed = there + n * (0.1f * hard), Size = c.Radius * c.Scale * (1f + 0.03f * hard), Matter = c.Matter, Heat = c.Fate == Fate.Burned ? 0.3f : 0f, OverSea = c.OverSea, OverLand = c.OverLand }, seen * hard * 0.15f);
            if (c.Fate == Fate.Burned) { c.Scale *= 0.85f; if (m.Splits < 2 && c.Radius * c.Scale > 0.14f) { hand.Out = n; hand.OutThere = there; } } // burnt through: it goes to crumbs where it lands
        }

        private V3 Lever(in Chunk c, in More m, V3 torque) => c.Turn.Turn(Times(c.Turn.Back.Turn(torque), m.Turns));

        /// <summary>Into crumbs, on the way out of what it broke on. Only once it was pushed out, or they would be born inside.</summary>
        private void Split(ref Chunk c, ref More m, V3 n, V3 there)
        {
            m.Splits++; uint dice = c.Seed * 31u + m.Splits; int count = Math.Min(2, freeCount - List.Length / 5); if (count < 1) return; c.Half = c.Half * 0.78f; Weigh(ref c, ref m);
            for (int k = 0; k < count; k++)
            {
                int slot = free[--freeCount]; Count++; ref var o = ref List[slot]; ref var p = ref more[slot]; o = c; p = m; o.Seed = c.Seed + 101u * (uint)(k + 1) + m.Splits; o.Half = c.Half * (0.45f + 0.35f * Roll(ref dice)); o.Turn = (o.Turn * new Q4(0.5f, 0.5f, k == 0 ? 0.5f : -0.5f, 0.5f)); var side = Ball(ref dice); side -= n * V3.Dot(side, n); o.At += side * (c.Radius * 0.5f);
                o.Speed = there + Heap(c.Speed - there + side * (0.3f + 0.6f * Roll(ref dice)) + n * (0.5f * Roll(ref dice))); o.Spin = Ball(ref dice) * 6f; o.Life = o.Age + 2f + 4f * Roll(ref dice); Weigh(ref o, ref p); Dress(slot, Shapes.All[o.Shape]);
            }
        }

        /// <summary>What is burnt through lands in a heap: it has no spring left that would throw it aside.</summary>
        private static V3 Heap(V3 slip) { float k = MathF.Min(1f, 0.7f / MathF.Max(MathF.Sqrt(slip.X * slip.X + slip.Z * slip.Z), 0.01f)); return new V3(slip.X * k, MathF.Min(slip.Y, 1f), slip.Z * k); }

        /// <summary>After it was touched: roll less, and fall asleep when it has hardly moved for a while.</summary>
        private bool Settle(Hand w, ref Chunk c, ref More m, int on, V3 there, V3 turning, float late)
        {
            var slip = c.Speed - there; var spin = c.Spin - turning; float moving = slip.Length + spin.Length * c.Radius * c.Scale * 0.5f; float calm = moving < 1.2f ? 0.86f : 0.985f; c.Spin = turning + spin * calm; if (moving < 0.6f) c.Speed = there + slip * 0.9f; else if (c.Fate == Fate.Burned) c.Speed = there + Heap(slip);
            if (moving > 0.36f) { c.Still = 0f; return true; } c.Still += Dt; if (c.Still < 0.4f) return true; uint dice = c.Seed + 77u; c.Life = c.Age + (8f + 12f * Roll(ref dice)) * (1f - 0.6f * Count / List.Length) * (c.Fate == Fate.Burned ? 0.4f : 1f);
            c.Speed = c.Spin = default; if (on < 0) { c.Still = Asleep; return true; }
            ref var h = ref Carriers[on]; m.Under = Lowest(c, V3.Up, out _) / MathF.Max(c.Scale, 0.05f); var now = c.At + there * late; c.Carrier = (sbyte)on; c.At = h.Pose.Into(now - h.Pose.At); c.Turn = Q4.From(h.Pose).Back * c.Turn; c.Rides = true; m.Drift = h.SpeedAt(now); return true;
        }

        // ---- what others see of it ----

        /// <summary>Where to draw it at the moment of the last Step.</summary>
        internal void Place(int i, out V3 at, out Q4 turn)
        {
            ref var c = ref List[i]; if (c.Rides) { ref var h = ref Carriers[c.Carrier]; at = h.Pose.Point(c.At); turn = Q4.From(h.Pose) * c.Turn; return; }
            if (c.Still >= Asleep) { at = c.At; turn = c.Turn; return; } float back = MathF.Min(Dt - owed, c.Age); at = c.At - (c.Speed - more[i].Drift) * back + more[i].Drift * (owed * (c.Age > 0f ? 1f : 0f)); turn = c.Turn.After(c.Spin, -back);
        }

        /// <summary>Trails, embers and ash, about twelve times a second at most.</summary>
        private void Smoke(Hand w, ref Chunk c, ref More m, float seconds)
        {
            m.Since += seconds; if (m.Since < 0.08f || c.Rides && c.Hold <= 0f || c.Still >= Asleep || c.Wet) return; bool burnt = c.Fate == Fate.Burned; float size = c.Radius * c.Scale; PieceDeed deed; float worth = 1f;
            if (burnt) { uint n = (c.Seed >> 3) + (uint)(c.Age * 11f); deed = (n & 3) == 0 && c.Heat > 0.12f ? PieceDeed.Embers : (n & 3) == 2 && c.Hold <= 0f ? PieceDeed.Ash : PieceDeed.Smoke; if (deed == PieceDeed.Smoke && c.Age > 3.5f) return; }
            else { if (c.Heat < 0.12f || c.Matter == Matter.Glass || (c.Speed - m.Drift).Length < 5f) return; bool trails = (c.Seed * 0x9E3779B1u >> 30) != 0; if (!trails) return; deed = PieceDeed.Smoke; worth = 1.5f; if (c.Age < 0.12f) deed = PieceDeed.Embers; }
            var at = c.At; if (c.Rides) { ref var h = ref Carriers[c.Carrier]; if (!h.Here) return; at = h.Pose.Point(c.At); }
            var speed = c.Rides ? m.Drift : c.Speed; w.Note(new PieceEvent { Deed = deed, At = at, Speed = speed, Size = size * 2f, Heat = c.Heat, Seconds = MathF.Min(m.Since, c.Age), Matter = c.Matter, OverSea = c.OverSea, OverLand = c.OverLand }, size / MathF.Max((at - eye).Length, 1f) * worth); m.Since = 0f;
        }

        private readonly float[] weight = new float[PieceLimits.MostEvents];
        /// <summary>Those of the last Step were taken, so the next ones start from nothing. Break may come before Step.</summary>
        private void Fresh() { if (shown) EventCount = 0; shown = false; }
        private void Note(in PieceEvent e, float worth) { Fresh(); EventCount = Keep(Events, weight, EventCount, e, worth); }
        /// <summary>One more, or in the place of the one worth least when all are taken. Returns how many there are.</summary>
        private static int Keep(PieceEvent[] to, float[] worths, int count, in PieceEvent e, float worth) { int i = count; if (i < to.Length) count++; else { i = 0; for (int k = 1; k < to.Length; k++) if (worths[k] < worths[i]) i = k; if (worths[i] >= worth) return count; } worths[i] = worth; to[i] = e; return count; }

        // ---- the owner ----

        /// <summary>A piece still hangs on or lies on this craft.</summary>
        public bool Uses(int carrier) { if (Count > 0) for (int i = 0; i < List.Length; i++) if (List[i].Used && List[i].Rides && List[i].Carrier == carrier) return true; return false; }
        /// <summary>This craft is gone. What was on it falls.</summary>
        public void Leave(int carrier)
        {
            ref var h = ref Carriers[carrier]; if (Count > 0) for (int i = 0; i < List.Length; i++) { ref var c = ref List[i]; if (!c.Used || !c.Rides || c.Carrier != carrier) continue; if (!Sound(h.Pose) || h.Pose.Up.Length < 0.5f) { Drop(i); continue; } Rise(ref c, h, owed); c.Hold = 0f; more[i].Drift = c.Speed; }
            h = default;
        }

        public void Shift(V3 by)
        {
            if (!by.Finite) return; for (int i = 0; i < List.Length && Count > 0; i++) if (List[i].Used && !List[i].Rides) List[i].At += by;
            for (int i = 0; i < Carriers.Length; i++) { Carriers[i].Pose.At += by; Carriers[i].Centre += by; } for (int i = 0; i < EventCount; i++) Events[i].At += by; eye += by;
        }

        public void Clear() { Array.Clear(List, 0, List.Length); Array.Clear(Carriers, 0, Carriers.Length); for (int i = 0; i < free.Length; i++) free[i] = free.Length - 1 - i; freeCount = free.Length; Count = EventCount = Awake = Reads = Asks = broken = 0; owed = 0f; shown = false; }
    }
}
