using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>
    /// Turns blasts, fires, smoke and the deeds of pieces into what the GPU needs: clouds, births of parcels and sparks, lamps,
    /// pressure waves, marks on the sea, flames, plumes.
    /// It keeps all ceilings and allocates nothing after its constructor. Main thread only, no Unity types.
    ///
    /// Per frame:   Sea first; Begin, Open, Follow, Grow, Trail, Show, Burns, Carry, Puff as things happen; Step once; Fill when the camera takes its picture.
    /// Step without Fill is allowed. Births then wait for the next Fill, so nothing is lost while no picture is taken.
    ///
    /// Places of parcels and sparks are relative to the Origin of their cloud, and that is NOT the place of the blast: several
    /// blasts may share a cloud. Always go through Local(cloud, place).
    ///
    /// Anchors. A blast that gets no cloud (too small, too far, no slot) still needs something for its sparks and wisps to hang on.
    /// Slots from limits.Clouds up are such anchors: Place.w is 1, so Current() holds in every shader, and Build.x stays -1, so
    /// nothing is painted, lit or marched. Live.Cloud is then an anchor, HasGrid(cloud) is false, and Emit works as always for sparks
    /// and wisps. Smoke sent to an anchor is dropped. Blasts share an anchor if the same surface is below them.
    /// Emit keeps cloud and anchor alive until its last birth has died, so nobody else has to.
    /// </summary>
    public sealed partial class Stage
    {
        /// <summary>Vented: seconds since the way out opened. Push: a second explosion in the hull, 1 to 0. Pops of them are still to come, the next at NextPop. Blast.Size is what is shown, Real the radius of the damage, Crowd what a crowd left of it, see Stage.Scale.cs. Shown: size of its last fireball, From: Age at which that began, Ball: how far its gas has pushed the smoke of plumes.</summary>
        private struct Live { public Blast Blast; public int Id, Cloud, Vents, Pops; public float Age, Vented, Push, NextPop, Real, Crowd, Shown, From, Ball; public Pose Pose; public V3 Speed; public bool Open; }
        /// <summary>Spent and Life: age and end. Late: since its grid was built. Calm: since its last blast. Size: what Look.x moves towards.</summary>
        private struct Body { public Cloud Data; public float Life, Spent, Late, Calm, Size; public int Side, X, Y, Z; public bool Used, Built; }

        private const float Largest = 150f;
        private readonly Limits limits;
        private readonly Live[] live = new Live[Limits.MostBlasts]; private readonly Vent[] vents = new Vent[Limits.MostBlasts * Limits.MostVents];
        private readonly Body[] clouds = new Body[Limits.MostClouds]; private readonly int[] order = new int[Limits.MostClouds]; private readonly float[] key = new float[Limits.MostClouds];
        private readonly Emitter[] waiting = new Emitter[Limits.MostEmitters]; private readonly float[] weight = new float[Limits.MostEmitters]; private readonly float[] shine = new float[Limits.MostLamps];
        private readonly Ring parcels, sparks; private float fine => MathF.Sqrt(limits.Parcels / 32768f) * limits.Amount; // the player may change Amount at any time
        private int waitingCount, nextId = 1, picture; private uint stamp, dice = 1; private float owed; private double now; private V3 eye;

        /// <summary>Lights to show now, brightest first. The game side makes a Unity light of each.</summary>
        public readonly Lamp[] Lamps = new Lamp[Limits.MostLamps]; public int LampCount { get; private set; }
        /// <summary>Which of the Lamps are fires that last, and not blasts.</summary>
        public readonly bool[] Lasting = new bool[Limits.MostLamps];
        /// <summary>False when nothing at all is left to simulate or draw. Then no picture needs to be submitted.</summary>
        public bool Alive { get; private set; }
        public int Blasts { get; private set; } public int CloudsInUse { get; private set; }
        /// <summary>Blasts, births, fires and plumes refused because a ceiling was reached.</summary>
        public int Dropped { get; private set; }

        public Stage(Limits limits)
        {
            this.limits = limits; if (limits.Clouds > Limits.MostClouds) throw new ArgumentException("too many clouds");
            for (int i = 0; i < limits.Clouds; i++) limits.Place(i, out clouds[i].X, out clouds[i].Y, out clouds[i].Z, out clouds[i].Side);
            for (int i = limits.Clouds; i < clouds.Length; i++) clouds[i].Side = 1;
            knots = new Knot[limits.Knots]; ClearPlumes(); parcels = new Ring(limits.Parcels); sparks = new Ring(limits.Sparks);
        }

        /// <summary>
        /// Show a blast. If Contact is Inside, only the flash shows until Open says where it leaves.
        /// Returns a number for the other calls, or 0 when it was not taken.
        /// </summary>
        public int Begin(in Blast seen)
        {
            if (!seen.At.Finite || !(seen.Size > 0f && seen.Size < float.MaxValue) || (seen.At - eye).Length > limits.Range) return 0;
            var b = seen; float real = MathF.Min(b.Size, Largest), crowd = Grand(b.Cause) ? 1f : Crowd(b.At); b.Size = Shown(real, b.Cause, crowd); if (!b.Carry.Finite) b.Carry = default; b.Normal = b.Normal.Finite ? b.Normal.Unit(default) : default; if (float.IsNaN(b.OverSea)) b.OverSea = Blast.Nothing; if (float.IsNaN(b.OverLand)) b.OverLand = Blast.Nothing;
            int at = 0; float least = float.MaxValue; // a free place, or that of the blast which has the least left to do
            for (int i = 0; i < live.Length; i++) { float w = live[i].Id == 0 ? -1f : live[i].Blast.Size * (live[i].Open ? 3f : MathF.Exp(-live[i].Age)); if (w < least) { least = w; at = i; } }
            if (least > b.Size) { Dropped++; return 0; } Remember(b.At, real); if (!Grand(b.Cause)) Crowding = crowd;
            // What is shut in gets no cloud before it has a way out.
            int cloud = b.Contact == Contact.Inside ? Anchor(b) : Take(b); bool rich = b.Cause == Cause.Magazine || b.Cause == Cause.Fuel;
            live[at] = new Live { Blast = b, Real = real, Crowd = crowd, Id = nextId++, Cloud = cloud, Pose = Pose.Level(b.At), Pops = rich ? 2 + (int)MathF.Min(b.Size * 0.3f, 6f) : 0, NextPop = 0.12f }; if (nextId <= 0) nextId = 1; Alive = true;
            if (b.Contact != Contact.Inside) { live[at].Shown = b.Size; Fireball(live[at]); } BeginEffects(live[at]);
            return live[at].Id;
        }

        /// <summary>
        /// The openings are known, in the axes of craft. Call it again when more tears open; the newest list counts.
        /// No openings for a blast Inside: it stays shut in, and only its flash shows.
        /// </summary>
        public void Open(int id, Vent[] list, int count, in Pose craft)
        {
            int i = Find(id); if (i < 0) return;
            ref var l = ref live[i]; int n = 0; bool torn = l.Open && Torn(i), again = l.Open;
            for (int k = 0; k < count && n < Limits.MostVents; k++) { var v = list[k]; v.Normal = v.Normal.Finite ? v.Normal.Unit(default) : default; if (v.Area > 0f && v.Area < 1e5f && v.At.Finite && v.Normal.Length > 0.5f) { if (!(v.Distance > 0f)) v.Distance = 0f; vents[i * Limits.MostVents + n++] = v; } }
            count = n; l.Vents = n; l.Pose = craft; l.Open = count > 0;
            if (again && !torn && l.Open && Torn(i)) l.Vented = 0f; // so far only old gaps were known, now the real breach is there
            if (l.Open && !HasGrid(l.Cloud)) l.Cloud = Take(l.Blast);
        }

        private bool Torn(int i) { for (int v = 0; v < live[i].Vents; v++) if (vents[i * Limits.MostVents + v].Fresh > 0f) return true; return false; }

        /// <summary>The craft moved. Call once per frame for blasts that have vents.</summary>
        public void Follow(int id, in Pose craft, V3 speed) { int i = Find(id); if (i >= 0) { live[i].Pose = craft; live[i].Speed = speed; } }

        /// <summary>The blast turned out larger than the game's picture request said, for example a magazine. Never shrinks it.</summary>
        public void Grow(int id, float size, Cause cause)
        {
            int i = Find(id); if (i < 0 || !(size > live[i].Real && size < float.MaxValue)) return; size = MathF.Min(size, Largest);
            ref var l = ref live[i]; float had = l.Blast.Size; l.Real = size; if (Grand(cause)) l.Crowd = 1f; size = MathF.Max(Shown(size, cause, l.Crowd), had); l.Blast.Size = size; l.Blast.Cause = cause; if (cause == Cause.Magazine || cause == Cause.Fuel) l.Pops = Math.Max(l.Pops, 3);
            if (l.Blast.Contact != Contact.Inside && size > had * 1.25f && l.Age < 0.5f) { l.Cloud = Take(l.Blast); l.Shown = size; l.From = l.Age; Fireball(l); } // the small ball is swallowed by the large one
        }

        /// <summary>Whether this blast can still use Follow. The game side stops following when it is over.</summary>
        public bool Going(int id) => Find(id) >= 0;

        private Swell tide; private F4 lastTide; private SwellShape? shape; private bool Wavy => tide.Form.X > 0f;
        /// <summary>The waves of the sea at this moment. Call it once per frame, before anything else here. Without it, or without a shape, the sea is flat.</summary>
        public void Sea(in Swell now, SwellShape? of) { tide = now; shape = of; if (of == null) tide.Form.X = 0f; }
        private float Water(V3 at) => shape!.Height(tide, at.X, at.Z, eye);

        /// <summary>The game moved its coordinates: new place = old place + by. Safe at any moment.</summary>
        public void Shift(V3 by)
        {
            for (int i = 0; i < live.Length; i++) { live[i].Blast.At += by; live[i].Pose.At += by; }
            for (int i = 0; i < clouds.Length; i++) { ref var o = ref clouds[i].Data.Origin; o.X += by.X; o.Y += by.Y; o.Z += by.Z; }
            for (int i = 0; i < LampCount; i++) { ref var o = ref Lamps[i].At; o.X += by.X; o.Y += by.Y; o.Z += by.Z; }
            tide.Now.X -= by.X; tide.Now.Y -= by.Z; tide.Now.W += by.Y; lastTide.X -= by.X; lastTide.Y -= by.Z; eye += by; for (int i = 0; i < hits.Length; i++) hits[i].At += by; ShiftEffects(by); ShiftFires(by); ShiftPlumes(by);
        }

        /// <summary>Forget everything at once, for example when a battle is left.</summary>
        public void Clear()
        {
            // What still lies in the GPU's rings carries stamps that never come back, so it dies with the next picture.
            Array.Clear(live, 0, live.Length); Array.Clear(hits, 0, hits.Length); Crowding = 1f; for (int i = 0; i < clouds.Length; i++) { clouds[i].Used = clouds[i].Built = false; clouds[i].Data = default; }
            waitingCount = LampCount = Blasts = CloudsInUse = 0; owed = 0f; parcels.Clear(); sparks.Clear(); Alive = false; ClearEffects(); ClearFires(); ClearPlumes();
        }

        /// <summary>Let time pass. 0 while the game is paused. Below 10 pictures a second the blast slows down rather than jump.</summary>
        public void Step(float seconds, V3 camera)
        {
            seconds = MathF.Min(seconds, 0.1f); eye = camera; owed += seconds; now += seconds; LampCount = 0; Blasts = CloudsInUse = 0; parcels.Look(now); sparks.Look(now); StepCrowd(seconds);
            for (int i = 0; i < live.Length; i++)
            {
                ref var l = ref live[i]; if (l.Id == 0) continue; l.Age += seconds; Blasts++;
                if (l.Open) Jets(ref l, i, seconds); else if (l.Pops > 0 && l.Blast.Contact != Contact.Inside) CookOff(ref l);
                Light(l, i); if (!l.Open && l.Age > Lasts(l)) l.Id = 0;
            }
            ShareLight(); bool any = false;
            for (int i = 0; i < clouds.Length; i++)
            {
                ref var c = ref clouds[i]; if (!c.Used) continue; ref var d = ref c.Data; d.Origin.W += seconds; c.Late += seconds; c.Spent += seconds; c.Calm += seconds;
                if (c.Spent > c.Life) { c.Used = false; d.Place.W = 0f; continue; }
                any = true; if (HasGrid(i)) CloudsInUse++; d.Floor.W *= MathF.Exp(-seconds / (1.5f + c.Size * 0.22f)); d.Look.X += (c.Size - d.Look.X) * (1f - MathF.Exp(-6f * seconds));
            }
            StepEffects(seconds); StepFires(seconds); StepPlumes(seconds); Alive = any || Blasts > 0 || EffectsAlive || FiresKnown > 0 || PlumesKnown > 0; if (!Alive && waitingCount == 0) owed = 0f; // no picture is taken in quiet times, and the next blast must not catch up on them
        }

        /// <summary>
        /// Write clouds, births, lamps, pressure waves, marks, fires, plumes and the waves of the sea, and Step, March and Count of the frame data. The game side fills the rest
        /// of the frame data before or after, so nothing of it may be read here. Step.x is longer than 0.1 s if pictures were left out: shaders then take several steps.
        /// </summary>
        public void Fill(Picture p)
        {
            ref var f = ref p.Frame; int n = 0, scratch = 0;
            for (int i = 0; i < clouds.Length; i++)
            {
                ref var c = ref clouds[i]; p.Clouds[i] = c.Data; p.Clouds[i].Build = new F4(-1f, limits.RaySteps, 0f, c.Late); if (!c.Used) continue;
                p.Clouds[i].Look.Z = MathF.Min(1f, (c.Life - c.Spent) / 1.5f); if (!HasGrid(i)) continue;
                // Who gets a grid first: the new, then by size on screen times time waited. Whoever has waited too little to have moved by a pixel or so keeps the old one.
                float far = MathF.Max((c.Data.Origin.Xyz - eye).Length, 1f); if (c.Built && c.Calm > 1.5f && c.Late < MathF.Min(far * 0.0006f, 0.1f)) continue;
                order[n] = i; key[n++] = -(c.Built ? c.Size / far * (c.Late + 0.001f) * (c.Calm < 1f ? 4f : 1f) : 1e6f + c.Size / far);
            }
            Array.Sort(key, order, 0, n);
            for (int k = 0; k < n; k++)
            {
                ref var c = ref clouds[order[k]]; int cells = Cells(c.Side); if (scratch + cells > limits.CellsPerPicture) continue;
                p.Clouds[order[k]].Build = new F4(scratch, limits.RaySteps, 0f, 0f); scratch += cells; c.Late = 0f; c.Built = true;
            }
            int shown = 0; for (int i = 0; i < limits.Clouds; i++) if (clouds[i].Used && clouds[i].Built) { order[shown] = i; key[shown++] = -(clouds[i].Data.Origin.Xyz - eye).Length; } // until its first turn the grid still holds what was there before
            Array.Sort(key, order, 0, shown); for (int k = 0; k < shown; k++) p.Clouds[k].Build.Z = order[k]; // far to near
            p.CloudCount = limits.Clouds; p.LampCount = LampCount; Array.Copy(Lamps, p.Lamps, LampCount); FillEffects(p); FillFires(p); FillPlumes(p);
            Array.Copy(waiting, p.Emitters, waitingCount); p.EmitterCount = waitingCount; p.ParcelBirths = parcels.Births; p.SparkBirths = sparks.Births; waitingCount = parcels.Births = sparks.Births = 0;
            bool leapt = MathF.Abs(tide.Now.Z - lastTide.Z) > 1f || MathF.Abs(tide.Now.X - lastTide.X) + MathF.Abs(tide.Now.Y - lastTide.Y) > 5f; // the game sometimes starts its waves anew
            p.Tide = tide; p.Shape = shape; if (!leapt) p.Tide.Old = new F4(lastTide.Xyz, tide.Old.W); else p.Tide.Old = new F4(tide.Now.Xyz, tide.Old.W); if (owed > 0f) lastTide = tide.Now;
            f.Step = new F4(owed, limits.Parcels, limits.Sparks, limits.CellsPerPicture); if (owed > 0f) picture = picture + 1 & 63; owed = 0f; // the grain of the view rays moves with this number, so it rests in a pause
            f.March = new F4(limits.RaySteps, limits.Divide, picture, shown); f.Count = new F4(p.LampCount, p.FrontCount, p.MarkCount, p.EmitterCount);
        }

        /// <summary>Scratch cells of a grid: itself, and one half as fine into which large lumps are painted.</summary>
        private static int Cells(int side) => side * side * side * 9 / 8;

        // ---- clouds and anchors ----

        private int Find(int id) { if (id != 0) for (int i = 0; i < live.Length; i++) if (live[i].Id == id) return i; return -1; }
        private bool HasGrid(int cloud) => cloud < limits.Clouds;
        private V3 Local(int cloud, V3 at) => at - clouds[cloud].Data.Origin.Xyz;
        private float Roll() { dice = dice * 747796405u + 2891336453u; uint w = (dice >> (int)(dice >> 28) + 4 ^ dice) * 277803737u; return ((w >> 22 ^ w) & 0xffffff) / 16777216f; }

        /// <summary>A cloud for this blast: one that is there already, a free one, a smaller one, that of a cloud worth less, or else an anchor.</summary>
        private int Take(in Blast b)
        {
            float far = MathF.Max((b.At - eye).Length, 1f), seen = b.Size / far; if (b.Size < 1.5f || seen < 0.0025f) return Anchor(b);
            int joined = -1; float nearest = 1f; // an old cloud has risen away, so a new blast joins it only when there is nothing better
            for (int i = 0; i < limits.Clouds; i++)
            {
                ref var c = ref clouds[i]; if (!c.Used || b.Size > c.Size * 1.3f) continue; float d = (b.At - c.Data.Origin.Xyz).Length / (0.7f * MathF.Max(b.Size, c.Size));
                if (d < nearest) { nearest = d; joined = i; }
            }
            if (joined >= 0 && clouds[joined].Calm < 2f) return Join(joined, b);
            int first = b.Size > 12f && seen > 0.03f ? 0 : b.Size > 5f && seen > 0.012f ? limits.Large : limits.Large + limits.Middle;
            for (int i = first; i < limits.Clouds; i++) if (!clouds[i].Used) return Start(i, b);
            if (joined >= 0) return Join(joined, b);
            int poor = -1; float least = seen * 4f; // fire counts for more than old smoke
            for (int i = first; i < limits.Clouds; i++)
            {
                ref var c = ref clouds[i]; float w = c.Size / MathF.Max((c.Data.Origin.Xyz - eye).Length, 1f) * (1f - c.Spent / c.Life) * (1f + 3f * MathF.Exp(-c.Calm));
                if (w < least) { least = w; poor = i; }
            }
            Dropped++; if (poor < 0) return Anchor(b);
            for (int i = 0; i < live.Length; i++) if (live[i].Id != 0 && live[i].Cloud == poor) { live[i].Cloud = Anchor(live[i].Blast); live[i].Open = false; }
            return Start(poor, b);
        }

        private int Join(int cloud, in Blast b)
        {
            ref var c = ref clouds[cloud]; c.Calm = 0f; c.Size = MathF.Max(c.Size, b.Size); c.Data.Tint.W = MathF.Max(c.Data.Tint.W, Local(cloud, b.At).Length + b.Size * 9f); return cloud;
        }

        private int Start(int slot, in Blast b)
        {
            ref var c = ref clouds[slot]; stamp = stamp % 65535 + 1; c.Used = true; c.Built = false; c.Spent = c.Late = c.Calm = 0f; c.Life = 1f; c.Size = b.Size; // Emit makes it live longer
            float below = MathF.Min(b.OverSea, b.OverLand); bool sea = b.OverSea < b.OverLand;
            c.Data = new Cloud { Origin = new F4(b.At, 0f), Place = new F4(c.X, c.Y, c.Z, c.Side), Look = new F4(b.Size, stamp, 1f, (b.Seed * 0x9E3779B1u >> 22) / 1024f), Tint = Dust(b.Matter, b.Size * 9f), Floor = new F4(1f, -MathF.Min(below, 1e5f), below < 1e5f ? sea ? 1f : 2f : 0f, 0f) };
            return slot;
        }

        /// <summary>A slot without a grid, see the top of this file.</summary>
        private int Anchor(in Blast b)
        {
            float below = MathF.Min(b.OverSea, b.OverLand), kind = below < 1e5f ? b.OverSea < b.OverLand ? 1f : 2f : 0f; int free = -1, ending = limits.Clouds;
            for (int i = limits.Clouds; i < clouds.Length; i++)
            {
                ref var c = ref clouds[i]; if (!c.Used) { if (free < 0) free = i; continue; } if (c.Life - c.Spent < clouds[ending].Life - clouds[ending].Spent) ending = i;
                if (c.Data.Floor.Z == kind && (kind == 0f || kind == 1f && Wavy || MathF.Abs(c.Data.Origin.Y + c.Data.Floor.Y - (b.At.Y - below)) < 1f) && (c.Data.Origin.Xyz - b.At).Length < 1000f) return i;
            }
            return Start(free >= 0 ? free : ending, b);
        }

        private static F4 Dust(Matter m, float reach) => m switch
        {
            Matter.Wood => new F4(0.30f, 0.21f, 0.12f, reach), Matter.Stone => new F4(0.42f, 0.40f, 0.36f, reach), Matter.Glass => new F4(0.55f, 0.57f, 0.58f, reach), Matter.Rubber => new F4(0.06f, 0.06f, 0.06f, reach),
            Matter.Earth => new F4(0.20f, 0.13f, 0.075f, reach), Matter.Sand => new F4(0.50f, 0.38f, 0.23f, reach), _ => new F4(0.26f, 0.24f, 0.22f, reach)
        };

        // ---- how a blast looks ----

        /// <summary>Radius of the ball of gas when it has swollen, in sizes of the blast.</summary>
        private static float Swells(Cause c) => c switch { Cause.Flak => 0.75f, Cause.Fuel => 1.1f, _ => 0.95f };

        private void Fireball(in Live l)
        {
            var b = l.Blast; if (b.Medium != Medium.Deep) Burst(l.Cloud, b, b.At, b.Size, b.Seed, Stays(l.Crowd)); // what a deep blast shows is water
        }

        /// <summary>
        /// A ball of gas that swells as one: speed grows with the distance from the middle and all brake together, so the lumps keep
        /// their order, and each swells by the same factor as the ball, so they go on overlapping. Parcels.hlsl does its half of this.
        /// </summary>
        private void Burst(int cloud, in Blast b, V3 at, float s, uint seed, float stay)
        {
            if (!HasGrid(cloud)) return; bool wet = b.Medium == Medium.Sea, half = b.Normal.Length > 0.5f || wet;
            float wide = Swells(b.Cause), heat = b.Cause switch { Cause.Flak => 1.1f, Cause.Fuel => 1.25f, Cause.Magazine => 1.6f, _ => 1.4f }, soot = b.Cause switch { Cause.Fuel => 110f, Cause.Magazine => 95f, _ => 75f };
            int n = (int)(MathF.Min(40f + 15f * s * s, 5200f) * fine); if (n < 8) n = 8; float r = s * 0.22f, brake = 22f / MathF.Sqrt(s), lump = 2.6f * r / MathF.Pow(half ? n * 2f : n, 1f / 3f), last = b.Cause == Cause.Fuel ? 1.35f : b.Cause == Cause.Flak ? 0.7f : 1f; if (wet) last *= 0.8f; last *= stay;
            Emit(cloud, Kind.Smoke, Shape.Ball, n, new F4(Local(cloud, at), r), new F4(b.Normal.Unit(V3.Up), half ? 1f : 2f), new F4(0f, (s * wide - r) * brake, s * 0.12f, 0.02f), new F4(b.Carry, brake),
                new F4(lump * 0.75f, lump * 1.5f, (3f + s * 0.42f) * last, (5f + s * 0.95f) * last), new F4(wet ? heat * 0.95f : heat, (wet ? 0.35f : 1f) * soot * s * s / n, wet ? 0.42f : 0f, b.Medium == Medium.Ground ? 0.45f : 0f), seed);
            float stays = half && !wet ? MathF.Max(0f, 1f - b.Carry.Length / 8f) : 0f; // where it struck smoulders on, and that makes the stem below the cap. Whoever waits for its birth cannot move, so not on a fast ship
            if (stays > 0.1f && s > 3f)
            {
                int d = (int)(n * 0.22f * stays); float lasts = (3f + 0.3f * s) * stay; Emit(cloud, Kind.Smoke, Shape.Ball, d, new F4(Local(cloud, at), s * 0.28f), new F4(b.Normal.Unit(V3.Up), 0.25f), new F4(s * 0.15f, s * 0.9f, s * 0.12f, lasts), new F4(b.Carry, 1.5f),
                    new F4(s * 0.10f, s * 0.20f, (2.5f + s * 0.3f) * stay, (4f + s * 0.6f) * stay), new F4(0.42f, 26f * s * s / MathF.Max(d, 1), 0f, b.Medium == Medium.Ground ? 0.35f : 0f), seed + 9u);
            }
            if (b.Medium == Medium.Ground)
            {
                int d = (int)(n * 0.30f); Emit(cloud, Kind.Smoke, Shape.Ring, d, new F4(Local(cloud, at), s * 0.35f), new F4(V3.Up, 1f), new F4(s * 0.8f, s * 3.4f, s * 0.3f, 0.12f), new F4(b.Carry, 2.6f),
                    new F4(s * 0.07f, s * 0.15f, (5f + s * 0.5f) * stay, (8f + s * 1.1f) * stay), new F4(0f, 16f * s * s / MathF.Max(d, 1), 0f, 0.9f), seed + 3u);
            }
            clouds[cloud].Data.Floor.W = MathF.Max(clouds[cloud].Data.Floor.W, (wet ? 0.3f : 1f) * s / clouds[cloud].Size); // the sea takes most of the heat
            clouds[cloud].Calm = 0f;
        }

        /// <summary>More of the magazine or the fuel goes up a little later, beside the first.</summary>
        private void CookOff(ref Live l)
        {
            if (l.Age < l.NextPop) return; l.Pops--; l.NextPop = l.Age + 0.08f + 0.35f * Roll(); float s = l.Blast.Size * (0.25f + 0.25f * Roll());
            var way = new V3(Roll() - 0.5f, Roll() * 0.8f - 0.1f, Roll() - 0.5f).Unit(V3.Up); l.Push = 1f; Burst(l.Cloud, l.Blast, l.Blast.At + way * (l.Blast.Size * (0.4f + 0.4f * Roll())) + l.Blast.Normal * s, s, l.Blast.Seed + (uint)l.Pops * 77u + 5u, Stays(l.Crowd));
        }

        private static float Lasts(in Live l) => 0.8f + l.Blast.Size * 0.11f;
        private static float Fades(float x) => MathF.Exp(-x * x); // the glow of a fire: steady at first, then soon gone
        private float FireLasts(in Live l) => 0.30f + 0.055f * l.Blast.Size;
        /// <summary>How hard the fire pushes out of the hull now: a first shove that dies down, beats, and second explosions.</summary>
        private float Shove(in Live l) { float u = l.Vented, t = u * (16f / MathF.Sqrt(l.Blast.Size + 2f)) + (l.Blast.Seed & 63); return MathF.Min((MathF.Exp(-1.9f * u / FireLasts(l)) + l.Push) * (0.70f + 0.20f * MathF.Sin(t * 2.1f) + 0.14f * MathF.Sin(t * 5.3f)), 1.15f); }

        /// <summary>The part of an opening that the fire fills, m2. It rushes through what tore open just now, much less through old gaps, and never fills a whole missing deck: a jet stays a jet.</summary>
        private static float Throat(in Vent o, float s) => MathF.Min(MathF.Max(MathF.Min(MathF.Max(o.Fresh, 0f), o.Area), o.Area * 0.2f), 0.12f * s * s + 0.5f);

        private void Jets(ref Live l, int index, float seconds)
        {
            var b = l.Blast; float s = b.Size, fire = FireLasts(l), tail = (5f + 0.9f * s) * Stays(l.Crowd); l.Vented += seconds; float u = l.Vented, left = 1f - u / (fire + tail); if (left <= 0f || !HasGrid(l.Cloud)) { l.Open = false; return; }
            if (l.Pops > 0 && u > l.NextPop) { l.Pops--; l.NextPop = u + 0.15f + 0.5f * Roll(); l.Push = 0.6f + 0.4f * Roll(); } l.Push *= MathF.Exp(-seconds / 0.16f);
            float all = 0.5f; for (int v = 0; v < l.Vents; v++) all += Throat(vents[index * Limits.MostVents + v], s);
            float shove = Shove(l), tight = Math.Clamp(MathF.Sqrt(0.4f * s * s / all), 0.6f, 1.5f), smoulder = MathF.Pow(left, 1.4f) * (0.75f + 0.25f * MathF.Sin(u * 3.1f + b.Seed % 7)); const float brake = 3.6f; // a small opening makes a long tongue
            clouds[l.Cloud].Calm = MathF.Min(clouds[l.Cloud].Calm, 0.5f);
            for (int v = 0; v < l.Vents; v++)
            {
                var o = vents[index * Limits.MostVents + v]; float share = Throat(o, s) / all; if (share < 0.04f) continue; /* a ball of its own at a hole of 1 m2 looks odd */ float torn = Math.Clamp(1.5f * o.Fresh / Throat(o, s), 0f, 1f), wide = MathF.Max(MathF.Sqrt(Throat(o, s) / MathF.PI), 0.4f);
                float push = (0.45f + 0.55f * torn) / MathF.Sqrt(1f + o.Distance / (2.5f * s)), range = s * 2.9f * tight * push; var at = Local(l.Cloud, l.Pose.Point(o.At)); var way = l.Pose.Turn(o.Normal); uint seed = b.Seed + (uint)(u * 4000f) * 8u + (uint)v;
                float many = 11f * s * s, some = 7f * s * s; int n = (int)(many * fine * share * shove * seconds / fire * 1.6f + Roll());
                if (shove > 0.03f) Emit(l.Cloud, Kind.Smoke, Shape.Ball, n, new F4(at, wide * 0.8f), new F4(way, 0.012f), new F4(range * brake * (0.10f + 0.25f * shove), range * brake * (0.25f + 0.75f * shove), s * 0.15f, seconds), new F4(l.Speed, brake),
                    new F4(wide * 0.45f, wide * 0.8f, 3f + s * 0.25f, 4.5f + s * 0.55f), new F4((0.75f + (b.Cause == Cause.Magazine ? 0.65f : 0.6f) * torn) * MathF.Min(1f, 0.55f + shove), 45f * s * s / (many * fine), 0f, 0f), seed);
                n = (int)(some * fine * share * smoulder * seconds / tail * 2.4f + Roll()); // sooty smoke wells out behind it, much slower
                Emit(l.Cloud, Kind.Smoke, Shape.Ball, n, new F4(at, wide * 0.8f), new F4(way, 0.05f), new F4(range * 0.08f * brake, range * brake * (0.12f + 0.25f * smoulder), 1f, seconds), new F4(l.Speed, brake),
                    new F4(wide * 0.5f, wide * 0.9f, 3.5f + s * 0.25f, 5f + s * 0.5f), new F4(0.5f * smoulder, 34f * s * s / (some * fine), 0f, 0f), seed + 0x10000u);
            }
        }

        /// <summary>A white flash, then the light of the fire until that is dark itself. From within a hull it comes out of the two largest openings.</summary>
        private void Light(in Live l, int index)
        {
            var b = l.Blast; float s = b.Size, flash = 9f * Bright(s) * MathF.Exp(-l.Age / (0.035f + s * 0.004f)); bool deep = b.Medium == Medium.Deep;
            if (b.Contact != Contact.Inside)
            {
                float glow = deep ? 0f : 2.2f * Fades(l.Age / (0.3f + s * 0.085f)) * Ease(1f - l.Age / Lasts(l), 0.3f) * (0.85f + 0.15f * MathF.Sin(l.Age * 23f + (b.Seed & 7)));
                Shine(b.At + b.Normal + new V3(0f, 1.2f * MathF.Sqrt(s) * l.Age, 0f) /* it climbs with the fire */, flash, glow, s * 6f, s * 0.3f, deep); return;
            }
            if (!l.Open) { Shine(b.At + b.Normal, flash * 0.6f, 0f, s * 0.8f + 2f, 0f, deep); return; } // these lights throw no shadow, so while it is shut in it must not reach the sea and the decks around
            int one = 0, two = -1; float most = 0f, next = 0f, fire = 3f * MathF.Max(Shove(l), Fades(l.Vented / (0.45f + s * 0.075f)));
            for (int v = 0; v < l.Vents; v++) { float t = Throat(vents[index * Limits.MostVents + v], s); if (t > most) { two = one; next = most; one = v; most = t; } else if (t > next) { two = v; next = t; } }
            float share = next / (most + next); if (share < 0.2f) share = 0f;
            for (int k = 0; k < (share > 0f ? 2 : 1); k++) { var o = vents[index * Limits.MostVents + (k == 0 ? one : two)]; Shine(l.Pose.Point(o.At) + l.Pose.Turn(o.Normal) * (1f + s * 0.25f), 0f, fire * (k == 0 ? 1f - share * 0.5f : 0.5f + share * 0.5f), s * 6f, s * 0.3f, deep); }
        }

        /// <summary>Keeps the brightest lamps, in order.</summary>
        private void Shine(V3 at, float flash, float glow, float reach, float seen, bool deep, bool lasting = false)
        {
            float all = flash + glow; if (all < 0.05f) return; var lamp = new Lamp { At = new F4(at, reach), Light = deep ? new F4(all * 0.35f, all * 0.8f, all * 0.7f, 0f) /* through water */ : new F4(all, flash * 0.78f + glow * 0.42f, flash * 0.52f + glow * 0.12f, seen) };
            float w = lamp.Light.X * lamp.At.W / ((lamp.At.Xyz - eye).Length + lamp.At.W); int i = LampCount; if (i == limits.Lamps && w <= shine[i - 1]) return; if (i < limits.Lamps) LampCount++; else i--;
            for (; i > 0 && shine[i - 1] < w; i--) { shine[i] = shine[i - 1]; Lamps[i] = Lamps[i - 1]; Lasting[i] = Lasting[i - 1]; } shine[i] = w; Lamps[i] = lamp; Lasting[i] = lasting;
        }

        /// <summary>
        /// Births in the next picture. Carry.w of the shapes Ball and Ring: brake in 1/s, 0 for the usual. The fuller the ring, the fewer
        /// are born, and lumps of smoke get larger and heavier for it. When all emitters are taken, the least important has to go.
        /// </summary>
        private void Emit(int cloud, Kind kind, Shape shape, int count, F4 at, F4 way, F4 speed, F4 carry, F4 body, F4 stuff, uint seed)
        {
            if (count < 1 || kind == Kind.Smoke && !HasGrid(cloud)) return;
            bool spark = kind >= Kind.Ember; var ring = spark ? sparks : parcels; ref var c = ref clouds[cloud]; int n = ring.Allow(count); if (shape == Shape.Trail) n -= n % 24;
            float mine = (kind == Kind.Smoke ? 4f : 1f) * MathF.Sqrt(count) * c.Size / MathF.Max((c.Data.Origin.Xyz + at.Xyz - eye).Length, 1f); int slot = waitingCount;
            if (n > 0 && slot >= waiting.Length) { Dropped++; slot = 0; for (int i = 1; i < waiting.Length; i++) if (weight[i] < weight[slot]) slot = i; if (weight[slot] >= mine) return; }
            else if (n > 0) waitingCount++; else { Dropped++; return; }
            if (n < count && kind == Kind.Smoke) { float q = (float)count / n, k = MathF.Min(MathF.Pow(q, 1f / 3f), 1.7f); stuff.Y *= q; body.X *= k; body.Y *= k; }
            weight[slot] = mine; waiting[slot] = new Emitter { At = at, Way = way, Speed = speed, Carry = carry, Body = body, Stuff = stuff, First = (uint)ring.Next, Count = (uint)n, Start = (uint)ring.Births, Kind = kind, Cloud = (uint)cloud, Stamp = (uint)c.Data.Look.Y, Seed = seed, Shape = shape };
            float last = MathF.Max(speed.W, 0f) + body.W; ring.Add(n, now, now + last + 0.1); c.Life = MathF.Max(c.Life, c.Spent + last + 0.1f);
        }

        /// <summary>
        /// The slots of a ring on the GPU, handed out in turn. The CPU cannot see what died there, but it knows when it handed out each
        /// part and when the last of it is gone. A part counts by what is left of its life: old smoke may be overwritten (Paint lets
        /// it fade before that), so a long fight never leaves a new blast without any.
        /// </summary>
        private sealed class Ring
        {
            private struct Part { public double Born, Gone; public int Count; }
            private readonly Part[] parts = new Part[128]; private int first, used; private readonly int size; private float held; private int fresh;
            public int Next, Births;
            public Ring(int size) { this.size = size; }
            public void Clear() { first = used = Births = fresh = 0; held = 0f; }
            /// <summary>All of it while less than half is held, then ever fewer. What is younger than a second is never overwritten.</summary>
            public int Allow(int count) { float room = MathF.Max(0f, 1f - held / size); return Math.Min((int)MathF.Ceiling(count * MathF.Min(1f, room * 2f)), Math.Min(size / 4, (size - fresh) / 2)); }
            public void Add(int count, double now, double gone)
            {
                ref var p = ref parts[(first + Math.Max(used - 1, 0)) % parts.Length];
                if (used == 0 || now - p.Born > 0.2 && used < parts.Length) { used++; p = ref parts[(first + used - 1) % parts.Length]; p = new Part { Born = now }; }
                p.Count += count; p.Gone = Math.Max(p.Gone, gone); Next = (Next + count) % size; Births += count; held += count; fresh += count;
            }
            public void Look(double now)
            {
                while (used > 0 && parts[first].Gone < now) { first = (first + 1) % parts.Length; used--; } held = 0f; fresh = 0;
                for (int i = 0; i < used; i++) { ref var p = ref parts[(first + i) % parts.Length]; held += p.Count * (float)Math.Max(0.0, (p.Gone - now) / (p.Gone - p.Born)); if (now - p.Born < 1.2) fresh += p.Count; }
            }
        }
    }
}
