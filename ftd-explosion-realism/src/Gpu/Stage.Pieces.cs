using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>What pieces of killed blocks and the clouds have to do with each other: blasts push pieces, and pieces smoke, splash and raise dust.</summary>
    public sealed partial class Stage
    {
        /// <summary>Blasts younger than this, with their openings turned into world axes. The youngest first if there are too many.</summary>
        public void Blowing(Gusts into, float youngerThan)
        {
            int n = 0; for (int i = 0; i < live.Length; i++)
            {
                ref var l = ref live[i]; if (l.Id == 0 || !(l.Age < youngerThan)) continue; int at = n; if (n == Gusts.Most) { at = 0; for (int k = 1; k < n; k++) if (into.List[k].Age > into.List[at].Age) at = k; if (into.List[at].Age <= l.Age) continue; } else n++;
                // Blast.At stays where the blast began. A craft has moved on since, and the hole with it.
                ref var b = ref l.Blast; into.List[at] = new Gust { At = b.At + (b.Contact == Contact.Free ? default : l.Open ? l.Speed : b.Carry) * l.Age, Carry = l.Open ? l.Speed : b.Carry, Size = b.Size, Age = l.Age, Cause = b.Cause, Medium = b.Medium, Contact = b.Contact, Vents = l.Open ? l.Vents : 0 };
                for (int v = 0; v < into.List[at].Vents; v++) { var o = vents[i * Limits.MostVents + v]; o.At = l.Pose.Point(o.At); o.Normal = l.Pose.Turn(o.Normal); into.Vents[at * Limits.MostVents + v] = o; }
            }
            into.Count = n;
        }

        private readonly bool[] done = new bool[PieceLimits.MostEvents]; private const int Most = Limits.MostEmitters / 4;
        private int puffs, puffsAt = -1; // how many of the births that wait are ours, and since which picture

        /// <summary>Smoke, embers, ash, dust and splashes of pieces. Call before Step. Takes at most a quarter of the emitters of a picture.</summary>
        public void Show(PieceEvent[] events, int count)
        {
            count = Math.Min(count, done.Length); if (count < 1) return; Array.Clear(done, 0, count); if (puffsAt != picture || waitingCount == 0) { puffsAt = picture; puffs = 0; } int from = waitingCount;
            while (puffs + waitingCount - from < Most && waitingCount < waiting.Length - 4) // the largest on the screen first
            {
                int best = -1; float most = 0.0008f; for (int i = 0; i < count; i++) { if (done[i]) continue; ref var e = ref events[i]; float w = Share(e.Size, e.At) * (e.Deed == PieceDeed.Splash ? 3f : e.Deed == PieceDeed.Smoke ? 1f : 1.5f); if (w > most) { most = w; best = i; } }
                if (best < 0) break; done[best] = true; if (events[best].At.Finite && events[best].Speed.Finite) Puff(events[best]);
            }
            if (waitingCount > from) { puffs += waitingCount - from; Alive = true; }
        }

        /// <summary>
        /// Births hang on a cloud, and a ship can burn without any blast. So they hang on slots without a grid, see the top of Stage.cs, and on such as have
        /// nearly black dust: then dust and white together give every grey, from soot to spray. The dust of a real cloud is as pale as the hull it was torn from.
        /// On waves that are known one slot does for all of the sea. Elsewhere the surface below differs from place to place. A few slots are enough for that, and rather one that fits badly than one that is in use.
        /// </summary>
        private int Hook(in PieceEvent e)
        {
            var b = new Blast { At = e.At, Size = 2f, Seed = next, OverSea = e.OverSea, OverLand = e.OverLand, Matter = Matter.Rubber }; float below = MathF.Min(b.OverSea, b.OverLand), kind = below < 1e5f ? b.OverSea < b.OverLand ? 1f : 2f : 0f; int free = -1, ending = limits.Clouds, best = -1, ours = 0; float least = float.MaxValue;
            for (int i = limits.Clouds; i < clouds.Length; i++)
            {
                ref var c = ref clouds[i]; if (!c.Used) { if (free < 0) free = i; continue; } if (c.Life - c.Spent < clouds[ending].Life - clouds[ending].Spent) ending = i; ref var d = ref c.Data; float gap = (d.Origin.Xyz - b.At).Length;
                if (d.Tint.X >= 0.1f) continue; ours++; if (gap > 500f || d.Floor.Z != kind) continue; float off = kind == 0f || kind == 1f && Wavy ? 0f : MathF.Abs(d.Origin.Y + d.Floor.Y - (b.At.Y - below)) / (kind == 1f ? 1f : 2f + gap * 0.1f); if (off < 1f) return i; if (off < least) { least = off; best = i; }
            }
            if (best >= 0 && (free < 0 || ours >= 4)) return best; return Start(free >= 0 ? free : ending, b);
        }

        private void Puff(in PieceEvent e)
        {
            int cloud = Hook(e); uint seed = next++ * 7919u;
            float s = Math.Clamp(e.Size, 0.1f, 4f), many = limits.Amount, fast = e.Speed.Length; var at = Local(cloud, e.At); var up = new F4(0f, 1f, 0f, 2f); var way = e.Speed.Unit(V3.Up);
            switch (e.Deed)
            {
                case PieceDeed.Smoke:
                    float time = Math.Clamp(e.Seconds, 0.02f, 0.25f), gone = fast * time, wide = Math.Clamp(s * 0.38f, 0.10f, 0.9f); if (gone > wide) // along the way it came
                    { int n = Math.Min(10, 1 + (int)(gone / wide * 0.7f)); Emit(cloud, Kind.Wisp, Shape.Ball, n, new F4(at, wide * 0.3f), new F4(way, 0f), new F4(gone / time, gone / time, 0.5f, time), new F4(e.Speed * 0.05f, 0f), new F4(wide * 0.6f, wide * 1.1f, 0.8f, 1.9f), new F4(e.Heat * 0.8f, wide * wide * (0.6f + 0.7f * e.Heat), 0f, 0.55f), seed); }
                    else Emit(cloud, Kind.Wisp, Shape.Ball, 1, new F4(at, s * 0.3f), up, new F4(0.1f, 0.5f, 0.2f, 0.05f), new F4(e.Speed * 0.4f, 0f), new F4(wide * 0.8f, wide * 1.4f, 1.2f, 2.8f), new F4(0.25f + 0.2f * e.Heat, wide * wide * 1.4f, 0f, 0.7f), seed);
                    break;
                case PieceDeed.Embers:
                    Emit(cloud, Kind.Ember, Shape.Ball, (int)MathF.Ceiling((2f + 3f * s) * many), new F4(at, s * 0.45f), up, new F4(0.3f, 2.2f, 0.8f, 0.08f), new F4(e.Speed * 0.7f + V3.Up * 1.2f, 0f), new F4(0.015f, 0.04f, 0.5f, 1.7f), new F4(0.45f + 0.4f * e.Heat, 0f, 0f, 0f), seed); break;
                case PieceDeed.Ash:
                    Emit(cloud, Kind.Grit, Shape.Ball, (int)MathF.Ceiling((3f + 5f * s) * many), new F4(at, s * 0.5f), up, new F4(0.1f, 0.9f, 0.5f, 0.1f), new F4(e.Speed * 0.5f, 0f), new F4(0.012f, 0.030f, 1.2f, 3f), default, seed); break;
                case PieceDeed.Dust:
                    float white = e.Heat > 0f ? 0.06f : e.Matter == Matter.Glass ? 0.6f : e.Matter == Matter.Stone ? 0.38f : 0.2f; Emit(cloud, Kind.Wisp, Shape.Ball, (int)MathF.Ceiling((2f + 2f * s) * MathF.Min(many, 1.5f)), new F4(at, s * 0.4f), up, new F4(0.4f, 2.2f + s, 0.4f, 0.03f), new F4(e.Speed * 0.6f, 0f), new F4(s * 0.3f, s * 0.6f, 0.8f, 2f), new F4(0f, s * s * 0.15f, white, 0.5f), seed);
                    if (e.Matter == Matter.Glass && e.Heat == 0f) Emit(cloud, Kind.Drop, Shape.Ball, (int)(26f * s * many), new F4(at, s * 0.4f), up, new F4(1f, 9f, 1f, 0.02f), new F4(e.Speed, 0f), new F4(0.01f, 0.03f, 0.6f, 1.8f), default, seed + 1u); // glitter
                    break;
                default: // Splash: At is on the surface
                    float hit = MathF.Max(-e.Speed.Y, 1f), v = MathF.Min(1.5f + hit * 0.45f, 13f), big = MathF.Min(s, 2f), odd = (seed >> 13 & 255) / 255f; var lean = new V3(e.Speed.X, 0f, e.Speed.Z) * (1f / (MathF.Max(fast, hit) + 1f)); var rise = (V3.Up + lean * 0.7f).Unit(V3.Up); // it leans the way the piece flew, or all of them look like the same flower
                    Emit(cloud, Kind.Drop, Shape.Ball, (int)((12f + 34f * big) * (0.6f + 0.6f * odd) * many), new F4(at, big * 0.3f), new F4(rise, 0.10f + 0.40f * odd), new F4(v * 0.2f, v * (1.25f - 0.4f * odd), 0.8f, 0.05f), new F4(e.Speed.X * 0.2f, 0f, e.Speed.Z * 0.2f, 0f), new F4(0.015f, 0.03f + big * 0.045f, 0.5f, 1.6f), default, seed);
                    if (s > 0.3f) Emit(cloud, Kind.Wisp, Shape.Ball, 2 + (int)(3f * big), new F4(at, big * 0.25f), new F4(rise, 0.10f + 0.20f * odd), new F4(v * 0.25f, v * 0.8f, 0.2f, 0.10f), new F4(e.Speed.X * 0.2f, 0f, e.Speed.Z * 0.2f, 0f), new F4(big * 0.10f, big * 0.24f, 0.35f, 0.8f), new F4(-0.9f, big * big * 0.018f, 1f, 0f), seed + 1u);
                    break;
            }
        }
    }
}
