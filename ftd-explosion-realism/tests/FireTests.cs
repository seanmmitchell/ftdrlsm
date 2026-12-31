using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static class FireTests
{
    static F4[] Patch(int x0, int x1, int z0, int z1, float y = 1f, float w = 0.8f) { var all = new List<F4>(); for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) all.Add(new F4(x, y, z, w)); return [.. all]; }
    static readonly V3 far = new(40, 12, -15);
    static void Tell(Stage s, F4[] cells, float seconds, V3 speed = default, float sea = -1e6f, int hull = 1) { for (float t = 0; t < seconds; t += 1f / 30f) { s.Burns(hull, cells, cells.Length, Pose.Level(default), speed, sea); s.Step(1f / 30f, far); } }

    public static void Run(GpuDevice g)
    {
        Test("fire: grows, is drawn, and goes out by itself when nobody speaks of it any more", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); Check(!s.Alive, "alive without a fire"); var patch = Patch(-2, 2, -2, 2); Tell(s, patch, 0.1f); s.Fill(p); Tell(s, patch, 3f); s.Fill(p); Check(s.Alive && p.HearthCount > 0 && p.FlameCount > 0, $"{p.HearthCount} hearths, {p.FlameCount} flames after 3 s"); Check(p.LampCount > 0, "it gives no light");
            float high = 0; for (int i = 0; i < p.FlameCount; i++) high = MathF.Max(high, p.Flames[i].At.W); Note($"25 blocks burn {high:0.0} m high"); Check(high is > 4f and < 12f, "odd height"); Check(p.HearthCount <= 4, "one patch makes more than its cubes");
            float t = 0; while (s.Alive && t < 60) { s.Step(1f / 30f, far); s.Fill(p); t += 1f / 30f; } Note($"gone {t:0.0} s later, smoke and all"); Check(!s.Alive && s.FiresKnown == 0, "never ends"); Check(p.HearthCount == 0, "still drawn");
        });

        Test("fire: no quality draws more than its ceiling, whatever burns", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var l = Limits.For(q); var s = new Stage(l); var p = new Picture(); s.Step(0, far); var all = Patch(-60, 60, -60, 60).Where((_, i) => i % 7 == 0).ToArray();
                for (int k = 0; k < 90; k++) { for (int hull = 1; hull < 5; hull++) s.Burns(hull, all, all.Length, Pose.Level(new V3(hull * 150, 0, 0)), default, -1e6f); s.Step(1f / 30f, far); s.Fill(p); Check(p.HearthCount <= l.Hearths && p.FlameCount <= p.HearthCount * Limits.MostFlames && p.EmitterCount <= Limits.MostEmitters, $"{q}: {p.HearthCount} hearths, {p.FlameCount} flames, {p.EmitterCount} emitters"); }
                Check(p.HearthCount == l.Hearths, $"{q}: only {p.HearthCount} of {l.Hearths} in use"); var places = new HashSet<(float, float)>();
                for (int i = 0; i < p.HearthCount; i++) { var h = p.Hearths[i]; Check(places.Add((h.Place.X, h.Place.Y)), $"{q}: two share a place in the volume"); Check(h.Low.X < h.High.X && h.Low.Y < h.High.Y && h.Low.Z < h.High.Z, $"{q}: box turned inside out"); Check(i == 0 || (p.Hearths[i - 1].At.Xyz - far).Length >= (h.At.Xyz - far).Length - 0.01f, $"{q}: not from far to near"); Check((int)h.Low.W + (int)h.High.W <= p.FlameCount, $"{q}: flames out of range"); }
            }
        });

        Test("fire: bad numbers from the game do no harm", () =>
        {
            var s = new Stage(Limits.For(Quality.Medium)); var p = new Picture(); s.Step(0, far); F4[] bad = [new(float.NaN, 0, 0, 1), new(0, float.PositiveInfinity, 0, 1), new(0, 0, 0, float.NaN), new(0, 0, 0, -1), new(1e30f, 0, 0, 1), new(0, 0, 0, 1e20f)];
            Tell(s, bad, 0.5f); Check(s.FiresKnown == 0, "took one of them"); s.Burns(0, Patch(0, 1, 0, 1), 4, Pose.Level(default), default, 0); s.Burns(-3, Patch(0, 1, 0, 1), 4, Pose.Level(default), default, 0); s.Step(0.1f, far); Check(s.FiresKnown == 0, "took a hull that cannot be");
            Tell(s, Patch(0, 1, 0, 1), 1f, new V3(float.NaN, 0, 0)); s.Fill(p); Tell(s, Patch(0, 1, 0, 1), 1f, new V3(float.NaN, 0, 0)); s.Fill(p); for (int i = 0; i < p.HearthCount; i++) Check((p.Hearths[i].Low.Xyz + p.Hearths[i].High.Xyz + p.Hearths[i].Way.Xyz).Finite, "speed without a number got through"); Check(p.HearthCount > 0, "nothing burns");
        });

        Test("fire: moves with a jump of the game's coordinates, and makes no memory", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); var patch = Patch(-3, 3, -3, 3); Tell(s, patch, 0.2f); s.Fill(p); Tell(s, patch, 2f); s.Fill(p); var was = p.Hearths[0]; var by = new V3(-500, 3, 250); s.Shift(by); s.Step(0f, far + by); s.Fill(p); var now = p.Hearths[0];
            Check((now.At.Xyz - was.At.Xyz - by).Length < 0.01f && (now.Low.Xyz - was.Low.Xyz - by).Length < 0.01f, "left behind"); var pose = Pose.Level(by);
            for (int k = 0; k < 60; k++) { s.Burns(1, patch, patch.Length, pose, default, -1e6f); s.Step(1f / 60f, far + by); s.Fill(p); } long before = GC.GetAllocatedBytesForCurrentThread(); for (int k = 0; k < 120; k++) { s.Burns(1, patch, patch.Length, pose, default, -1e6f); s.Step(1f / 60f, far + by); s.Fill(p); } Check(GC.GetAllocatedBytesForCurrentThread() == before, $"{GC.GetAllocatedBytesForCurrentThread() - before} bytes in 120 frames");
        });

        Test("fire: a hole that a blast tore burns on for a while, then goes out", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); int id = s.Begin(Rig.Blast(3, 4, 0, 9, medium: Medium.Air, contact: Contact.Inside)); s.Step(0.05f, far); s.Open(id, [new Vent { At = new V3(6.5f, 4, 0), Normal = new V3(1, 0, 0), Area = 9, Fresh = 9, Distance = 4 }], 1, Pose.Level(default)); float first = -1, last = -1, t = 0;
            for (; t < 40; t += 1f / 30f) { s.Follow(id, Pose.Level(default), default); s.Step(1f / 30f, far); s.Fill(p); if (p.HearthCount > 0) { if (first < 0) first = t; last = t; } } Note($"flames from {first:0.0} to {last:0.0} s"); Check(first is >= 0 and < 2f, "no flames"); Check(last is > 3f and < 20f, "wrong length");
        });

        Test("fire: picture is finite, is seen, and nothing is left of it afterwards", () =>
        {
            foreach (var q in new[] { Quality.Low, Quality.High })
            {
                using var r = new Rig(g, q) { Eye = new(16, 8, -9), Look = new(0, 4, 0) }; r.Step(); var patch = Patch(-3, 3, -3, 3); float covers = 0; void Burn(float seconds) { for (float t = 0; t < seconds; t += 1f / 30f) { r.Stage.Burns(1, patch, patch.Length, Pose.Level(default), default, 0f); r.Step(1f / 30f); } }
                Burn(1.5f); var now = r.Pixels(); var empty = r.Empty(); int n = 0; for (int i = 0; i < now.Length; i += 4) { for (int c = 0; c < 3; c++) Check(now[i + c] >= -0.0005f && now[i + c] < 16f, $"{q}: value {now[i + c]}"); if (now[i] - empty[i] > 0.25f && now[i] > now[i + 2] * 1.5f) n++; } covers = n * 4f / now.Length; Note($"{q}: flames cover {covers:P1}"); Check(covers > 0.03f, $"{q}: no flames to see");
                float left = 0; while (r.Stage.Alive && left < 60) { r.Step(1f / 15f); left += 1f / 15f; } r.Step(); var end = r.Bytes(); r.Background(); Check(end.AsSpan().SequenceEqual(r.Bytes()), $"{q}: something is left");
            }
        });

        Test("fire: nothing burns under water", () =>
        {
            using var r = new Rig(g, Quality.Medium) { Eye = new(16, 8, -9), Look = new(0, 0, 0) }; r.Step(); var patch = Patch(-3, 3, -3, 3, y: -22f); for (int k = 0; k < 45; k++) { r.Stage.Burns(1, patch, patch.Length, Pose.Level(default), default, 0f); r.Step(1f / 30f); } var (most, _) = Rig.Differ(r.Pixels(), r.Empty(), r.Colour.Width, 4); Check(most < 0.02f, $"differs by {most}");
        });

        Test("foam: lies on the sea and not on a deck as low as the waves", () =>
        {
            using var r = new Rig(g, Quality.Medium) { Eye = new(14, 16, -8), Look = new(0, 0, 0) }; r.Stage.Begin(Rig.Blast(0, 0.5f, 0, 6)); r.Run(5f, 1f / 30f); float Foam(bool deck)
            {
                r.Pass(0f); r.Stage.Fill(r.Picture); r.Describe(); r.Background(); if (deck) r.Blasts.KeepSolid(GpuDevice.TargetOf(r.Colour, r.Depth)); r.G.Unbind(); int clouds = r.Picture.MarkCount; Check(clouds > 0, "no foam to test with"); r.Picture.Frame.March.W = 0; r.Blasts.Render(r.Picture, GpuDevice.TargetOf(r.Colour, r.Depth)); r.G.Unbind(); var p = r.Pixels(); var e = r.Empty(); float sum = 0; for (int i = 0; i < p.Length; i += 4) sum += MathF.Abs(p[i] - e[i]); return sum;
            }
            float sea = Foam(false), solid = Foam(true); Note($"difference {sea:0} on the sea, {solid:0} where the same place is solid"); Check(sea > 20f, "no foam on the sea"); Check(solid < sea * 0.35f, "foam on what is solid");
        });

        Test("foam: stays whole on waves as steep as a storm makes them", () =>
        {
            float Foam(float waves, bool known)
            {
                using var r = new Rig(g, Quality.Medium, 320, 200) { Eye = new(14, 20, -8), Look = new(0, 0, 0), Waves = waves }; r.Stage.Begin(Rig.Blast(0, 0.5f, 0, 6)); for (int k = 0; k < 150; k++) r.Pass(1f / 30f); r.Stage.Fill(r.Picture); r.Describe(); if (known) { r.G.ClearDepth(r.Depth, 0f); r.Blasts.KeepSolid(GpuDevice.TargetOf(r.Colour, r.Depth)); }
                r.Background(); r.Picture.Frame.March.W = 0; r.Blasts.Render(r.Picture, GpuDevice.TargetOf(r.Colour, r.Depth)); r.G.Unbind(); var p = r.Pixels(); var e = r.Empty(); float sum = 0; for (int i = 0; i < p.Length; i += 4) sum += MathF.Abs(p[i] - e[i]); return sum;
            }
            float flat = Foam(0f, true), storm = Foam(3f, true), blind = Foam(3f, false); Note($"foam {flat:0} on a flat sea, {storm:0} on waves, {blind:0} on waves when it is not known what is solid"); Check(flat > 20f, "no foam"); Check(storm > flat * 0.75f, "holes in the foam where a triangle is steep");
        });

        Test("sea: the ring wave never puts the sky onto a crest", () =>
        {
            using var r = new Rig(g, Quality.Medium, 320, 200) { Eye = new(26, 1.5f, -12), Look = new(0, 1.5f, 0), Waves = 3f }; r.Stage.Begin(Rig.Blast(0, 0.5f, 0, 12)); int most = 0, moved = 0;
            for (int k = 1; k <= 90; k++)
            {
                r.Pass(1f / 30f); if (k % 15 != 0) continue; r.Stage.Fill(r.Picture); r.Describe(); r.G.ClearDepth(r.Depth, 0f); r.Blasts.KeepSolid(GpuDevice.TargetOf(r.Colour, r.Depth)); r.Background(); r.Picture.Frame.March.W = 0; r.Blasts.Render(r.Picture, GpuDevice.TargetOf(r.Colour, r.Depth)); r.G.Unbind();
                var p = r.Pixels(); var e = r.Empty(); int wrong = 0; bool Sky(float[] c, int i) => c[i + 2] > 0.45f && c[i + 2] - c[i] > 0.18f; for (int i = 0; i < p.Length; i += 4) { if (!Sky(e, i) && Sky(p, i)) wrong++; if (MathF.Abs(p[i] - e[i]) > 0.02f) moved++; } most = Math.Max(most, wrong);
            }
            Note($"{most} pixels of sky on the water, {moved} pixels of the sea changed"); Check(moved > 500, "no ring wave"); Check(most <= 3, "sky on the water");
        });
    }
}
