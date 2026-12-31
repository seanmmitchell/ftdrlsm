using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>What leaves one opening: a nozzle, a funnel, a hole, the tips of a fire.</summary>
    public struct Smoke
    {
        /// <summary>Radius at the opening in metres. How much light a metre of it swallows there (1: thick smoke). Seconds until it is gone.</summary>
        public float Wide, Thick, Life;
        /// <summary>Metres per second by which it widens at first, by which it climbs at first, and how fast the air stops it, per second.</summary>
        public float Grow, Rise, Brake;
        /// <summary>1: it still glows as it leaves. How fast that fades, per second. Height below which it cannot go, or very low.</summary>
        public float Heat, Cool, Floor;
        /// <summary>Linear colour in daylight. Soot is about 0.05, steam 0.8.</summary>
        public V3 Colour;

        private static readonly V3 Chalk = new V3(0.60f, 0.585f, 0.56f), Soot = new V3(0.066f, 0.060f, 0.055f);
        /// <summary>A solid rocket motor: dense, pale, and it hangs for long. wide: radius of the nozzle's plume.</summary>
        public static Smoke Rocket(float wide, float life) => new Smoke { Wide = wide, Thick = 1.5f / wide, Life = life, Grow = 0.45f + 0.9f * wide, Rise = 0.35f, Brake = 2.2f, Heat = 1.1f, Cool = 18f, Floor = -1e6f, Colour = Chalk };
        /// <summary>The tips of a fire that stands so many metres high.</summary>
        public static Smoke Fire(float tall, float wide) => new Smoke { Wide = wide, Thick = 1.0f / MathF.Sqrt(wide), Life = 6f + 0.55f * tall, Grow = 0.45f + 0.09f * tall, Rise = 2.6f + 0.45f * tall, Brake = 1.1f, Heat = 0.85f, Cool = 3.5f, Floor = -1e6f, Colour = Soot };
        /// <summary>An engine, a chimney or a steam vent. thick: how much light the smoke swallows over one radius at the opening. colour: see Colour.</summary>
        public static Smoke Funnel(float wide, float thick, float life, V3 colour) => new Smoke { Wide = wide, Thick = thick / wide, Life = life, Grow = 0.30f + 0.35f * wide, Rise = 1.3f, Brake = 1.6f, Heat = 0f, Floor = -1e6f, Colour = colour };
    }

    /// <summary>
    /// Smoke that keeps coming out of one place and hangs in the air behind it. Every plume is a chain of knots. The first is at the opening,
    /// and whenever the smoke has got far enough from it, it is let go and a new one takes its place. Knots drift, climb and widen, and
    /// between two of them the shader fills a tube, so there is no gap however fast the source flies. All knots come from one store.
    /// </summary>
    public sealed partial class Stage
    {
        private struct Knot { public V3 At, Speed, Root, Drift; public float Age, Wide, Amount, Stir, Swell; /* what a blast left: how fast it thins out, and widens in m/s */ public int Older; public bool Blown; }
        private struct Plume { public int Key, Head, Tied; public bool Open, Told; public Smoke Is; public V3 At, Gas, Root, Wander; public float Grain, Turn; }

        private readonly Plume[] plumes = new Plume[Limits.MostPlumes]; private readonly int[] open = new int[Limits.MostPlumes]; /* key of each plume that is still fed, 0 for all others */ private readonly F4[] bounds = new F4[Limits.MostPlumes]; private readonly Knot[] knots; private int freeKnot, usedKnots, plumeAt;
        public int PlumesKnown { get; private set; } public int KnotsUsed => usedKnots;

        private void MakeKnots() { for (int i = 0; i < knots.Length; i++) knots[i].Older = i + 1 < knots.Length ? i + 1 : -1; freeKnot = 0; usedKnots = 0; }

        /// <summary>
        /// This source smokes now. Say it once per frame, before Step, for as long as it does. key: any number but 0 that belongs to the source alone.
        /// gas: velocity of the smoke in the world as it comes out, after the first rush.
        /// </summary>
        public void Puff(int key, V3 at, V3 gas, in Smoke smoke)
        {
            if (!at.Finite || !gas.Finite || !(smoke.Wide > 0.01f && smoke.Wide < 50f && smoke.Thick > 0f && smoke.Life > 0.05f && smoke.Life < 120f) || !(smoke.Grow >= 0f && smoke.Brake >= 0f) || !(MathF.Abs(smoke.Rise) < 100f)) return;
            if (key == 0) return; int p = open.Length - 1; while (p >= 0 && open[p] != key) p--;
            if (p < 0)
            {
                int free = 0; while (free < plumes.Length && plumes[free].Head >= 0) free++; if (free == plumes.Length || usedKnots + 2 > knots.Length) { Dropped++; return; } p = free; open[p] = key; ref var n = ref plumes[p]; n = new Plume { Key = key, Head = -1, Open = true, Is = smoke, At = at, Root = new V3(Roll(), Roll(), Roll()) * 400f, Turn = Roll() * 6f };
                n.Grain = 0.24f / (smoke.Wide * 0.9f + smoke.Grow * 1.6f); Tie(ref n, at, gas); Tie(ref n, at, gas);
            }
            ref var o = ref plumes[p]; o.At = at; o.Gas = gas; o.Is = smoke; o.Told = true; Alive = true;
        }

        private bool Tie(ref Plume p, V3 at, V3 gas)
        {
            int k = freeKnot; if (k < 0) return false; freeKnot = knots[k].Older; usedKnots++; p.Tied++;
            // Neighbours drift alike, or the plume tears. So the way they drift wanders.
            p.Wander = p.Wander * 0.88f + new V3(Roll() - 0.5f, (Roll() - 0.5f) * 0.4f, Roll() - 0.5f) * (0.42f + 0.15f * MathF.Sqrt(p.Is.Wide)); p.Turn += 0.9f + Roll();
            knots[k] = new Knot { At = at, Speed = gas, Root = p.Root, Drift = p.Wander, Wide = p.Is.Wide, Amount = (1f + 0.35f * MathF.Sin(p.Turn)) * MathF.Min(1f, (p.Tied - 1) * 0.22f), /* it begins thin, not with a flat end */ Older = p.Head }; p.Head = k; return true;
        }

        private void Untie(int k) { knots[k].Older = freeKnot; freeKnot = k; usedKnots--; }

        private void StepPlumes(float seconds)
        {
            if (seconds > 0f) BlowPlumes(); PlumesKnown = 0; float crowd = usedKnots / (float)knots.Length, apart = 1f + 6f * MathF.Max(0f, crowd - 0.6f); if (++plumeAt >= plumes.Length) plumeAt = 0; // when the store runs low, knots are tied further apart
            for (int i = 0; i < plumes.Length; i++)
            {
                ref var p = ref plumes[(i + plumeAt) % plumes.Length]; if (p.Head < 0) continue; PlumesKnown++;
                if (seconds > 0f && p.Open)
                {
                    ref var head = ref knots[p.Head]; var moved = p.At - head.At;
                    if (!p.Told || moved.Length > 30f + 1200f * seconds) { p.Open = false; open[(i + plumeAt) % plumes.Length] = 0; float left = 0f; for (int k = p.Head; k >= 0 && left < 1f; k = knots[k].Older, left += 0.28f) knots[k].Amount *= left; } // it stopped, or it is somewhere else all at once. The end thins out
                    else
                    {
                        head.At = p.At; head.Speed = p.Gas; head.Wide = p.Is.Wide; head.Age = 0f; p.Root += moved - (p.Gas * 0.2f + (Wind + new V3(0f, p.Is.Rise, 0f)) * 0.8f) * seconds; /* by how fast it goes once the air has braked it, or the lumps are pressed flat there and show as stripes */ head.Root = p.Root;
                        if (head.Older < 0) { Tie(ref p, p.At, p.Gas); Drift(ref p, seconds); p.Told = false; continue; } // it hardly moved, and what came before has gone
                        var gap = p.At - knots[head.Older].At; float far = gap.Length, rush = (moved * (1f / seconds) - p.Gas).Length; if (far > MathF.Max(p.Is.Wide * 0.9f, rush * 0.10f) * apart) Tie(ref p, p.At, p.Gas);
                    }
                    p.Told = false;
                }
                Drift(ref p, seconds);
            }
        }

        // ---- blasts ----

        /// <summary>
        /// What blasts do to smoke that hangs near by. The ball of gas takes up room, so what was there goes outwards by just as much. Behind
        /// the pressure wave the air rushes out and takes smoke along until it is braked. And all of it is stirred: it widens and thins out
        /// within a second or so, and what hung in the middle is as good as gone. The knot at an opening that still smokes stays where it is.
        /// </summary>
        private void BlowPlumes()
        {
            bool known = false; // the bounds, which nobody needs while nothing explodes
            for (int i = 0; i < live.Length; i++)
            {
                ref var l = ref live[i]; float s = l.Shown, age = l.Age - l.From, brake = 22f / MathF.Sqrt(MathF.Max(s, 0.1f)); if (l.Id == 0 || s < 1.5f || l.Blast.Medium == Medium.Deep || age * brake > 4f && age >= 0.15f) continue; // Shown is 0 while it is enclosed. Past 4 the ball has all but stopped
                float ball = s * (0.22f + (Swells(l.Blast.Cause) - 0.22f) * (1f - MathF.Exp(-brake * age))), more = MathF.Max(0f, ball * ball * ball - l.Ball * l.Ball * l.Ball); l.Ball = MathF.Max(l.Ball, ball); // as in Burst
                if (usedKnots == 0) continue; if (!known) { known = true; BoundPlumes(); } var at = l.Blast.At + l.Blast.Carry * ((1f - MathF.Exp(-brake * age)) / brake); /* its gas is braked as it swells */ bool stirs = age < 0.15f; // not only once, because a missile may smoke for a frame or two after its own blast
                for (int n = 0; n < plumes.Length; n++)
                {
                    if (plumes[n].Head < 0 || (bounds[n].Xyz - at).Length > bounds[n].W + s * 3f) continue; if (stirs) Split(n, at, s);
                    for (int k = Loose(plumes[n]); k >= 0; k = knots[k].Older)
                    {
                        ref var o = ref knots[k]; var d = o.At - at; float far2 = V3.Dot(d, d); if (far2 > s * s * 9f) continue; float far = MathF.Sqrt(far2), cube = far2 * far, part = Part(s, o.Wide);
                        if (stirs && far < s * 2f) { float near = Ease(2f - far / s, 1.4f); o.Stir = MathF.Max(o.Stir, (near + 2.5f * Ease(0.55f - far / s, 0.4f)) * part); o.Swell = MathF.Max(o.Swell, near * s * 0.5f * part); o.Blown |= part > 0.3f; }
                        o.At += d.Unit(V3.Up) * ((more < cube * 0.03f ? more / (3f * far2) : MathF.Pow(cube + more, 1f / 3f) - far) * part); // the first is the same for a small step, without the root
                    }
                }
            }
            for (int i = 0; i < waves.Length; i++)
            {
                ref var w = ref waves[i]; if (!w.Used) continue; float from = w.Blew, to = w.Radius, power = Power(w) * 12f * MathF.Sqrt(w.Size * 0.1f); w.Blew = to; if (usedKnots == 0 || power < 0.2f) continue; if (!known) { known = true; BoundPlumes(); } bool half = w.Side.Length > 0.5f;
                for (int n = 0; n < plumes.Length; n++)
                {
                    if (plumes[n].Head < 0) continue; float off = (bounds[n].Xyz - w.At).Length; if (off > to + bounds[n].W || off < from - bounds[n].W) continue;
                    for (int k = Loose(plumes[n]); k >= 0; k = knots[k].Older)
                    {
                        ref var o = ref knots[k]; var d = o.At - w.At; float far2 = V3.Dot(d, d); if (far2 < from * from || far2 >= to * to) continue; var way = d.Unit(V3.Up);
                        o.Speed += way * (half ? power * Math.Clamp(V3.Dot(way, w.Side) * 2f + 0.6f, 0f, 1f) : power);
                    }
                }
            }
        }

        // How much of the smoke around a knot a blast of this size takes hold of. A knot stands for the whole width of its plume, so without this a small blast would cut a wide column in two.
        private static float Part(float size, float wide) { float r = size / MathF.Max(wide, 0.01f); return MathF.Min(1f, r * r); }

        // Centre and radius of what a plume fills, with some room for what blasts of this very step do to it.
        private void BoundPlumes()
        {
            for (int n = 0; n < plumes.Length; n++)
            {
                int k = plumes[n].Head; if (k < 0) continue; var low = knots[k].At; var high = low;
                for (k = knots[k].Older; k >= 0; k = knots[k].Older) { ref var o = ref knots[k].At; low.X = MathF.Min(low.X, o.X); low.Y = MathF.Min(low.Y, o.Y); low.Z = MathF.Min(low.Z, o.Z); high.X = MathF.Max(high.X, o.X); high.Y = MathF.Max(high.Y, o.Y); high.Z = MathF.Max(high.Z, o.Z); }
                bounds[n] = new F4((low + high) * 0.5f, (high - low).Length * 0.5f + 5f);
            }
        }

        // The first knot that a blast can move, or -1. A source that said nothing this time has ended, so nothing holds its knot any more.
        private int Loose(in Plume p) => p.Head >= 0 && p.Open && p.Told ? knots[p.Head].Older : p.Head;

        /// <summary>Behind something fast the knots lie further apart than a blast is wide, and the piece between two of them would go straight through its hole. So there are more of them near it.</summary>
        private void Split(int n, V3 at, float s)
        {
            int k = plumes[n].Head; while (k >= 0 && knots[k].Older >= 0)
            {
                int older = knots[k].Older; var a = knots[k]; var b = knots[older]; var way = b.At - a.At; float len = way.Length; int parts = Math.Min((int)MathF.Ceiling(len / (0.35f * s)), 6);
                if (parts > 1 && Part(s, MathF.Min(a.Wide, b.Wide)) > 0.3f && (a.At + way * Math.Clamp(V3.Dot(at - a.At, way) / (len * len), 0f, 1f) - at).Length < s * 2f)
                    for (int i = 1, last = k; i < parts; i++)
                    {
                        if (usedKnots > knots.Length * 0.8f) return; int m = freeKnot; freeKnot = knots[m].Older; usedKnots++; float t = i / (float)parts, u = 1f - t;
                        knots[m] = new Knot { At = a.At * u + b.At * t, Speed = a.Speed * u + b.Speed * t, Root = a.Root * u + b.Root * t, Drift = a.Drift * u + b.Drift * t, Age = a.Age * u + b.Age * t, Wide = a.Wide * u + b.Wide * t, Amount = a.Amount * u + b.Amount * t, Stir = a.Stir * u + b.Stir * t, Swell = a.Swell * u + b.Swell * t, Blown = a.Blown || b.Blown, Older = older };
                        knots[last].Older = m; last = m;
                    }
                k = older;
            }
        }

        private void Drift(ref Plume p, float seconds)
        {
            var s = p.Is; float stop = 1f - MathF.Exp(-s.Brake * seconds); int newer = -1, k = p.Head;
            while (k >= 0)
            {
                ref var o = ref knots[k]; int older = o.Older; if (p.Open && newer < 0) { newer = k; k = older; continue; } // the first one hangs on the opening
                if (seconds > 0f)
                {
                    o.Age += seconds; float calm = 1f / (1f + 0.22f * o.Age); var air = Wind * (o.Age / (o.Age + 0.8f)) + o.Drift; air.Y += s.Rise * calm; o.Speed += (air - o.Speed) * stop; o.At += o.Speed * seconds; o.Wide += (s.Grow * calm + 0.02f * MathF.Abs(o.Speed.Y)) * seconds;
                    if (o.Stir > 0.01f) { float calms = MathF.Exp(-2f * seconds); o.Amount *= MathF.Exp(-2.2f * o.Stir * seconds); o.Wide += o.Swell * seconds; o.Stir *= calms; o.Swell *= calms; }
                    float least = s.Floor + o.Wide * 0.45f; if (o.At.Y < least) o.At.Y = MathF.Min(least, o.At.Y + (4f + o.Wide) * seconds);
                }
                if (!(o.Age < s.Life)) { while (k >= 0) { int next = knots[k].Older; Untie(k); k = next; } if (newer >= 0) knots[newer].Older = -1; else p.Head = -1; break; }
                // Smoke that has grown much wider than its knots lie apart needs fewer of them. Where a blast went through it takes more of them, or the piece in between would close the hole.
                if (newer >= 0 && older >= 0 && !(p.Open && newer == p.Head)) { var d = knots[newer].At - knots[older].At; float near = o.Wide * (o.Blown && usedKnots < knots.Length * 0.8f ? 0.5f : 1.1f); if (V3.Dot(d, d) < near * near) { knots[newer].Older = older; Untie(k); k = older; continue; } }
                newer = k; k = older;
            }
            if (p.Head >= 0 && !p.Open && knots[p.Head].Older < 0) { Untie(p.Head); p.Head = -1; }
        }

        private void FillPlumes(Picture p)
        {
            int n = 0;
            for (int i = 0; i < plumes.Length; i++)
            {
                ref var m = ref plumes[i]; if (m.Head < 0) continue; int b = m.Head, a = knots[b].Older, before = b; if (a < 0) continue; var cutB = (knots[b].At - knots[a].At).Unit(V3.Up); float thickB = Thick(m, b);
                while (a >= 0 && n < p.Puffs.Length)
                {
                    ref var older = ref knots[a]; ref var newer = ref knots[b]; int last = older.Older; var way = (newer.At - older.At).Unit(cutB); var cutA = last < 0 ? way : Along(a, last, b, before, way); if (V3.Dot(cutA, way) < 0.35f) cutA = way; if (V3.Dot(cutB, way) < 0.35f) cutB = way; float thickA = Thick(m, a);
                    p.Puffs[n++] = new Puff
                    {
                        A = new F4(older.At, older.Wide), B = new F4(newer.At, newer.Wide), CutA = new F4(cutA, thickA), CutB = new F4(cutB, thickB), RootA = new F4(older.Root, older.Age), RootB = new F4(newer.Root, newer.Age),
                        Look = new F4(m.Grain, m.Is.Heat, 0f, m.Is.Cool), Tint = new F4(m.Is.Colour, m.Is.Life)
                    };
                    cutB = cutA; thickB = thickA; before = b; b = a; a = last;
                }
            }
            p.PuffCount = n;
        }

        // Which way the plume runs at knot k. Where it is wide and its knots lie close, one more on either side is asked, or the cuts at two of them would cross inside of it.
        private V3 Along(int k, int older, int newer, int newest, V3 otherwise)
        {
            var d = knots[newer].At - knots[older].At; float wide = knots[k].Wide * 4f; if (V3.Dot(d, d) < wide * wide) { int oldest = knots[older].Older; if (oldest < 0) oldest = older; d += knots[newest].At - knots[oldest].At; int first = knots[oldest].Older; if (first >= 0) d += knots[newest].At - knots[first].At; } return d.Unit(otherwise);
        }

        // It thins out as it widens, a little slower than plain mixing would have it, because real smoke goes on being thick to look at.
        private float Thick(in Plume p, int k) { ref var o = ref knots[k]; float r = p.Is.Wide / MathF.Max(o.Wide, 0.01f), old = Math.Clamp(o.Age / p.Is.Life, 0f, 1f); return p.Is.Thick * o.Amount * r * MathF.Sqrt(MathF.Sqrt(r)) * (1f - old * old); }

        private void ShiftPlumes(V3 by) { for (int i = 0; i < plumes.Length; i++) { ref var p = ref plumes[i]; if (p.Head < 0) continue; p.At += by; p.Is.Floor += by.Y; for (int k = p.Head; k >= 0; k = knots[k].Older) knots[k].At += by; } }
        private void ClearPlumes() { for (int i = 0; i < plumes.Length; i++) { plumes[i] = new Plume { Head = -1 }; open[i] = 0; } MakeKnots(); PlumesKnown = 0; }
    }
}
