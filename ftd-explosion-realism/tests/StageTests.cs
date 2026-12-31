using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

/// <summary>The part of the stage that needs no GPU.</summary>
static class StageTests
{
    static readonly V3 eye = new(40, 12, -15); static readonly Vent[] side = [new Vent { At = new V3(6.5f, 2, 0), Normal = new V3(1, 0, 0), Area = 9, Fresh = 9, Distance = 4 }];
    static Stage New(Quality q = Quality.High) { var s = new Stage(Limits.For(q)); s.Step(0f, eye); return s; }

    public static void Run()
    {
        Test("stage: a frame allocates nothing, whatever happens in it", () =>
        {
            var s = New(); var p = new Picture(); int id = 0; long spent = 0;
            for (int i = 0; i < 700; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                if (i % 5 == 0) s.Begin(Rig.Blast(i % 37 - 18, i % 13 - 4, i % 29 - 14, 1f + i % 16, (uint)i)); if (i % 40 == 0) id = s.Begin(Rig.Blast(3, 2, 0, 8, (uint)i, Medium.Air, Contact.Inside)); if (i % 40 == 6) s.Open(id, side, 1, Pose.Level(default)); if (i % 40 == 2) s.Grow(id, 14f, Cause.Magazine);
                if (s.Going(id)) s.Follow(id, Pose.Level(new V3(0, 0, i * 0.1f)), new V3(0, 0, 6)); s.Trail(new V3(i * 0.1f, 9, 0), new V3(5, 5, 0), 1f, 0.5f); if (i % 90 == 0) s.Shift(new V3(100, 0, -50)); if (i % 90 == 45) s.Shift(new V3(-100, 0, 50));
                s.Step(1f / 60f, eye); s.Fill(p); if (i > 200) spent += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Check(spent == 0, $"{spent} bytes in 500 frames");
        });

        Test("stage: a quiet time before a blast is not played back in its first picture", () =>
        {
            float First(float quiet) { var s = New(); var p = new Picture(); s.Begin(Rig.Blast(0, 9, 0, 9)); for (int i = 0; i < 1200; i++) s.Step(1f / 60f, eye); s.Fill(p); Check(!s.Alive, "the first blast never ended"); for (float t = 0; t < quiet; t += 1f / 60f) s.Step(1f / 60f, eye); s.Begin(Rig.Blast(0, 9, 0, 9)); s.Step(1f / 60f, eye); s.Fill(p); return p.Frame.Step.X; }
            float at = First(0f), after = First(5f); Note($"the first picture covers {at:F3} s at once and {after:F3} s after 5 quiet seconds"); Check(after < 0.05f, $"the gas would move by {after:F2} s at once");
        });

        Test("stage: births wait while no picture is taken", () =>
        {
            // Dust and spray that a wave kicks up (Shape.Kick) is counted apart: it is born on what the depth of a picture shows, so without one there is nowhere to put it.
            (int parcels, int kicked, int sparks, int dropped) Births(bool every)
            {
                var s = New(); var p = new Picture(); int parcels = 0, kicked = 0, sparks = 0; int id = s.Begin(Rig.Blast(3, 2, 0, 8, 1, Medium.Air, Contact.Inside)); s.Begin(Rig.Blast(0, 30, 0, 6, 2)); s.Open(id, side, 1, Pose.Level(default));
                for (int i = 0; i < 20; i++) { s.Step(1f / 60f, eye); if (every || i == 19) { s.Fill(p); int k = 0; for (int e = 0; e < p.EmitterCount; e++) if (p.Emitters[e].Shape == Shape.Kick) k += (int)p.Emitters[e].Count; kicked += k; parcels += p.ParcelBirths - k; sparks += p.SparkBirths; } } return (parcels, kicked, sparks, s.Dropped);
            }
            var a = Births(true); var b = Births(false); Note($"a picture every frame: {a.parcels} parcels, {a.sparks} sparks; one after 20 frames: {b.parcels} and {b.sparks}, dropped {b.dropped}. Kicked up: {a.kicked} and {b.kicked}");
            Check(a.parcels > 0 && a.sparks > 0, "nothing was born at all"); Check(b.dropped == 0, $"{b.dropped} dropped"); Check(b.parcels >= a.parcels * 0.98f && b.sparks >= a.sparks * 0.98f, "births were lost");
            var late = New(); var q = new Picture(); late.Begin(Rig.Blast(0, 9, 0, 9, cause: Cause.Magazine)); /* a shell of this size is shown too small for a wave */ for (int i = 0; i < 4; i++) late.Step(1f / 60f, eye); late.Fill(q); Check(q.Emitters.Take(q.EmitterCount).Any(e => e.Shape == Shape.Kick), "the wave kicked up nothing in the first picture after a short gap");
        });

        Test("stage: emitters point into the rings, share no slot and no birth, and belong to a living cloud", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var s = New(q); var l = Limits.For(q); var p = new Picture(); var rnd = new Random(4); int id = 0; long lost = 0, all = 0;
                for (int i = 0; i < 300; i++)
                {
                    for (int k = rnd.Next(4); k > 0; k--) s.Begin(Rig.Blast(rnd.Next(-60, 60), rnd.Next(-8, 40), rnd.Next(-60, 60), 0.5f + rnd.NextSingle() * 20f, (uint)i)); if (i % 30 == 0) { id = s.Begin(Rig.Blast(3, 2, 0, 9, 5, Medium.Air, Contact.Inside)); s.Open(id, side, 1, Pose.Level(default)); }
                    s.Step(1f / 60f, eye); s.Fill(p); int parcels = 0, sparks = 0, orphans = 0; var used = new HashSet<uint>(); Check(p.EmitterCount <= Limits.MostEmitters && p.CloudCount <= Limits.MostClouds && p.LampCount <= l.Lamps && p.FrontCount <= l.Fronts && p.MarkCount <= l.Marks, $"{q}: a count is above its ceiling");
                    for (int e = 0; e < p.EmitterCount; e++)
                    {
                        var m = p.Emitters[e]; bool spark = m.Kind >= Kind.Ember; int ring = spark ? l.Sparks : l.Parcels; int births = spark ? p.SparkBirths : p.ParcelBirths; if (spark) sparks += (int)m.Count; else parcels += (int)m.Count; Check(m.Start + m.Count <= births, $"{q}: emitter {e} ends at birth {m.Start + m.Count} of {births}, so its last ones are never born");
                        Check(m.Count > 0 && m.First < ring && m.Count <= ring, $"{q}: emitter {e} takes {m.Count} from {m.First} in a ring of {ring}"); for (uint n = 0; n < m.Count; n++) Check(used.Add((m.First + n) % (uint)ring | (spark ? 1u << 30 : 0u)), $"{q}: two births share a slot in one picture"); for (uint n = 0; n < m.Count; n++) Check(used.Add(m.Start + n | (spark ? 3u : 2u) << 30 | 1u << 29), $"{q}: two emitters claim the same birth");
                        Check(m.At.Xyz.Finite && m.Way.Xyz.Finite && m.Carry.Xyz.Finite && float.IsFinite(m.Speed.X + m.Speed.Y + m.Speed.Z + m.Speed.W + m.Body.X + m.Body.Y + m.Body.Z + m.Body.W + m.Stuff.X + m.Stuff.Y), $"{q}: emitter {e} is not finite"); Check(m.Body.W >= m.Body.Z && m.Body.Z > 0f && m.Body.X > 0f && m.Stuff.Y >= 0f, $"{q}: emitter {e} has life {m.Body.Z} to {m.Body.W}, radius {m.Body.X}, mass {m.Stuff.Y}");
                        Check(m.Cloud < Limits.MostClouds, $"{q}: emitter {e} belongs to cloud {m.Cloud}"); if ((uint)p.Clouds[m.Cloud].Look.Y != m.Stamp || p.Clouds[m.Cloud].Place.W <= 0f) orphans += (int)m.Count;
                    }
                    Check(parcels <= p.ParcelBirths && sparks <= p.SparkBirths, $"{q}: {parcels} parcels and {sparks} sparks listed, {p.ParcelBirths} and {p.SparkBirths} announced"); lost += orphans; all += parcels + sparks;
                }
                Check(lost <= all * 0.05, $"{q}: {lost} of {all} births belong to clouds that are already gone");
            }
        });

