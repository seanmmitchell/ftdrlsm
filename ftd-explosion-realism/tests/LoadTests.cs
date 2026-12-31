using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

/// <summary>A hundred blasts a second for three seconds. It never happens, but the ceilings have to hold.</summary>
static class LoadTests
{
    static Blast Next(Random rnd, int n) { float size = MathF.Pow(rnd.NextSingle(), 2.5f) * 18f + 0.8f; int kind = rnd.Next(5); return Rig.Blast(rnd.NextSingle() * 240 - 120, kind == 0 ? 0.5f : kind == 1 ? -3f : 4f + rnd.NextSingle() * 40f, rnd.NextSingle() * 240 - 60, size, (uint)n, cause: (Cause)rnd.Next(4)); }

    public static void Run(GpuDevice g)
    {
        foreach (var quality in Enum.GetValues<Quality>())
        {
            var q = quality;
            Test($"load, {q}: 300 blasts in 3 s run without an error and leave sound pictures", () =>
            {
                using var r = new Rig(g, q, 96, 60) { Eye = new(0, 30, -70), Look = new(0, 15, 60) }; var rnd = new Random(9); float owed = 0; int n = 0;
                for (int i = 0; i < 90; i++) { for (owed += 100f / 30f; owed >= 1f; owed--) r.Stage.Begin(Next(rnd, n++)); r.Step(1f / 30f); if (i % 15 != 14) continue; foreach (float v in r.Pixels()) Check(v >= -0.0005f && v < 1000f, $"value {v} at step {i}"); } // half the frames of the game, for the sake of time. Many sparks on one pixel add up, hence the high limit
                Note($"{r.Stage.CloudsInUse} of {r.Limits.Clouds} clouds in use, {r.Stage.Dropped} dropped"); Check(g.RemovedReason == 0, "the device was lost");
            });

            Test($"load, {q}: every cloud gets its grid in time and the scratch buffer is never shared", () =>
            {
                var (first, later, over) = Drive(q, (_, _, _) => { }); Note($"longest wait for the first grid {first:F2} s, for a new one {later:F2} s"); Check(over == "", over); Check(first <= 0.25f, $"a new cloud waited {first:F2} s for its first grid, until then it cannot be seen"); Check(later <= 1.5f, $"a cloud kept an old grid for {later:F2} s");
            });

            Test($"load, {q}: births do not overwrite what was born a moment ago", () =>
            {
                var l = Limits.For(q); var parcels = new (float born, float dies, uint tag)[l.Parcels]; var sparks = new (float born, float dies, uint tag)[l.Sparks]; int lostParcels = 0, lostSparks = 0, births = 0, bornSparks = 0;
                Drive(q, (p, time, dt) =>
                {
                    for (int e = 0; e < p.EmitterCount; e++)
                    {
                        var m = p.Emitters[e]; bool spark = m.Kind >= Kind.Ember; var ring = spark ? sparks : parcels; if (spark) bornSparks += (int)m.Count; else births += (int)m.Count;
                        for (uint k = 0; k < m.Count; k++) { ref var o = ref ring[(m.First + k) % ring.Length]; var c = p.Clouds[o.tag & 255]; if (o.dies > 0f && time - o.born < 0.7f && c.Place.W > 0f && (uint)c.Look.Y == o.tag >> 8) { if (spark) lostSparks++; else lostParcels++; } o = (time, time + m.Body.Z, m.Cloud | m.Stamp << 8); }
                    }
                });
                Note($"younger than 0.7 s and overwritten: {lostParcels} of {births} parcels, {lostSparks} of {bornSparks} sparks"); Check(births > 1000 && lostParcels <= births * 0.01f && lostSparks <= bornSparks * 0.02f, "new blasts eat each other");
            });

            Test($"load, {q}: late blasts still get parcels when many went before", () =>
            {
                var early = new List<int>(); var late = new List<int>(); Drive(q, (p, time, _) => { if (time is < 0.25f or > 2f and < 3f) (time < 1f ? early : late).Add(p.ParcelBirths); }); double a = early.Sum() / 0.25, b = late.Sum(); Note($"{a:F0} parcels a second at first, {b:F0} in the third second"); Check(b > 0.02 * Limits.For(q).Parcels, "the ring stays full, so later blasts have no smoke or fire");
            });

            Test($"load, {q}: the steps of all view rays stay within the budget at 2560 x 1440", () =>
            {
                // Counted on a coarse raster of view rays against the real boxes. A cloud that fills the picture must cost no more than the budget.
                using var r = new Rig(g, q, 96, 60) { Eye = new(0, 22, -40), Look = new(0, 20, 40) }; var rnd = new Random(3); const int W = 2560, H = 1440; double most = 0, budget = r.Limits.RayBudget; int fewest = 99;
                for (int i = 0; i < 6; i++) r.Stage.Begin(Rig.Blast(i * 7 - 18, 18 + i % 3 * 6, i * 5 - 10, i < 3 ? 16 : 9, (uint)i)); for (int i = 0; i < 24; i++) { if (i % 3 == 0) r.Stage.Begin(Next(rnd, i)); r.Step(1f / 30f); } r.Resize(W, H); r.Step(1f / 60f); r.Step(1f / 60f); // the second picture knows the size
                var b = g.ReadBack(r.Blasts.Boxes, 16); V3 Corner(int i) => new(BitConverter.ToSingle(b, i * 16), BitConverter.ToSingle(b, i * 16 + 4), BitConverter.ToSingle(b, i * 16 + 8)); int shown = (int)r.Picture.Frame.March.W; Vector3 f = Vector3.Normalize(r.Look - r.Eye), right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, f)), up = Vector3.Cross(f, right);
                for (int k = 0; k < shown; k++)
                {
                    int slot = (int)r.Picture.Clouds[k].Build.Z; var c = r.Picture.Clouds[slot]; var low = Corner(slot * 2) + c.Origin.Xyz; var high = Corner(slot * 2 + 1) + c.Origin.Xyz; if (high.X <= low.X) continue; int hits = 0; fewest = Math.Min(fewest, (int)c.Build.Y);
                    for (int y = 0; y < 36; y++) for (int x = 0; x < 64; x++) { var d = f + right * ((x + 0.5f) / 32 - 1) * (W / (2.1f * H)) + up * (1 - (y + 0.5f) / 18) / 2.1f; float near = 0f, far = 1e9f; Slab(r.Eye.X, d.X, low.X, high.X); Slab(r.Eye.Y, d.Y, low.Y, high.Y); Slab(r.Eye.Z, d.Z, low.Z, high.Z); if (near < far) hits++; void Slab(float e, float v, float a, float z) { if (MathF.Abs(v) < 1e-6f) v = 1e-6f; float s = (a - e) / v, t = (z - e) / v; near = MathF.Max(near, MathF.Min(s, t)); far = MathF.Min(far, MathF.Max(s, t)); } }
                    most += hits / (64.0 * 36) * (W / r.Limits.Divide) * (H / r.Limits.Divide) * c.Build.Y / 1e6;
                }
                Note($"{shown} clouds, up to {most:F1} million steps, budget {budget:F0}, fewest steps per ray {fewest}"); Check(shown > 0, "no cloud was drawn"); Check(most <= budget * 1.25 || fewest <= 8, "above the budget although steps could still shrink"); Check(fewest >= 8, $"only {fewest} steps per ray");
            });
        }

        foreach (var quality in new[] { Quality.Medium, Quality.High })
        {
            var q = quality;
            Test($"load, {q}: in a heavy fight, ten blasts of 5 m a second, every blast has fire and smoke", () =>
            {
                var s = new Stage(Limits.For(q)); var p = new Picture(); var eye = new V3(0, 30, -70); var rnd = new Random(6); int least = int.MaxValue, first = 0; s.Step(0f, eye);
                for (int i = 0; i < 720; i++) { if (i % 6 == 0) s.Begin(Rig.Blast(rnd.NextSingle() * 200 - 100, 15 + rnd.NextSingle() * 30, rnd.NextSingle() * 200 - 60, 5f, (uint)i)); s.Step(1f / 60f, eye); s.Fill(p); if (i % 6 != 0) continue; if (i == 0) first = p.ParcelBirths; least = Math.Min(least, p.ParcelBirths); }
                Note($"{first} parcels for the first blast, {least} for the poorest within 12 s"); Check(least >= Math.Min(60, first / 5), $"a blast got {least} parcels");
            });
        }

        Test("load: distant clouds are drawn before near ones, each once, and only after their first grid", () =>
        {
            Drive(Quality.High, (p, _, _) =>
            {
                float last = float.MaxValue; var seen = new HashSet<int>(); var eye = new V3(0, 30, -70); for (int k = 0; k < (int)p.Frame.March.W; k++) { int slot = (int)p.Clouds[k].Build.Z; var c = p.Clouds[slot]; Check(c.Place.W > 0f && seen.Add(slot), $"slot {slot} is drawn twice or not in use"); float d = (c.Origin.Xyz - eye).Length; Check(d <= last + 0.01f, "a far cloud is drawn over a near one"); last = d; }
            });
        });
    }

    /// <summary>Three seconds of it without a GPU, then five quiet ones. Returns the longest waits for a first and for a later grid, and what went wrong with the scratch buffer.</summary>
    static (float first, float later, string over) Drive(Quality q, Action<Picture, float, float> each)
    {
        var l = Limits.For(q); var s = new Stage(l); var p = new Picture(); var eye = new V3(0, 30, -70); var rnd = new Random(9); int n = 0; float owed = 0, first = 0, later = 0, dt = 1f / 60f; string over = ""; var stamp = new float[Limits.MostClouds]; var since = new float[Limits.MostClouds]; var had = new bool[Limits.MostClouds]; s.Step(0f, eye);
        for (int i = 0; i < 480; i++)
        {
            for (owed += i < 180 ? 100f * dt : 0f; owed >= 1f; owed--) s.Begin(Next(rnd, n++)); s.Step(dt, eye); s.Fill(p); var taken = new List<(int from, int to)>();
            for (int k = 0; k < p.CloudCount; k++)
            {
                var c = p.Clouds[k]; if (c.Place.W <= 0f) { stamp[k] = 0; continue; } if (c.Look.Y != stamp[k]) { stamp[k] = c.Look.Y; since[k] = 0; had[k] = false; }
                if (c.Build.X >= 0f) { int from = (int)c.Build.X, to = from + (int)(c.Place.W * c.Place.W * c.Place.W); if (to > l.CellsPerPicture) over = $"a grid needs cells {from} to {to} of {l.CellsPerPicture}"; foreach (var t in taken) if (from < t.to && t.from < to) over = "two clouds share cells of the scratch buffer"; taken.Add((from, to)); since[k] = 0; had[k] = true; } else since[k] += dt;
                if (had[k]) later = MathF.Max(later, since[k]); else first = MathF.Max(first, since[k]);
            }
            each(p, i * dt, dt);
        }
        return (first, later, over);
    }
}
