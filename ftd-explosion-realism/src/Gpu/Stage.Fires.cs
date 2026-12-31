using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>
    /// Fires that last: blocks of a craft that burn, and openings out of which the fire of a blast still licks. A craft is cut into cubes
    /// of 12 m, and what burns in one of them is one Fire of up to 64 places, 3 m apart. Each place is a flame, and the 32 strongest are
    /// drawn. How high one stands follows from all that burns around it, so a few blocks burn low and a whole deck burns high.
    /// </summary>
    public sealed partial class Stage
    {
        private const int Across = 4, Places = Across * Across * Across; private const float Spacing = 3f, Cube = Across * Spacing, Rise = 2.4f, Forgotten = 1.5f;

        /// <summary>Hull: number of its craft, below 0 that of a blast, 0 not in use. Slot: its place in the fuel volume, or -1. Foot: middle of what burns, in the axes of the craft. Lean: how far wind and speed bend it. Heard: seconds since the craft told us about it.</summary>
        private struct Fire { public int Hull, X, Y, Z, Slot; public Pose Pose; public V3 Speed, Foot, Lean; public float Sea, Heard, Age, Power, Tall, Shown, Sparks, Seed, Grain; public V3 Long; public bool Picked; }

        private readonly Fire[] fires = new Fire[Limits.MostFires];
        private readonly float[] want = new float[Limits.MostFires * Places], have = new float[Limits.MostFires * Places]; // how much burns at each place, as last told and as shown
        private readonly V3[] spot = new V3[Limits.MostFires * Places], place = new V3[Limits.MostFires * Places], tilt = new V3[Limits.MostFires * Places]; // where, as last told and as shown, and which way it is blown out of an opening
        private readonly int[] ranked = new int[Limits.MostFires], strong = new int[Places]; private readonly float[] rank = new float[Limits.MostFires], weak = new float[Places]; private int fireAt;

        /// <summary>Metres per second, set by the game side before Step. Flames lean with it, and all plumes drift with it.</summary>
        public V3 Wind;
        public int FiresKnown { get; private set; } public int FiresShown { get; private set; }

        /// <summary>
        /// All that burns on one craft or turret now, in its axes. w: how strongly, 1 for a block well alight. It replaces what was said
        /// before about this hull (a number above 0). Say it a few times a second: a fire nobody speaks of for 1.5 s goes out. sea: height of the sea there, or very low.
        /// </summary>
        public void Burns(int hull, F4[] cells, int count, in Pose craft, V3 speed, float sea)
        {
            if (hull <= 0) return; int last = -1; for (int f = 0; f < fires.Length; f++) if (fires[f].Hull == hull) { fires[f].Heard = 0f; Array.Clear(want, f * Places, Places); }
            for (int i = 0; i < count; i++)
            {
                var c = cells[i]; if (!(c.W > 0f && c.W < 100f) || !c.Xyz.Finite || MathF.Abs(c.X) + MathF.Abs(c.Y) + MathF.Abs(c.Z) > 1e5f) continue;
                int x = (int)MathF.Floor(c.X / Cube), y = (int)MathF.Floor(c.Y / Cube), z = (int)MathF.Floor(c.Z / Cube);
                if (last < 0 || fires[last].X != x || fires[last].Y != y || fires[last].Z != z) { int f = FireAt(hull, x, y, z); if (f < 0) { Dropped++; continue; } last = f; }
                ref var o = ref fires[last]; int k = last * Places + (Part(c.X, o.X) * Across + Part(c.Y, o.Y)) * Across + Part(c.Z, o.Z); float w = want[k] + c.W; // a running mean of the places
                spot[k] = want[k] > 0f ? spot[k] + (c.Xyz - spot[k]) * (c.W / w) : c.Xyz; want[k] = w; if (have[k] <= 0f) place[k] = spot[k];
            }
            Carry(hull, craft, speed, sea); Alive |= last >= 0;
        }

        private static int Part(float at, int cube) => Math.Clamp((int)((at - cube * Cube) / Spacing), 0, Across - 1);

        /// <summary>The craft moved. Call once per frame while it burns.</summary>
        public void Carry(int hull, in Pose craft, V3 speed, float sea) { if (!craft.At.Finite) return; if (!speed.Finite) speed = default; for (int f = 0; f < fires.Length; f++) if (fires[f].Hull == hull) { ref var o = ref fires[f]; o.Pose = craft; o.Speed = speed; o.Sea = sea; } }

        // The one for this cube, a new one, or if all are taken the nearest of the same craft.
        private int FireAt(int hull, int x, int y, int z)
        {
            int free = -1, near = -1, least = int.MaxValue;
            for (int f = 0; f < fires.Length; f++)
            {
                ref var o = ref fires[f]; if (o.Hull == 0) { if (free < 0) free = f; continue; } if (o.Hull != hull) continue; int d = Math.Abs(o.X - x) + Math.Abs(o.Y - y) + Math.Abs(o.Z - z); if (d == 0) return f; if (d < least) { least = d; near = f; }
            }
            if (free < 0) return near; Array.Clear(want, free * Places, Places); Array.Clear(have, free * Places, Places); Array.Clear(tilt, free * Places, Places);
            fires[free] = new Fire { Hull = hull, X = x, Y = y, Z = z, Slot = -1, Seed = Roll(), Sea = -1e6f, Pose = Pose.Level(default) }; return free;
        }

        /// <summary>Metres that a flame stands high when so many blocks burn around it.</summary>
        private static float High(float power) => MathF.Min(2.9f * MathF.Pow(0.2f + power, 0.4f), 16f);

        /// <summary>After the jets of a blast, the hole they tore burns on for a while.</summary>
        private void Lick()
        {
            for (int i = 0; i < live.Length; i++)
            {
                ref var l = ref live[i]; if (l.Id == 0 || !l.Open || l.Blast.Size < 3f || !Torn(i)) continue; float s = l.Blast.Size, power = Math.Clamp(l.Vented / FireLasts(l) - 0.4f, 0f, 1f) * MathF.Exp(-l.Vented / (1.6f + 0.35f * s)) - 0.04f; if (power <= 0f) continue;
                int f = FireAt(-l.Id, 0, 0, 0); if (f < 0) continue; ref var o = ref fires[f]; o.Heard = 0f; o.Pose = l.Pose; o.Speed = l.Speed; o.Sea = MathF.Min(l.Blast.At.Y - l.Blast.OverSea, 1e6f); if (l.Blast.OverSea >= Blast.Nothing * 0.5f) o.Sea = -1e6f;
                for (int v = 0; v < Limits.MostVents; v++)
                {
                    int k = f * Places + v; want[k] = 0f; if (v >= l.Vents) continue; var a = vents[i * Limits.MostVents + v]; if (!(a.Fresh > 0f)) continue;
                    want[k] = MathF.Min(Throat(a, s) * 1.5f, 14f) * power; spot[k] = a.At + a.Normal * 0.3f; tilt[k] = a.Normal; if (have[k] <= 0f) place[k] = spot[k];
                }
            }
        }

        private void StepFires(float seconds)
        {
            Lick(); FiresKnown = 0; int births = waitingCount + limits.Hearths; if (births > waiting.Length * 3 / 4) births = waiting.Length * 3 / 4; if (++fireAt >= fires.Length) fireAt = 0;
            for (int i = 0; i < fires.Length; i++)
            {
                int f = (i + fireAt) % fires.Length; ref var o = ref fires[f]; if (o.Hull == 0) continue; o.Heard += seconds; o.Age += seconds; bool told = o.Heard < Forgotten; float power = 0f, asked = 0f; V3 foot = default, far2 = default;
                for (int k = f * Places; k < (f + 1) * Places; k++)
                {
                    float w = told ? want[k] : 0f; asked += w; if (w <= 0f && have[k] <= 0f) continue; have[k] += (w - have[k]) * (1f - MathF.Exp(-seconds * (w > have[k] ? 1.6f : 0.9f))); if (w <= 0f && have[k] < 0.02f) { have[k] = 0f; continue; }
                    place[k] += (spot[k] - place[k]) * (1f - MathF.Exp(-seconds * 1.5f)); power += have[k]; foot += place[k] * have[k]; far2 += new V3(place[k].X * place[k].X, place[k].Y * place[k].Y, place[k].Z * place[k].Z) * have[k];
                }
                if (power <= 0f) { if (asked <= 0f) { o.Hull = 0; o.Slot = -1; } continue; }
                FiresKnown++; foot *= 1f / power; float slow = 1f - MathF.Exp(-seconds * 1.2f); if (o.Power <= 0f) o.Foot = foot; else o.Foot += (foot - o.Foot) * slow;
                float wx = far2.X / power - foot.X * foot.X, wz = far2.Z / power - foot.Z * foot.Z; o.Long += ((wx > wz ? new V3(MathF.Sqrt(MathF.Max(wx, 0f)), 0f, 0f) : new V3(0f, 0f, MathF.Sqrt(MathF.Max(wz, 0f)))) * 1.3f - o.Long) * slow; /* the way it is longest */ o.Power = power; o.Tall = High(power * 0.7f);
                float grain = Math.Clamp(0.30f - 0.018f * o.Tall, 0.10f, 0.28f); o.Grain = o.Grain <= 0f ? grain : o.Grain + (grain - o.Grain) * slow * 0.3f; o.Shown += ((o.Slot >= 0 && o.Picked ? 1f : 0f) - o.Shown) * (1f - MathF.Exp(-seconds * 7f));
                var air = Wind - o.Speed; var lean = air * (0.55f / (3f + 0.6f * o.Tall)); float far = lean.Length; if (far > 2.2f) lean *= 2.2f / far; o.Lean += (lean - o.Lean) * (1f - MathF.Exp(-seconds * 2.5f));
                var at = o.Pose.Point(o.Foot); if (at.Y < o.Sea) continue; float t = (float)(now % 1000.0) + o.Seed * 50f, beat = 1f + 0.16f * MathF.Sin(t * 7.3f + 2f * MathF.Sin(t * 2.9f)) + 0.10f * MathF.Sin(t * 17.9f + MathF.Sin(t * 5.1f)); // its light flickers
                var way = (V3.Up + o.Lean).Unit(V3.Up); float tall = o.Tall / (1f + 0.25f * far); Shine(at + way * (tall * 0.45f), 0f, MathF.Min(0.35f + 0.10f * o.Tall, 1.5f) * MathF.Min(power * 2f, 1f) * beat, 5f + 4.5f * o.Tall, 0f, false, true);
                if (Share(o.Tall * 4f, at) < 0.004f) continue; Smoke(f, way, tall); if (Share(o.Tall, at) < 0.004f) continue; o.Sparks += seconds * (0.6f + 0.25f * o.Tall) * limits.Amount;
                if (o.Sparks >= 1f && waitingCount < births) { o.Sparks = MathF.Min(o.Sparks - 1f, 2f); Embers(f, way, tall); }
            }
        }

        // One of its places, the strong ones more often.
        private int Any(int f) { float left = Roll() * fires[f].Power; int last = -1; for (int k = f * Places; k < (f + 1) * Places; k++) if (have[k] > 0f) { last = k; if ((left -= have[k]) <= 0f) break; } return last; }
        private int HookOf(in Fire o, V3 at) => Hook(new PieceEvent { At = at, OverSea = o.Sea < -1e5f ? Blast.Nothing : at.Y - o.Sea, OverLand = Blast.Nothing });

        /// <summary>Black smoke that leaves the tips of the flames. A long fire has more than one plume, side by side along its length.</summary>
        private void Smoke(int f, V3 way, float tall)
        {
            ref var o = ref fires[f]; float strong = MathF.Min(o.Power * 1.4f, 1f), across = MathF.Max(MathF.Min(o.Long.Length, 5f), 0f); int n = across > 1.3f ? across > 3f ? 3 : 2 : 1; float wide = 0.40f + 0.085f * tall + 0.18f * across; var smoke = Gpu.Smoke.Fire(tall, wide); smoke.Thick *= strong; smoke.Floor = o.Sea;
            for (int i = 0; i < n; i++) { float along = n == 1 ? 0f : (i / (n - 1f) - 0.5f) * 1.7f; Puff(-(f * 4 + i + 1), o.Pose.Point(o.Foot + o.Long * along) + way * (tall * (0.62f + 0.07f * i)), way * (2f + 0.45f * tall) + o.Speed * 0.3f, smoke); }
        }

        private void Embers(int f, V3 way, float tall)
        {
            ref var o = ref fires[f]; int k = Any(f); if (k < 0) return; var at = o.Pose.Point(place[k]) + way * (tall * 0.3f * Roll()); int cloud = HookOf(o, at);
            Emit(cloud, Kind.Ember, Shape.Ball, 1 + (int)(Roll() * (1f + 0.3f * tall)), new F4(Local(cloud, at), 0.5f + 0.1f * tall), new F4(way, 0.12f), new F4(2f + tall * 0.6f, 4f + tall * 1.5f, 1.2f, 0.15f), new F4(o.Speed, 0f), new F4(0.015f, 0.035f, 0.6f, 1.9f), new F4(0.8f, 0f, 0f, 0f), next++ * 7919u);
        }

        /// <summary>The largest on the screen get a place in the fuel volume. One that has to leave fades first.</summary>
        private void FillFires(Picture p)
        {
            int n = 0; for (int f = 0; f < fires.Length; f++) { ref var o = ref fires[f]; o.Picked = false; if (o.Hull == 0 || o.Power <= 0f) continue; rank[n] = -Share(o.Tall, o.Pose.Point(o.Foot)) * (o.Slot >= 0 ? 1.4f : 1f); ranked[n++] = f; }
            Array.Sort(rank, ranked, 0, n); for (int i = 0; i < Math.Min(n, limits.Hearths); i++) fires[ranked[i]].Picked = true; uint taken = 0; int shown = 0;
            for (int i = 0; i < n; i++) { ref var o = ref fires[ranked[i]]; if (o.Slot >= 0 && !o.Picked && o.Shown < 0.02f) o.Slot = -1; if (o.Slot >= 0) taken |= 1u << o.Slot; }
            for (int i = 0; i < n; i++)
            {
                int f = ranked[i]; ref var o = ref fires[f]; if (o.Slot < 0 && o.Picked) for (int s = 0; s < limits.Hearths; s++) if ((taken >> s & 1) == 0) { o.Slot = s; taken |= 1u << s; break; }
                if (o.Slot >= 0 && o.Shown > 0.01f) { rank[shown] = -(o.Pose.Point(o.Foot) - eye).Length; ranked[shown++] = f; }
            }
            Array.Sort(rank, ranked, 0, shown); p.FlameCount = p.HearthCount = 0; for (int i = 0; i < shown; i++) Flames(p, ranked[i]); FiresShown = p.HearthCount;
        }

        private void Flames(Picture p, int f)
        {
            ref var o = ref fires[f]; int n = 0, first = p.FlameCount; for (int k = f * Places; k < (f + 1) * Places; k++) if (have[k] > 0.03f) { weak[n] = -have[k]; strong[n++] = k; } if (n > Limits.MostFlames) { Array.Sort(weak, strong, 0, n); n = Limits.MostFlames; } if (n == 0) return;
            var way = (V3.Up + o.Lean).Unit(V3.Up); float shorter = 1f / (1f + 0.25f * o.Lean.Length); V3 low = new V3(1e9f, 1e9f, 1e9f), high = low * -1f;
            for (int i = 0; i < n; i++)
            {
                int k = strong[i]; float around = 0f, w = have[k]; for (int j = 0; j < n; j++) { var d = place[strong[j]] - place[k]; around += have[strong[j]] * MathF.Exp(-V3.Dot(d, d) * 0.03f); }
                float full = MathF.Min(w * 1.6f, 1f), tall = MathF.Max(High(around) * shorter * MathF.Sqrt(full), 0.5f), wide = MathF.Min(0.55f + 0.33f * MathF.Sqrt(w), 2.1f) * (0.5f + 0.5f * full); var at = o.Pose.Point(place[k]);
                var draw = o.Pose.Turn(o.Foot - place[k]) * 0.45f; float most = tall * 0.35f, len = draw.Length; if (len > most) draw *= most / len; draw += o.Pose.Turn(tilt[k]) * (tall * 0.45f); // a large fire draws its edges in, and an opening blows its own out
                p.Flames[p.FlameCount++] = new Flame { At = new F4(at, tall), Body = new F4(wide, full, draw.X, draw.Z) };
                var tip = at + way * (tall * 1.7f) + new V3(draw.X, 0f, draw.Z); float foot = wide * 1.5f, top = wide * 2.6f; low = Least(low, Least(at - new V3(foot, foot * 0.8f, foot), tip - new V3(top, 0f, top))); high = Most3(high, Most3(at + new V3(foot, foot, foot), tip + new V3(top, 0f, top)));
            }
            p.Hearths[p.HearthCount++] = new Hearth { At = new F4(o.Pose.Point(o.Foot), o.Sea), Low = new F4(low, first), High = new F4(high, n), Place = new F4(o.Slot % Limits.FuelRow * Limits.FuelWide, o.Slot / Limits.FuelRow * Limits.FuelTall, 0f, limits.FlameSteps), Way = new F4(way, Rise), Look = new F4(o.Shown, o.Seed, 1f, o.Grain) };
        }

        private static V3 Least(V3 a, V3 b) => new V3(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Min(a.Z, b.Z));
        private static V3 Most3(V3 a, V3 b) => new V3(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y), MathF.Max(a.Z, b.Z));
        private void ShiftFires(V3 by) { for (int f = 0; f < fires.Length; f++) { fires[f].Pose.At += by; fires[f].Sea += by.Y; } }
        private void ClearFires() { Array.Clear(fires, 0, fires.Length); Array.Clear(want, 0, want.Length); Array.Clear(have, 0, have.Length); Array.Clear(tilt, 0, tilt.Length); FiresKnown = FiresShown = 0; }
    }
}