        Test("stage: nothing moves while the game is paused", () =>
        {
            var s = New(); var p = new Picture(); s.Begin(Rig.Blast(0, 8, 0, 9)); int id = s.Begin(Rig.Blast(3, 2, 0, 8, 3, Medium.Air, Contact.Inside)); s.Open(id, side, 1, Pose.Level(default)); for (int i = 0; i < 6; i++) { s.Step(1f / 60f, eye); s.Fill(p); }
            var lamps = (Lamp[])s.Lamps.Clone(); var clouds = (Cloud[])p.Clouds.Clone(); var fronts = (Front[])p.Fronts.Clone(); var marks = (Mark[])p.Marks.Clone(); int n = s.LampCount;
            for (int i = 0; i < 40; i++)
            {
                s.Step(0f, eye); s.Fill(p); Check(p.Frame.Step.X == 0f && p.EmitterCount == 0, $"{p.Frame.Step.X} s and {p.EmitterCount} emitters in a paused picture"); Check(s.LampCount == n && s.Alive, "a lamp or everything went out");
                for (int k = 0; k < n; k++) Check(s.Lamps[k].Light.X == lamps[k].Light.X && s.Lamps[k].At.W == lamps[k].At.W, "a lamp changed"); for (int k = 0; k < p.CloudCount; k++) Check(p.Clouds[k].Origin.W == clouds[k].Origin.W && p.Clouds[k].Look.Z == clouds[k].Look.Z, "a cloud aged"); for (int k = 0; k < p.FrontCount; k++) Check(p.Fronts[k].At.W == fronts[k].At.W, "a pressure wave ran on"); for (int k = 0; k < p.MarkCount; k++) Check(p.Marks[k].At.W == marks[k].At.W, "a mark aged");
            }
        });

