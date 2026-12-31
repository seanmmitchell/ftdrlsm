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
        private struct Knot { public V3 At, Speed, Root, Drift; public float Age, Wide, Amount; public int Older; }
        private struct Plume { public int Key, Head, Tied; public bool Open, Told; public Smoke Is; public V3 At, Gas, Root, Wander; public float Grain, Turn; }

        private readonly Plume[] plumes = new Plume[Limits.MostPlumes]; private readonly int[] open = new int[Limits.MostPlumes]; /* key of each plume that is still fed, 0 for all others */ private readonly Knot[] knots; private int freeKnot, usedKnots, plumeAt;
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
            PlumesKnown = 0; float crowd = usedKnots / (float)knots.Length, apart = 1f + 6f * MathF.Max(0f, crowd - 0.6f); if (++plumeAt >= plumes.Length) plumeAt = 0; // when the store runs low, knots are tied further apart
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

        private void Drift(ref Plume p, float seconds)
        {
            var s = p.Is; float stop = 1f - MathF.Exp(-s.Brake * seconds); int newer = -1, k = p.Head;
            while (k >= 0)
            {
                ref var o = ref knots[k]; int older = o.Older; if (p.Open && newer < 0) { newer = k; k = older; continue; } // the first one hangs on the opening
                if (seconds > 0f)
                {
                    o.Age += seconds; float calm = 1f / (1f + 0.22f * o.Age); var air = Wind * (o.Age / (o.Age + 0.8f)) + o.Drift; air.Y += s.Rise * calm; o.Speed += (air - o.Speed) * stop; o.At += o.Speed * seconds; o.Wide += (s.Grow * calm + 0.02f * MathF.Abs(o.Speed.Y)) * seconds;
                    float least = s.Floor + o.Wide * 0.45f; if (o.At.Y < least) o.At.Y = MathF.Min(least, o.At.Y + (4f + o.Wide) * seconds);
                }
                if (!(o.Age < s.Life)) { while (k >= 0) { int next = knots[k].Older; Untie(k); k = next; } if (newer >= 0) knots[newer].Older = -1; else p.Head = -1; break; }
                // Smoke that has grown much wider than its knots lie apart needs fewer of them.
                if (newer >= 0 && older >= 0 && !(p.Open && newer == p.Head)) { var d = knots[newer].At - knots[older].At; float near = o.Wide * 1.1f; if (V3.Dot(d, d) < near * near) { knots[newer].Older = older; Untie(k); k = older; continue; } }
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
