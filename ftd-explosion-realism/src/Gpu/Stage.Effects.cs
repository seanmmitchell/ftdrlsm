using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>What a blast does besides its cloud: sparks, trails, pressure waves, water, marks on the sea. Births go through Emit.</summary>
    public sealed partial class Stage
    {
        // Cloud and Stamp name the cloud that births are tied to. When its slot was given away, the rest is not born.
        private struct Wave { public V3 At, Side; public float Radius, Old, Size, Strength, Damp, Seed, Age, OverSea, Blew; /* how far it has pushed plumes */ public int Cloud; public uint Stamp, Kick; public bool Used; }
        private struct Trace { public V3 At; public float Age, Life, Size, Depth, Foam, Patch, PatchPower; public int Cloud, Done; public uint Stamp, Seed; public bool Used; }
        private struct Piece { public V3 Last; public float Since; public bool Used; }

        private readonly Wave[] waves = new Wave[Limits.MostFronts]; private readonly Trace[] traces = new Trace[Limits.MostMarks]; private readonly Piece[] pieces = new Piece[32];
        private readonly int[] vented = new int[Limits.MostBlasts]; /* id of the blast whose old gaps were shown, minus id once its breach was */ private readonly float[] begun = new float[Limits.MostBlasts]; // size with which it was last shown
        private const float Chain = 24f, Sound = 343f; // points of a ribbon, see Wisps.hlsl

        private bool EffectsAlive { get { foreach (var w in waves) if (w.Used) return true; foreach (var t in traces) if (t.Used) return true; return false; } }
        private bool Current(int cloud, uint mark) => clouds[cloud].Used && (uint)clouds[cloud].Data.Look.Y == mark;
        private float Share(float size, V3 at) => size / MathF.Max((at - eye).Length, 1f); // size on the screen

        /// <summary>A blast was taken. If it is Inside, what flies out has to wait for its vents.</summary>
        private void BeginEffects(in Live l)
        {
            var b = l.Blast; begun[Find(l.Id)] = b.Size; if (b.Contact == Contact.Inside) return;
            var way = b.Normal.Unit(V3.Up); bool half = b.Normal.Length > 0.5f; var place = Local(l.Cloud, b.At);
            if (b.Medium == Medium.Deep) { BeginWater(l, b); return; }
            Fragments(l.Cloud, b, place, way, half ? 1f : b.Medium == Medium.Sea ? 1.2f : 2f, 1f, b.Seed);
            if (b.Size > 6f) BeginWave(l.Cloud, b.At, half ? way : default, b.Size, 1f, b);
            if (b.OverSea < MathF.Max(b.Size * 5f, 3f)) BeginWater(l, b);
        }

        /// <summary>Sparks, glowing pieces and clods, and the smoke that the larger ones trail. part: how much of the blast comes this way.</summary>
        private void Fragments(int cloud, in Blast b, V3 place, V3 way, float spread, float part, uint seed)
        {
            float s = b.Size, near = Share(s, b.At), many = limits.Amount * part * (b.Medium == Medium.Sea ? 0.6f : 1f), hot = b.Cause == Cause.Magazine ? 1f : b.Cause == Cause.Fuel ? 0.55f : 0.9f; if (near < 0.004f) return;
            bool metal = b.Matter == Matter.Metal || b.Matter == Matter.Alloy, earth = b.Matter == Matter.Earth || b.Matter == Matter.Sand || b.Matter == Matter.Stone, wood = b.Matter == Matter.Wood; if (b.Medium == Medium.Ground) earth = true;
            if (b.Cause == Cause.Flak) many *= 0.5f;
            var at = new F4(place, s * 0.15f); var to = new F4(way, spread); var carry = new F4(b.Carry, 0f); float fast = 25f + s * 6f; if (part < 1f) fast *= 1.3f;
            // Most sparks are small, white and gone at once. Only a few burn on, and those trail smoke.
            Emit(cloud, Kind.Ember, Shape.Ball, (int)((50f + s * 16f) * many * (metal ? 1f : 0.4f)), at, to, new F4(fast * 0.5f, fast * 2.4f, 4f, 0.03f), carry, new F4(0.02f, 0.06f, 0.10f, 0.45f), new F4(hot, 0f, 0f, 0f), seed + 1);
            Emit(cloud, Kind.Ember, Shape.Ball, (int)((14f + s * 5f) * many * (wood ? 2f : 1f)), at, to, new F4(fast * 0.3f, fast * 1.2f, 3f, 0.05f), carry, new F4(0.03f, 0.09f, 0.4f, 1.3f), new F4(hot * 0.85f, 0f, 0f, 0f), seed + 2);
            if (earth) Emit(cloud, Kind.Grit, Shape.Ball, (int)((40f + s * 14f) * many), at, new F4(way, MathF.Min(spread, 0.6f)), new F4(fast * 0.15f, fast * 0.7f, 3f, 0.05f), carry, new F4(0.05f, 0.12f + s * 0.02f, 1.5f, 3.5f), default, seed + 3);
            if (b.Medium == Medium.Ground && part == 1f) Emit(cloud, Kind.Wisp, Shape.Ring, (int)((60f + s * 20f) * fine), new F4(place - way * MathF.Min(b.OverLand, s), s * 0.5f), new F4(way, 2f), new F4(s * 0.8f, s * 4.5f, 1.5f, 0.06f), carry, new F4(s * 0.07f, s * 0.18f, 1.2f + s * 0.05f, 2.4f + s * 0.12f), new F4(0f, s * s * 0.014f, 0f, 1f), seed + 6); // a skirt of dust
            if (s < 3f || near < 0.012f) return;
            int brands = (int)((2f + s * 0.9f) * MathF.Min(many, 1.5f)); if (b.Cause == Cause.Magazine) brands *= 2; float body = 0.10f + s * 0.012f, last = 0.7f + s * 0.05f; brands = Math.Min(brands, limits.Parcels / 700);
            var fly = new F4(fast * 0.35f, fast * 1.1f, 0f, 0f); uint pair = seed + 4; float dusty = earth ? 0.7f : 0f;
            Emit(cloud, wood || earth ? Kind.Shard : Kind.Ember, Shape.Ball, brands, at, to, fly, carry, new F4(body * 0.6f, body * 1.8f, last, last * 2.2f), new F4(earth ? 0.3f : hot, 0f, 0f, 0f), pair);
            fly.W = last * 1.3f; // the same seed and speeds, so each trail lies on the path of its fragment
            Emit(cloud, Kind.Wisp, Shape.Trail, brands * (int)Chain, at, to, fly, carry, new F4(body * 0.9f, body * 2.6f, 1.2f + s * 0.06f, 2.4f + s * 0.14f), new F4(earth ? 0.1f : 0.5f, (0.35f + s * 0.05f) * 1.6f, 0.12f, dusty), pair);
            if (metal && s > 5f) Emit(cloud, Kind.Shard, Shape.Ball, (int)((4f + s) * many), at, to, new F4(fast * 0.15f, fast * 0.6f, 2f, 0f), carry, new F4(0.08f, 0.35f, 1.5f, 3.5f), new F4(0.5f, 0f, 0f, 0f), seed + 5);
        }

        private void BeginWave(int cloud, V3 at, V3 side, float size, float strength, in Blast b)
        {
            int slot = -1; float least = strength * size; for (int i = 0; i < limits.Fronts; i++) { ref var o = ref waves[i]; if (!o.Used) { slot = i; break; } float worth = Power(o) * o.Size; if (worth < least) { least = worth; slot = i; } }
            if (slot < 0) return;
            waves[slot] = new Wave { Used = true, At = at, Side = side, Size = size, Strength = strength, Radius = size * 0.45f, Old = size * 0.45f, Damp = b.OverSea < size * 12f ? 1f : 0.35f, Seed = (b.Seed & 255) / 256f, OverSea = b.OverSea, Cloud = cloud, Stamp = (uint)clouds[cloud].Data.Look.Y, Kick = b.Seed };
        }

        private static float Power(in Wave w) => MathF.Min(1f, 1.5f * w.Strength * MathF.Pow(w.Size / w.Radius, 1.05f)) * Ease(1f - w.Radius / (w.Size * 14f + 40f), 0.35f);
        private static float Ease(float x, float over) { x = Math.Clamp(x / over, 0f, 1f); return x * x * (3f - 2f * x); }

        // ---- water ----

        /// <summary>
        /// What a blast at, over or under the sea does to it. A slab of water is lifted as a white dome, then the gas breaks
        /// through and throws up a column in jets. It falls back and drives a ring of spray outwards, and foam stays behind.
        /// Heat below zero is weight here: -1 falls like water, near 0 it hangs as mist.
        /// </summary>
        private void BeginWater(in Live l, in Blast b)
        {
            float s = b.Size, deep = MathF.Max(-b.OverSea, 0f) * MathF.Min(s / l.Real, 1f) /* how deep it is for its true size decides what comes up */, high = MathF.Max(b.OverSea, 0f), touch = Ease(1.15f - high / s, 0.8f) * (deep > s * 6f ? 0f : 1f); if (touch <= 0f && s < 6f) return;
            int slot = -1; float least = s; for (int i = 0; i < limits.Marks; i++) { ref var o = ref traces[i]; if (!o.Used) { slot = i; break; } float worth = o.Size * (1f - o.Age / o.Life) * 0.8f; if (worth < least) { least = worth; slot = i; } }
            if (slot < 0) return;
            traces[slot] = new Trace { Used = true, At = new V3(b.At.X, b.At.Y - b.OverSea, b.At.Z), Life = touch > 0f ? 9f + s * 0.6f : 1.2f + s * 0.02f, Size = s, Depth = deep, Foam = touch, Cloud = l.Cloud, Stamp = (uint)clouds[l.Cloud].Data.Look.Y, Seed = b.Seed, Done = touch > 0f ? 0 : 9 };
            StepWater(ref traces[slot]);
        }

        // The pale patch runs under the pressure wave. Below the surface sound is four times as fast, and only the water near by shows it.
        private void StepPatch(ref Trace t, float seconds)
        {
            if (t.Depth > 0f) { t.Patch += 1100f * seconds; t.PatchPower = t.Size > 4f ? Ease(1f - t.Patch / (t.Size * 9f), 0.8f) : 0f; return; }
            t.Patch += 40f * seconds; t.PatchPower *= MathF.Exp(-4f * seconds);
            for (int i = 0; i < waves.Length; i++)
            {
                ref var w = ref waves[i]; if (!w.Used || w.Cloud != t.Cloud || w.Stamp != t.Stamp) continue;
                float h = w.At.Y - t.At.Y, r2 = w.Radius * w.Radius - h * h; if (r2 > 0f) { t.Patch = MathF.Sqrt(r2); t.PatchPower = Power(w); }
            }
        }

        // Each stage of the water starts once, at its time. Everything is born at the surface.
        private void StepWater(ref Trace t)
        {
            if (t.Done > 3) return; if (!Current(t.Cloud, t.Stamp)) { t.Done = 9; return; } if (Wavy) t.At.Y = Water(t.At); // it comes up where the water is by now
            float s = t.Size, rel = t.Depth / s, a = limits.Amount; bool under = t.Depth > 0f, muffled = rel > 2f; var place = Local(t.Cloud, t.At); place.Y += 0.2f; F4 Up(float w) => new F4(0f, 1f, 0f, w);
            const float brake = 1.2f; // water torn to spray is held back by the air much more than by its weight
            float tall = s * (under ? 3.4f : 3f) * MathF.Exp(-rel * 0.5f) * t.Foam, v = tall * brake * 1.25f, breakAt = under ? 0.04f + rel * 0.30f : 0f, fallAt = breakAt + 0.6f + MathF.Sqrt(tall / 5f) * 0.6f;
            if (t.Done == 0) // the dome, or a crown round the fire when the blast is on the surface
            {
                t.Done = 1; int n = Math.Max(8, (int)(MathF.Min(30f + 6f * s * s, 1500f) * fine)); float r = s * 0.35f, wide = s * (muffled ? 0.8f * MathF.Exp(0.7f - 0.35f * rel) + 0.1f : 0.8f), lump = 2.4f * r / MathF.Pow(n * 2f, 1f / 3f);
                if (under) Emit(t.Cloud, Kind.Smoke, Shape.Ball, n, new F4(place, r), Up(1f), new F4(0f, (wide - r) * 4f, s * 0.1f, 0.04f), new F4(0f, 0f, 0f, 4f), new F4(lump * 0.8f, lump * 1.4f, 0.8f + s * 0.03f, 1.6f + s * 0.07f), new F4(-0.35f, (muffled ? 60f * MathF.Exp(1.6f - 0.8f * rel) : 60f) * s * s / n, 1f, 0f), t.Seed + 21);
                if (under && !muffled) Emit(t.Cloud, Kind.Wisp, Shape.Trail, Math.Min((int)((10f + s * 2.4f) * MathF.Min(a, 1.4f)), limits.Parcels / 600) * (int)Chain, new F4(place, s * 0.45f), Up(0.7f), new F4(s * 1.8f, s * 5f, 0f, 0f), default, new F4(0.08f + s * 0.010f, 0.15f + s * 0.035f, 0.7f + s * 0.03f, 1.3f + s * 0.06f), new F4(-1f, 0.35f + s * 0.12f, 1f, 0f), t.Seed + 23); // it bristles
                if (!under && t.Foam > 0.2f) Emit(t.Cloud, Kind.Smoke, Shape.Ball, n, new F4(place, s * 0.75f), Up(0.55f), new F4(s * 0.7f, s * 4.2f, s * 0.2f, 0.05f), new F4(0f, 0f, 0f, 2.5f), new F4(s * 0.06f, s * 0.12f, 1.2f + s * 0.06f, 2.4f + s * 0.10f), new F4(-0.7f, 22f * t.Foam * s * s / n, 1f, 0f), t.Seed + 21);
                Emit(t.Cloud, Kind.Drop, Shape.Ball, (int)((60f + s * 40f) * a), new F4(place, s * 0.35f), Up(0.8f), new F4(v * 0.3f, v * 0.9f, 2f, 0.05f), default, new F4(0.02f, 0.05f + s * 0.004f, 1.5f, 4f), default, t.Seed + 22);
            }
            if (t.Done == 1 && t.Age >= breakAt)
            {
                t.Done = 2; if (muffled || t.Foam < 0.2f) { t.Done = 3; return; }
                int n = Math.Max(8, (int)(MathF.Min(30f + 8f * s * s, 1800f) * fine * (under ? 1f : 0.6f))), jets = Math.Min((int)((14f + s * 3.4f) * MathF.Min(a, 1.4f)), limits.Parcels / 450); float dark = under && rel > 0.15f ? 0.12f : 0f;
                // The column: fastest in its middle, so it draws out to a point, and its foot is broad.
                Emit(t.Cloud, Kind.Smoke, Shape.Ball, n, new F4(place, s * 0.32f), Up(0.018f), new F4(v * 0.10f, v * 1.25f, v * 0.07f, 0.15f), new F4(0f, 0f, 0f, brake), new F4(s * 0.07f, s * 0.14f, 1.8f + s * 0.10f, 3f + s * 0.18f), new F4(-0.8f, (under ? 80f : 45f) * t.Foam * s * s / n, 1f - dark, 0f), t.Seed + 31);
                // Fingers reach out of it and arc over: many short ones, few long.
                Emit(t.Cloud, Kind.Wisp, Shape.Trail, jets * (int)Chain, new F4(place, s * 0.30f), Up(0.02f), new F4(v * 0.6f, v * 1.2f, 0f, 0f), default, new F4(0.10f + s * 0.014f, 0.2f + s * 0.05f, 1.5f + s * 0.07f, 2.4f + s * 0.13f), new F4(-1f, 0.5f + s * 0.17f, 1f, 0f), t.Seed + 32);
                Emit(t.Cloud, Kind.Wisp, Shape.Trail, jets * (int)Chain, new F4(place, s * 0.40f), Up(under ? 0.35f : 0.5f), new F4(v * (under ? 0.2f : 0.5f), v * (under ? 0.8f : 1.5f), 0f, 0f), default, new F4(0.08f + s * 0.010f, 0.15f + s * 0.035f, 1.1f + s * 0.06f, 1.9f + s * 0.1f), new F4(-1f, 0.35f + s * 0.12f, 1f, 0f), t.Seed + 33);
                Emit(t.Cloud, Kind.Drop, Shape.Ball, (int)((90f + s * 60f) * a), new F4(place, s * 0.3f), Up(0.12f), new F4(v * 0.3f, v * 1.3f, 3f, 0.25f), default, new F4(0.02f, 0.06f + s * 0.005f, 2.5f, 6f), default, t.Seed + 34);
            }
            if (t.Done == 2 && t.Age >= fallAt) // what comes down drives a ring of spray outwards over the water
            {
                t.Done = 3; if (s < 4f) return; int n = (int)(MathF.Min(20f + 5f * s * s, 1000f) * fine); const float slow = 0.9f;
                Emit(t.Cloud, Kind.Smoke, Shape.Ring, n, new F4(place, s * 0.45f), Up(2f), new F4(s * 0.05f, s * 1.5f * slow, s * 0.16f, 0.9f), new F4(0f, 0f, 0f, slow), new F4(s * 0.05f, s * 0.17f, 1.6f + s * 0.08f, 4f + s * 0.25f), new F4(-0.06f, 6f * s * s / n, 1f, 0f), t.Seed + 41);
            }
        }

        private static uint next = 0; // spreads the seeds of what is born every frame

        /// <summary>A piece of the game's own debris is here now and leaves smoke behind. Call every frame for each followed piece.</summary>
        public void Trail(V3 at, V3 speed, float size, float heat)
        {
            if (!at.Finite || !speed.Finite || size <= 0f || Share(size, at) < 0.0015f) return;
            // Pieces have no number, so each is known by where it was a moment ago.
            int mine = -1, free = -1; float best = 4f + speed.Length * 0.15f; for (int i = 0; i < pieces.Length; i++) { if (!pieces[i].Used) { free = i; continue; } float d = (pieces[i].Last - at).Length; if (d < best) { best = d; mine = i; } }
            if (mine < 0) { if (free >= 0) pieces[free] = new Piece { Used = true, Last = at }; return; }
            ref var o = ref pieces[mine]; float gone = (at - o.Last).Length, wide = Math.Clamp(size * 0.35f, 0.15f, 1.2f); if (o.Since < 0.08f || gone < wide || waitingCount > waiting.Length / 2) return;
            int cloud = -1; float near = 1e9f; for (int i = 0; i < limits.Clouds; i++) if (clouds[i].Used && clouds[i].Life - clouds[i].Spent > 2f) { float d = (clouds[i].Data.Origin.Xyz - at).Length; if (d < near) { near = d; cloud = i; } }
            if (cloud < 0) return;
            float glow = Math.Clamp(heat, 0f, 1f), time = o.Since; var way = (at - o.Last).Unit(V3.Up); int n = Math.Min(12, 1 + (int)(gone / wide * 0.8f));
            Emit(cloud, Kind.Wisp, Shape.Ball, n, new F4(Local(cloud, at), wide * 0.3f), new F4(way, 0f), new F4(gone / time, gone / time, 0.5f, time), new F4(speed * 0.05f, 0f), new F4(wide * 0.7f, wide * 1.2f, 1.2f, 2.6f), new F4(glow, wide * wide * (1.2f + glow), 0.15f, 0f), next++ * 7919u);
            o.Last = at; o.Since = 0f;
        }

        private void StepEffects(float seconds)
        {
            for (int i = 0; i < live.Length; i++) // an enclosed blast shows itself when it breaks out
            {
                ref var l = ref live[i]; if (l.Id != 0 && l.Age < 0.5f && l.Blast.Contact != Contact.Inside && l.Blast.Size > begun[i] * 1.25f) BeginEffects(l); // the game told its true size later
                if (l.Id == 0 || !l.Open || vented[i] == -l.Id || l.Vents < 1 || !clouds[l.Cloud].Used) continue; bool torn = Torn(i), again = vented[i] == l.Id; if (again && !torn) continue; vented[i] = torn ? -l.Id : l.Id;
                float all = 0f; int most = 0; for (int v = 0; v < l.Vents; v++) { float a = vents[i * Limits.MostVents + v].Area; all += a; if (a > vents[i * Limits.MostVents + most].Area) most = v; }
                var b = l.Blast; b.Carry = l.Speed;
                for (int v = 0; v < Math.Min(l.Vents, 4); v++)
                {
                    var o = vents[i * Limits.MostVents + v]; float part = o.Area / MathF.Max(all, 0.1f); if (part < 0.15f || again && o.Fresh <= 0f) continue; b.Matter = o.Matter; b.At = l.Pose.Point(o.At);
                    Fragments(l.Cloud, b, Local(l.Cloud, b.At), l.Pose.Turn(o.Normal).Unit(V3.Up), 0.22f, part * 0.8f, b.Seed + (uint)(v * 101 + 50));
                    if (v == most && b.Size > 6f && o.Fresh > 0f) BeginWave(l.Cloud, b.At, l.Pose.Turn(o.Normal).Unit(V3.Up), b.Size * 0.8f, 0.6f, b);
                }
            }
            for (int i = 0; i < waves.Length; i++)
            {
                ref var w = ref waves[i]; if (!w.Used) continue; w.Age += seconds; // faster than sound while it is strong
                for (float left = seconds; left > 1e-5f;) { float dt = MathF.Min(left, 0.004f); left -= dt; w.Radius += Sound * (1f + 1.6f * MathF.Pow(w.Size / MathF.Max(w.Radius, w.Size * 0.45f), 1.5f)) * dt; if (w.Radius > w.Size * 14f + 40f) break; }
                if (w.Radius > w.Size * 14f + 40f) w.Used = false;
            }
            for (int i = 0; i < traces.Length; i++)
            {
                ref var t = ref traces[i]; if (!t.Used) continue; t.Age += seconds; if (t.Age > t.Life) { t.Used = false; continue; }
                StepPatch(ref t, seconds); StepWater(ref t);
            }
            for (int i = 0; i < pieces.Length; i++) { pieces[i].Since += seconds; if (pieces[i].Since > 0.6f) pieces[i].Used = false; }
        }

        /// <summary>Write fronts and marks and their counts.</summary>
        private void FillEffects(Picture p)
        {
            int n = 0;
            for (int i = 0; i < waves.Length && n < limits.Fronts; i++)
            {
                ref var w = ref waves[i]; if (!w.Used) continue; float power = Power(w), rel = w.Radius / w.Size, step = w.Radius - w.Old;
                // Mist needs the low pressure behind the front, so it comes a little later and only stays while the wave is strong.
                float mist = w.Damp * w.Strength * Ease(rel - 0.9f, 0.9f) * (1f - Ease(rel - 2.2f, 3f)) * MathF.Min(0.22f, w.Size / 70f);
                p.Fronts[n] = new Front { At = new F4(w.At, w.Radius), Wave = new F4(w.Old, power, 0.2f + w.Size * 0.012f + w.Radius * 0.004f + step * 0.07f, mist), Side = new F4(w.Side, w.Seed) };
                // What it shakes loose where it passes: spray off the sea, dust off hull and land.
                if (step > 0.01f && power > 0.10f && Current(w.Cloud, w.Stamp))
                {
                    var from = Local(w.Cloud, w.At); float s = w.Size, many = limits.Amount * step * limits.Parcels / 32768f; w.Kick += 31;
                    if (w.OverSea < w.Radius && w.OverSea > -1f) Emit(w.Cloud, Kind.Wisp, Shape.Kick, (int)MathF.Min(many * 16f, 256f), new F4(from, 0f), default, new F4(3f, 12f, 0f, 0f), new F4(0f, 0f, 0f, n), new F4(0.6f + s * 0.05f, 1.4f + s * 0.12f, 0.3f, 0.9f), new F4(-0.35f, 0.10f * power, 1f, 0f), w.Kick);
                    Emit(w.Cloud, Kind.Wisp, Shape.Kick, (int)MathF.Min(many * 6f, 96f), new F4(from, 0f), default, new F4(2f, 9f, 0f, 0f), new F4(0f, 0f, 0f, n), new F4(0.25f + s * 0.012f, 0.6f + s * 0.03f, 0.7f, 2.2f), new F4(0f, 0.35f * power, 0.15f, 0.7f), w.Kick + 7);
                }
                w.Old = w.Radius; n++;
            }
            p.FrontCount = n; n = 0; float moved = MathF.Floor(shiftX * 40.96f) % 4096f * 4096f + MathF.Floor(shiftZ * 40.96f) % 4096f; // Sea.hlsl unpacks it
            for (int i = 0; i < traces.Length && n < limits.Marks; i++)
            {
                ref var t = ref traces[i]; if (!t.Used) continue; float s = t.Size, left = 1f - t.Age / t.Life;
                float foam = t.Foam * Ease(t.Age, 0.25f) * MathF.Pow(left, 0.6f), pace = MathF.Sqrt(9.81f * s * 0.55f / 6.283f);
                p.Marks[n++] = new Mark { At = new F4(t.At, t.Age), Ring = new F4(s * 0.8f + t.Age * pace * 1.7f, t.Foam * s * 0.2f * Ease(t.Age, 0.4f) * MathF.Exp(-t.Age * 0.28f), s * (0.5f + 1.0f * (1f - MathF.Exp(-t.Age * 1.6f)) + t.Age * 0.012f), foam), Shock = new F4(t.Patch, t.PatchPower, moved, s) };
            }
            p.MarkCount = n;
        }

        private float shiftX, shiftZ; // by how much the world has moved, within the 100 m that the noise on the sea repeats in
        private void ShiftEffects(V3 by) { shiftX = (((shiftX + by.X) % 100f) + 100f) % 100f; shiftZ = (((shiftZ + by.Z) % 100f) + 100f) % 100f; for (int i = 0; i < waves.Length; i++) waves[i].At += by; for (int i = 0; i < traces.Length; i++) traces[i].At += by; for (int i = 0; i < pieces.Length; i++) pieces[i].Last += by; }
        private void ClearEffects() { Array.Clear(waves, 0, waves.Length); Array.Clear(traces, 0, traces.Length); Array.Clear(pieces, 0, pieces.Length); Array.Clear(vented, 0, vented.Length); }
    }
}