        Test("stage: Clear ends everything at once, and the stage works again afterwards", () =>
        {
            var s = New(); var p = new Picture(); for (int i = 0; i < 12; i++) s.Begin(Rig.Blast(i * 9, i % 3 * 6, 0, 3 + i, (uint)i)); for (int i = 0; i < 9; i++) { s.Step(1f / 60f, eye); if (i % 2 == 0) s.Fill(p); }
            var stamps = p.Clouds.Take(p.CloudCount).Select(c => c.Look.Y).Where(x => x > 0).ToHashSet(); s.Clear(); Check(!s.Alive && s.LampCount == 0 && s.CloudsInUse == 0 && s.Blasts == 0, "something is still alive"); s.Step(1f / 60f, eye); Check(!s.Alive, "alive again after a step");
            s.Fill(p); Check(p.EmitterCount == 0 && p.ParcelBirths == 0 && p.LampCount == 0 && p.FrontCount == 0 && p.MarkCount == 0 && p.Frame.March.W == 0f && p.Clouds.All(c => c.Place.W == 0f), "the next picture still shows something");
            Check(s.Begin(Rig.Blast(0, 9, 0, 9)) != 0, "a new blast was refused"); s.Step(1f / 60f, eye); s.Fill(p); Check(p.Clouds.Take(p.CloudCount).Count(c => c.Place.W > 0f) == 1 && p.Clouds.Where(c => c.Place.W > 0f).All(c => !stamps.Contains(c.Look.Y)), "the new cloud carries the stamp of an old one, so old parcels would come back");
        });

        Test("stage: sizes and places that are not numbers are refused, and nothing invalid gets through", () =>
        {
            var s = New(); var p = new Picture(); foreach (float bad in new[] { 0f, -3f, float.NaN, float.NegativeInfinity, float.PositiveInfinity }) Check(s.Begin(Rig.Blast(0, 9, 0, bad, 1, Medium.Air)) == 0, $"a blast of size {bad} was taken");
            Check(s.Begin(Rig.Blast(float.NaN, 9, 0, 5, 1, Medium.Air)) == 0 && s.Begin(Rig.Blast(0, float.PositiveInfinity, 0, 5, 1, Medium.Air)) == 0, "a blast nowhere was taken"); Check(!s.Alive, "a refused blast woke the stage");
            Check(s.Begin(Rig.Blast(1e5f, 9, 0, 5)) == 0, "a blast beyond the range was taken"); s.Open(0, side, 1, Pose.Level(default)); s.Open(12345, side, 1, Pose.Level(default)); s.Follow(-1, Pose.Level(default), default); s.Grow(99, 50f, Cause.Fuel); Check(!s.Going(0) && !s.Going(77), "a blast that never was is going on");
        });

        Test("stage: odd numbers in the other fields of a blast do no harm", () =>
        {
            var s = New(); var p = new Picture(); var nan = new V3(float.NaN, 0, 0); s.Begin(Rig.Blast(0, 9, 0, 5) with { Normal = nan }); s.Begin(Rig.Blast(9, 9, 0, 5) with { Carry = nan }); s.Begin(Rig.Blast(0, 9, 30, 5) with { OverSea = float.NaN, OverLand = float.NaN }); s.Begin(Rig.Blast(0, 20, 0, 5) with { Normal = new V3(0, 40, 0) }); s.Begin(Rig.Blast(0, 1, 60, 1e7f));
            int id = s.Begin(Rig.Blast(3, 2, 0, 8, 1, Medium.Air, Contact.Inside)); s.Grow(id, float.NaN, Cause.Fuel); s.Grow(id, float.PositiveInfinity, Cause.Fuel); var many = new Vent[20]; for (int i = 0; i < 20; i++) many[i] = side[0]; many[1].Area = 0f; many[2].Area = float.NaN; many[3].Normal = default; many[4].Normal = nan; s.Open(id, many, 20, Pose.Level(default));
            for (int i = 0; i < 30; i++)
            {
                s.Step(1f / 60f, eye); s.Fill(p); for (int e = 0; e < p.EmitterCount; e++) { var m = p.Emitters[e]; Check(m.At.Xyz.Finite && m.Way.Xyz.Finite && m.Speed.Xyz.Finite && m.Carry.Xyz.Finite && m.Body.Xyz.Finite && m.Stuff.Xyz.Finite, $"step {i}: emitter {e} ({m.Kind}, {m.Shape}) carries an invalid number to the GPU"); Check(m.Count < 1 << 20, "absurd count"); }
                foreach (var c in p.Clouds.Take(p.CloudCount)) Check(c.Origin.Xyz.Finite && float.IsFinite(c.Look.X + c.Tint.W + c.Floor.X + c.Floor.Y), "a cloud carries an invalid number to the GPU"); for (int k = 0; k < p.LampCount; k++) Check(p.Lamps[k].At.Xyz.Finite && p.Lamps[k].Light.Xyz.Finite && float.IsFinite(p.Lamps[k].At.W), "a lamp is not finite");
            }
        });

        Test("stage: every kind of blast ends by itself, and the stage with it", () =>
        {
            foreach (var medium in Enum.GetValues<Medium>()) foreach (float size in new[] { 0.8f, 3f, 9f, 25f })
            {
                var s = New(); var p = new Picture(); s.Begin(Rig.Blast(0, medium == Medium.Deep ? -size : 1, 0, size, 3, medium)); Check(s.Alive, $"{medium} {size} m: not alive after Begin"); float t = 0f; while (s.Alive && t < 200f) { s.Step(1f / 30f, eye); s.Fill(p); t += 1f / 30f; }
                Check(t is > 0.5f and < 120f, $"{medium} {size} m lasted {t:F1} s"); s.Step(1f / 30f, eye); s.Fill(p); Check(p.Frame.March.W == 0f && p.LampCount + p.FrontCount + p.MarkCount + p.EmitterCount == 0, $"{medium} {size} m left something behind");
            }
        });

        Test("stage: a late second explosion wakes its cloud, so its fire is not shown in steps", () =>
        {
            int late = 0;
            for (uint seed = 1; seed < 30; seed++)
            {
                var s = New(); var p = new Picture(); s.Step(0f, new V3(400, 60, 0)); s.Begin(Rig.Blast(0, 30, 0, 40, seed, cause: Cause.Magazine)); int awake = 0;
                for (int i = 0; i < 240; i++)
                {
                    s.Step(1f / 60f, new V3(400, 60, 0)); s.Fill(p); bool built = p.Clouds.Take(p.CloudCount).Any(c => c.Place.W > 0f && c.Build.X >= 0f), pop = i > 95 && p.Emitters.Take(p.EmitterCount).Any(e => e.Kind == Kind.Smoke && e.Stuff.X > 1f);
                    if (pop) { late++; awake = 60; } if (awake-- > 0) Check(built, $"seed {seed}: the grid rests in picture {i}, just after an explosion");
                }
            }
            Check(late > 3, $"only {late} late explosions, so this proves nothing");
        });

        Test("stage: jets start at the vent and follow the craft", () =>
        {
            var s = New(); var p = new Picture(); int id = s.Begin(Rig.Blast(3, 4, 0, 8, 1, Medium.Air, Contact.Inside)); s.Step(1f / 60f, eye); s.Fill(p); Check(p.Emitters.Take(p.EmitterCount).Count(e => e.Kind == Kind.Smoke) == 0, "smoke outside before any opening is known"); Check(s.LampCount > 0, "no flash inside");
            var pose = Pose.Level(new V3(0, 2, 0)); s.Open(id, side, 1, pose); int seen = 0;
            for (int i = 1; i < 12; i++)
            {
                pose.At += new V3(0, 0, 0.5f); s.Follow(id, pose, new V3(0, 0, 30)); s.Step(1f / 60f, eye); s.Fill(p);
                for (int e = 0; e < p.EmitterCount; e++) { var m = p.Emitters[e]; if (m.Kind != Kind.Smoke) continue; seen++; var at = m.At.Xyz + p.Clouds[m.Cloud].Origin.Xyz; var there = pose.Point(side[0].At); Check((at - there).Length < 4f, $"frame {i}: a jet starts at {at.X:F1} {at.Y:F1} {at.Z:F1}, the vent is at {there.X:F1} {there.Y:F1} {there.Z:F1}"); Check(MathF.Abs(m.Carry.Z - 30f) < 1f, $"the jet does not carry the craft's speed: {m.Carry.Z}"); }
            }
            Check(seen >= 5, $"{seen} jets in 11 frames"); Check(s.Going(id), "the blast is over while its jets still blow");
        });

        // The size at which the newest cloud is shown.
        static float Newest(Stage s, Picture p, Blast b, float grow = 0f, Cause cause = Cause.Magazine)
        {
            s.Fill(p); var old = p.Clouds.Select(c => c.Look.Y).ToHashSet(); int id = s.Begin(b); if (grow > 0f) s.Grow(id, grow, cause); s.Step(1f / 60f, eye); s.Fill(p); var made = p.Clouds.Where(c => c.Place.W > 0f && !old.Contains(c.Look.Y)).ToArray(); Check(made.Length > 0, "no new cloud"); return made.Max(c => c.Look.X);
        }
        static void Quiet(Stage s, float seconds) { for (float t = 0f; t < seconds; t += 0.05f) s.Step(0.05f, eye); }

        Test("scale: a shell is shown smaller than its damage, what burns up in one go is not", () =>
        {
            var p = new Picture(); float Of(float size, Cause c) => Newest(New(), p, Rig.Blast(0, 30, 0, size, cause: c)); string all = "";
            foreach (float size in new[] { 2f, 3f, 6f, 10f, 15f, 20f }) { float shown = Of(size, Cause.Shell); all += $" {size}: {shown:F1}"; Check(size <= 3f ? MathF.Abs(shown - size) < 0.01f : shown < size * 0.8f && shown > size * 0.5f, $"a shell of {size} m is shown with {shown:F2} m"); }
            foreach (var c in new[] { Cause.Magazine, Cause.Fuel, Cause.Nuke }) Check(MathF.Abs(Of(15f, c) - 15f) < 0.01f, $"{c} is shown with {Of(15f, c):F2} m instead of 15"); Note("shells" + all);
            Check(MathF.Abs(Newest(New(), p, Rig.Blast(0, 30, 0, 5f), 18f) - 18f) < 0.01f, "a magazine that tells its size later is not shown in full"); float later = Newest(New(), p, Rig.Blast(0, 30, 0, 5f), 15f, Cause.Shell); Check(MathF.Abs(later - Of(15f, Cause.Shell)) < 0.01f, $"a shell that tells its size later is shown with {later:F2} m");
        });

        Test("scale: shells shrink in a long fight, a magazine in it does not, and quiet brings them back", () =>
        {
            var s = New(Quality.Ultra); var p = new Picture(); float first = Newest(s, p, Rig.Blast(0, 30, 0, 10)); Quiet(s, 0.12f); float last = first;
            for (int i = 1; i < 40; i++) { var b = Rig.Blast(i * 7 % 50 - 25, 30 + i * 11 % 40, i * 17 % 60 - 30, 10, (uint)i); s.Begin(b); last = s.Crowding; Quiet(s, 0.12f); } Note($"alone {first:F2} m, after 40 in 5 s {last:P0} of that"); Check(last is >= 0.399f and < 0.5f, $"{last:P0} is left in the crowd");
            float far = Newest(s, p, Rig.Blast(900, 30, 0, 10)); Check(far > first * 0.95f, $"a fight 900 m away shrinks a shell to {far:F2} m"); var by = new V3(5000, 0, -2000); s.Shift(by); s.Begin(Rig.Blast(0, 30, 0, 10) with { At = new V3(0, 30, 0) + by }); Check(s.Crowding <= 1f && s.Crowding < 0.6f, "the crowd stayed behind when the origin moved"); s.Shift(new V3(-by.X, 0, -by.Z));
            float magazine = Newest(s, p, Rig.Blast(0, 90, 0, 16, 77, cause: Cause.Magazine)); Check(magazine > 15.9f, $"the magazine is shown with {magazine:F2} m instead of 16"); Quiet(s, 25f); float after = Newest(s, p, Rig.Blast(0, 30, 0, 10)); Check(after > first * 0.98f, $"{after:F2} m after 25 quiet seconds");
        });

        Test("scale: pieces are still thrown by the true size of a blast", () =>
        {
            var s = New(); var g = new Gusts(); s.Begin(Rig.Blast(0, 9, 0, 10)); s.Step(1f / 60f, eye); s.Blowing(g, 1f); Check(g.Count == 1 && g.List[0].Size == 10f, $"{g.List[0].Size} m");
        });

        Test("scale: many blasts at once share one light, and a small one flashes less", () =>
        {
            float Light(int n, float size, Cause c = Cause.Shell, float intensity = 1f) { var l = Limits.For(Quality.Ultra); l.Intensity = intensity; var s = new Stage(l); s.Step(0f, eye); for (int i = 0; i < n; i++) s.Begin(Rig.Blast(i * 13, 20, i * 7, size, (uint)i, cause: c)); s.Step(1f / 240f, eye); Check(n < 8 || s.LampCount == 8, "too few lamps for this test"); return s.Lamps.Take(s.LampCount).Sum(x => MathF.Max(x.Light.X, x.Light.Y)); }
            float one = Light(1, 16, Cause.Magazine), ten = Light(10, 16, Cause.Magazine), shells = Light(10, 10), small = Light(1, 2), dim = Light(10, 16, Cause.Magazine, 0.5f); Note($"one large {one:F1}, ten {ten:F1}, ten shells {shells:F1}, a small one {small:F1}, ten at half intensity {dim:F1}");
            Check(one > 8f && ten <= 11.21f && shells <= 11.21f && dim <= 5.61f, "too much light, or too little for one"); Check(small < one * 0.45f, "a small blast flashes like a large one");
        });

        Test("scale: blasts do not dim a ship that burns", () =>
        {
            float Fire(int blasts) { var s = New(Quality.Ultra); var on = Enumerable.Range(0, 9).Select(i => new F4(i % 3, 6, i / 3, 1f)).ToArray(); for (int i = 0; i < 120; i++) { s.Burns(1, on, on.Length, Pose.Level(default), default, 0f); if (i == 118) for (int k = 0; k < blasts; k++) s.Begin(Rig.Blast(40 + k * 9, 20, 0, 16, (uint)k, cause: Cause.Magazine)); s.Step(1f / 60f, eye); } int n = 0; float all = 0f; for (int i = 0; i < s.LampCount; i++) if (s.Lasting[i]) { n++; all += s.Lamps[i].Light.X; } Check(n > 0, "the fire has no lamp"); return all; }
            float alone = Fire(0), beside = Fire(5); Note($"{alone:F2} alone, {beside:F2} beside five blasts"); Check(MathF.Abs(alone - beside) < 0.01f, "its light changed");
        });

        Test("scale: Intensity makes every blast smaller or larger", () =>
        {
            float Of(float intensity, Cause c) { var l = Limits.For(Quality.High); l.Intensity = intensity; var s = new Stage(l); s.Step(0f, eye); return Newest(s, new Picture(), Rig.Blast(0, 30, 0, 12, cause: c)); }
            foreach (var c in new[] { Cause.Shell, Cause.Magazine }) foreach (float x in new[] { 0.25f, 0.5f, 1.5f }) Check(MathF.Abs(Of(x, c) / Of(1f, c) - x) < 0.01f, $"{c} at {x} is {Of(x, c) / Of(1f, c):F2} of the usual");
        });

        Test("scale: Intensity and Amount count from the next blast on when they change in a fight", () =>
        {
            var l = Limits.For(Quality.High); var s = new Stage(l); s.Step(0f, eye); int Births() { var p = new Picture(); s.Fill(p); int n = 0; for (int i = 0; i < p.EmitterCount; i++) n += (int)p.Emitters[i].Count; return n; }
            float full = Newest(s, new Picture(), Rig.Blast(0, 30, 0, 12, cause: Cause.Magazine)); l.Intensity = 0.5f; float half = Newest(s, new Picture(), Rig.Blast(400, 30, 0, 12, cause: Cause.Magazine)); Check(MathF.Abs(half / full - 0.5f) < 0.01f, $"{full:F1} m, then {half:F1} m");
            int Count(float amount) { l = Limits.For(Quality.High); s = new Stage(l); s.Step(0f, eye); l.Amount = amount; s.Begin(Rig.Blast(0, 30, 0, 12)); s.Step(1f / 60f, eye); return Births(); } int few = Count(0.5f), many = Count(2f); Check(many > few * 2, $"{few} bits at 0.5, {many} at 2");
        });

        Test("stage: a shift moves clouds, lamps, waves and marks, and nothing else", () =>
        {
            Stage One() { var s = New(); s.Begin(Rig.Blast(0, 8, 0, 9)); s.Begin(Rig.Blast(30, 0.5f, 0, 9)); for (int i = 0; i < 5; i++) s.Step(1f / 60f, eye); return s; }
            var a = One(); var b = One(); var by = new V3(1000, 20, -3000); b.Shift(by); var p = new Picture(); var q = new Picture(); a.Fill(p); b.Fill(q); static bool Near(V3 x, V3 y) => (x - y).Length < 0.01f;
            for (int i = 0; i < p.CloudCount; i++) if (p.Clouds[i].Place.W > 0f) Check(Near(p.Clouds[i].Origin.Xyz + by, q.Clouds[i].Origin.Xyz) && MathF.Abs(p.Clouds[i].Floor.Y - q.Clouds[i].Floor.Y) < 0.01f, "a cloud"); for (int i = 0; i < p.LampCount; i++) Check(Near(p.Lamps[i].At.Xyz + by, q.Lamps[i].At.Xyz), "a lamp"); for (int i = 0; i < p.FrontCount; i++) Check(Near(p.Fronts[i].At.Xyz + by, q.Fronts[i].At.Xyz), "a pressure wave"); for (int i = 0; i < p.MarkCount; i++) Check(Near(p.Marks[i].At.Xyz + by, q.Marks[i].At.Xyz), "a mark");
            for (int e = 0; e < p.EmitterCount; e++) Check(Near(p.Emitters[e].At.Xyz, q.Emitters[e].At.Xyz), "births moved although they are relative to their cloud"); Check(p.EmitterCount == q.EmitterCount && a.CloudsInUse == b.CloudsInUse, "counts differ");
        });
    }
}
