using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static class PlumeTests
{
    static readonly V3 far = new(40, 12, -15);
    /// <summary>Lets one source fly a straight way, or stand still.</summary>
    static V3 Fly(Stage s, int key, V3 from, V3 speed, float seconds, in Smoke smoke, float step = 1f / 60f) { for (float t = 0; t < seconds; t += step) { s.Puff(key, from, speed * -0.03f, smoke); s.Step(step, far); from += speed * step; } return from; }

    public static void Run(GpuDevice g)
    {
        Test("smoke: hangs without a gap behind what flew by, and goes by itself", () =>
        {
            foreach (float speed in new[] { 3f, 40f, 400f })
            {
                var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); Check(!s.Alive, "alive without smoke"); var smoke = Smoke.Rocket(0.45f, 7f); var end = Fly(s, 7, new V3(0, 30, 0), new V3(speed, 0, 0), 2f, smoke); s.Fill(p); Check(s.Alive && p.PuffCount > 0, "nothing smokes");
                float low = 1e9f, high = -1e9f; for (int i = 0; i < p.PuffCount; i++) { var u = p.Puffs[i]; low = MathF.Min(low, MathF.Min(u.A.X, u.B.X)); high = MathF.Max(high, MathF.Max(u.A.X, u.B.X)); if (i > 0) Check((p.Puffs[i - 1].A.Xyz - u.B.Xyz).Length < 1e-3f && (p.Puffs[i - 1].CutA.Xyz - u.CutB.Xyz).Length < 1e-3f, $"{speed} m/s: a gap or a fold at {i}"); Check(MathF.Abs(u.CutA.Xyz.Length - 1) < 0.01f && (u.B.Xyz - u.A.Xyz).Length > 1e-4f, $"{speed} m/s: tube without a length"); }
                Check(low < 3f && high > end.X - speed * 0.05f - 1f, $"{speed} m/s: from {low:0.0} to {high:0.0} m of {end.X:0.0} m"); int most = p.PuffCount; float t = 0; while (s.Alive && t < 60) { s.Step(1f / 30f, far); s.Fill(p); t += 1f / 30f; }
                Note($"{speed} m/s: {most} tubes, gone {t:0.0} s after the last puff"); Check(!s.Alive && s.PlumesKnown == 0 && s.KnotsUsed == 0 && p.PuffCount == 0, $"{speed} m/s: something stays"); Check(t > smoke.Life * 0.8f, $"{speed} m/s: gone too soon");
            }
        });

        Test("smoke: no quality uses more than its ceiling, whatever smokes", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var l = Limits.For(q); var s = new Stage(l); var p = new Picture(); s.Step(0, far); int most = 0;
                for (int k = 0; k < 360; k++) { for (int i = 1; i <= 400; i++) s.Puff(i + k / 60 * 1000, new V3(i % 20 * 15 + k * (i % 7), 20 + k * 0.3f, i / 20 * 15), new V3(0, 3, 0), Smoke.Funnel(0.5f, 1f, 9f, new V3(0.1f, 0.1f, 0.1f))); s.Step(1f / 60f, far); s.Fill(p); most = Math.Max(most, p.PuffCount); Check(s.KnotsUsed <= l.Knots && s.PlumesKnown <= Limits.MostPlumes && p.PuffCount <= l.Knots, $"{q}: {s.KnotsUsed} knots, {s.PlumesKnown} plumes"); }
                Note($"{q}: at most {most} tubes"); Check(most > l.Knots / 3, $"{q}: hardly anything smokes"); float t = 0; while (s.Alive && t < 60) { s.Step(1f / 10f, far); t += 0.1f; } Check(s.KnotsUsed == 0, $"{q}: knots are lost");
            }
        });

        Test("smoke: bad numbers from the game do no harm", () =>
        {
            var s = new Stage(Limits.For(Quality.Medium)); var p = new Picture(); s.Step(0, far); var good = Smoke.Rocket(0.4f, 5f); void Bad(V3 at, V3 gas, Smoke m, int key = 5) { s.Puff(key, at, gas, m); s.Step(1f / 60f, far); Check(s.PlumesKnown == 0, "took it"); }
            Bad(new V3(float.NaN, 0, 0), default, good); Bad(default, new V3(0, float.PositiveInfinity, 0), good); Bad(default, default, good, 0); foreach (float x in new[] { float.NaN, 0f, -1f, 1e9f }) { var m = good; m.Wide = x; Bad(default, default, m); m = good; m.Life = x; Bad(default, default, m); } var n = good; n.Thick = float.NaN; Bad(default, default, n); n = good; n.Rise = float.NaN; Bad(default, default, n);
            for (int k = 0; k < 200; k++) { s.Puff(9, new V3(k % 40 == 0 ? 4000 : k, 5, 0), new V3(k % 3 * 500, 0, 0), good); s.Step(k % 11 == 0 ? 0.5f : 0.01f, far); s.Fill(p); for (int i = 0; i < p.PuffCount; i++) { var u = p.Puffs[i]; Check((u.A.Xyz + u.B.Xyz + u.CutA.Xyz + u.CutB.Xyz).Finite && u.A.W > 0 && u.CutA.W >= 0, "a tube without a number"); Check((u.A.Xyz - u.B.Xyz).Length < 900, "a tube from one end of the world to the other"); } }
        });

        Test("smoke: a source may stand still for as long as it likes, and a pause changes nothing", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); var still = Smoke.Funnel(2f, 1f, 2f, new V3(0.1f, 0.1f, 0.1f)); still.Rise = 0; still.Grow = 0; for (int k = 0; k < 1200; k++) { s.Puff(3, new V3(1, 2, 3), default, still); s.Step(1f / 60f, far); s.Fill(p); } Check(s.PlumesKnown == 1, $"{s.PlumesKnown} plumes from one source");
            Fly(s, 4, new V3(0, 5, 0), new V3(20, 0, 0), 1f, Smoke.Rocket(0.3f, 6f)); s.Fill(p); var was = p.Puffs.Take(p.PuffCount).Select(u => (u.A, u.B)).ToArray(); for (int k = 0; k < 100; k++) s.Step(0f, far); s.Fill(p); Check(was.SequenceEqual(p.Puffs.Take(p.PuffCount).Select(u => (u.A, u.B))), "it moved during the pause");
        });

        Test("smoke: moves with a jump of the game's coordinates, and makes no memory", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); var smoke = Smoke.Rocket(0.4f, 5f); var at = Fly(s, 2, new V3(0, 9, 0), new V3(30, 5, 0), 1.5f, smoke); s.Fill(p); var was = p.Puffs[0]; int count = p.PuffCount; var by = new V3(-700, 2, 300); s.Shift(by); s.Step(0f, far + by); s.Fill(p); Check(p.PuffCount == count && (p.Puffs[0].A.Xyz - was.A.Xyz - by).Length < 0.01f && (p.Puffs[0].RootA.Xyz - was.RootA.Xyz).Length < 1e-4f, "left behind, or its pattern jumped");
            at += by; for (int k = 0; k < 60; k++) { s.Puff(2, at, default, smoke); s.Step(1f / 60f, far); s.Fill(p); at.X += 0.5f; } Check(s.PlumesKnown == 1, "a new plume after the jump"); long least = long.MaxValue; for (int round = 0; round < 3; round++) { long before = GC.GetAllocatedBytesForCurrentThread(); for (int k = 0; k < 120; k++) { s.Puff(2, at, default, smoke); s.Step(1f / 60f, far); s.Fill(p); at.X += 0.5f; } least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before); } Check(least == 0, $"at least {least} bytes in 120 frames"); // the runtime itself makes some now and then
        });

        Test("smoke: does not sink through the sea", () =>
        {
            var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); s.Step(0, far); var smoke = Smoke.Funnel(0.5f, 1f, 8f, new V3(0.1f, 0.1f, 0.1f)); smoke.Rise = -3f; smoke.Floor = 0f; float low = 0; for (int k = 0; k < 480; k++) { s.Puff(3, new V3(0, 2, 0), new V3(6, -2, 0), smoke); s.Step(1f / 60f, far); s.Fill(p); for (int i = 0; i < p.PuffCount; i++) low = MathF.Min(low, p.Puffs[i].A.Y); } Check(low > -0.3f, $"goes down to {low:0.0} m");
        });

        Test("smoke: costs the card nothing while nobody sees it, and is there again at once", () =>
        {
            using var r = new Rig(g, Quality.Medium) { Eye = new(14, 6, 0), Look = new(60, 6, 0) }; var smoke = Smoke.Funnel(0.8f, 1.2f, 8f, new V3(0.05f, 0.05f, 0.05f));
            void Smoking(int n) { for (int k = 0; k < n; k++) { r.Stage.Puff(5, new V3(0, 4, 0), new V3(0, 4, 0), smoke); r.Step(); } }
            Smoking(90); Check(r.Stage.PlumesKnown == 1, "it does not smoke"); Check(r.Blasts.Idle, "the card works for smoke behind the camera"); var now = r.Bytes(); r.Background(); Check(now.AsSpan().SequenceEqual(r.Bytes()), "it shows all the same");
            r.Look = new(0, 8, 0); Smoking(1); Check(!r.Blasts.Idle, "it is in view, but not drawn"); var here = r.Pixels(); var empty = r.Empty(); int seen = 0; for (int i = 1; i < here.Length; i += 4) if (MathF.Abs(here[i] - empty[i]) > 0.03f) seen++; Note($"changes {seen * 400f / here.Length:0.0} % of the picture"); Check(seen * 4f / here.Length > 0.005f, "nothing to see");
        });

        Test("smoke: picture is finite, is seen, and nothing is left of it afterwards", () =>
        {
            foreach (var q in new[] { Quality.Low, Quality.High })
            {
                using var r = new Rig(g, q) { Eye = new(16, 8, -9), Look = new(0, 5, 0) }; r.Step(); for (float t = 0; t < 2.5f; t += 1f / 30f) { r.Stage.Puff(1, new V3(-1, 1, 0), new V3(0, 6, 0), Smoke.Funnel(0.8f, 1.4f, 5f, new V3(0.05f, 0.05f, 0.05f))); r.Stage.Puff(2, new V3(-14 + t * 9, 6, 3), new V3(-2, 0, 0), Smoke.Rocket(0.45f, 6f)); r.Step(1f / 30f); }
                var now = r.Pixels(); var empty = r.Empty(); int dark = 0, seen = 0; for (int i = 0; i < now.Length; i += 4) { for (int c = 0; c < 3; c++) Check(now[i + c] >= -0.0005f && now[i + c] < 16f, $"{q}: value {now[i + c]}"); float d = now[i + 1] - empty[i + 1]; if (MathF.Abs(d) > 0.05f) seen++; if (d < -0.1f) dark++; }
                Note($"{q}: changes {seen * 400f / now.Length:0.0} % of the picture, {dark * 400f / now.Length:0.0} % darker"); Check(seen * 4f / now.Length > 0.01f, $"{q}: hardly to be seen"); float left = 0; while (r.Stage.Alive && left < 60) { r.Step(1f / 15f); left += 1f / 15f; } r.Step(); var end = r.Bytes(); r.Background(); Check(end.AsSpan().SequenceEqual(r.Bytes()), $"{q}: something is left");
            }
        });

        Test("smoke: a blast tears it open, pushes it aside and thins it out", () =>
        {
            // A trail along x, and 0.6 s after the blast: the thickest smoke within 4 m of the middle, how far it lies to the side and how wide it is.
            (float thick, float side, float wide) After(float z, bool blast, Contact contact = Contact.Free, V3 shift = default)
            {
                var s = new Stage(Limits.For(Quality.High)); var p = new Picture(); var smoke = Smoke.Rocket(0.5f, 9f); s.Step(0, far); var end = Fly(s, 7, new V3(-86, 30, 0), new V3(80, 0, 0), 1.5f, smoke); if (blast) { var b = Rig.Blast(0, 30, z, 12, cause: Cause.Magazine); /* a shell of this size is shown smaller */ b.Contact = contact; s.Begin(b); }
                Fly(s, 7, end, new V3(80, 0, 0), 0.3f, smoke); s.Shift(shift); for (int k = 0; k < 18; k++) s.Step(1f / 60f, far + shift); s.Fill(p); float thick = 0, side = 0, wide = 0; int n = 0;
                for (int i = 0; i < p.PuffCount; i++) { var u = p.Puffs[i]; var at = u.A.Xyz - shift; Check(at.Finite && u.A.W > 0f && u.A.W < 60f && u.CutA.W >= 0f, $"piece {i} at {at.X} {at.Y} {at.Z}, {u.A.W} m wide"); if (i > 0) Check((p.Puffs[i - 1].A.Xyz - u.B.Xyz).Length < 1e-3f, $"a gap at {i}"); if (MathF.Abs(at.X) > 4f) continue; thick = MathF.Max(thick, u.CutA.W); side += at.Z; wide = MathF.Max(wide, u.A.W); n++; }
                for (float t = 0; s.Alive && t < 90; t += 1f / 15f) s.Step(1f / 15f, far + shift); Check(!s.Alive && s.KnotsUsed == 0, "something stays"); return (thick, n > 0 ? side / n : 0, wide);
            }
            var calm = After(0, false); var hit = After(0, true); var beside = After(10, true); var moved = After(10, true, shift: new V3(500, 10, -700)); var inside = After(10, true, Contact.Inside);
            Note($"thickness {calm.thick:0.00}, hit {hit.thick:0.00}, beside {beside.thick:0.00}. Pushed {calm.side - beside.side:0.0} m, {beside.wide / calm.wide:0.0} times as wide");
            Check(calm.thick > 0.3f, "no smoke without a blast"); Check(hit.thick < calm.thick * 0.2f, "smoke hangs on where the blast was"); Check(beside.side < calm.side - 3f && beside.side > calm.side - 12f, "not pushed away"); Check(beside.thick < calm.thick * 0.5f && beside.wide > calm.wide * 1.5f, "not dispersed");
            Check(MathF.Abs(moved.side - beside.side) < 0.1f, "a shift of the world changes the push"); Check(MathF.Abs(inside.side - calm.side) < 0.1f, "a blast that is still enclosed pushes");
        });

        Test("smoke: blast after blast uses no more than the ceiling", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var l = Limits.For(q); var s = new Stage(l); var p = new Picture(); s.Step(0, far); int most = 0; var smoke = Smoke.Funnel(0.8f, 1f, 14f, new V3(0.1f, 0.1f, 0.1f)); s.Wind = new V3(6, 0, 2);
                for (int k = 0; k < 600; k++) { for (int i = 1; i <= 12; i++) s.Puff(i, new V3(i * 9, 12, i % 4 * 9), new V3(0, 6, 0), smoke); if (k % 6 == 0) s.Begin(Rig.Blast(k * 7 % 110, 14 + k % 9, k * 3 % 40, 4 + k % 11, cause: Cause.Magazine)); /* shells would shrink in this crowd */ s.Step(1f / 30f, far); s.Fill(p); most = Math.Max(most, s.KnotsUsed); Check(s.KnotsUsed <= l.Knots && p.PuffCount <= l.Knots, $"{q}: {s.KnotsUsed} knots"); }
                Note($"{q}: at most {most} of {l.Knots} knots"); for (float t = 0; s.Alive && t < 90; t += 1f / 15f) s.Step(1f / 15f, far); Check(!s.Alive && s.KnotsUsed == 0, $"{q}: something stays");
            }
        });

        Test("smoke: no grain with the camera in it, beside it or above it, even when the budget is gone", () =>
        {
            // Rays start elsewhere in every picture. The smoke hardly moves in 0.01 ms, so what differs between two pictures is the grain.
            using var r = new Rig(g, Quality.High); r.Limits.PlumeBudget = 0.045f; r.Stage.Wind = new V3(3, 0, 1); var smoke = Smoke.Funnel(2f, 1.5f, 14f, new V3(0.60f, 0.55f, 0.42f)); smoke.Grow *= 1.7f;
            void Smoking(float dt) { r.Stage.Puff(1, new V3(0, 6, 0), new V3(0, 5, 0), smoke); r.Step(dt); }
            for (int k = 0; k < 14 * 30; k++) { r.Stage.Puff(1, new V3(0, 6, 0), new V3(0, 5, 0), smoke); r.Pass(1f / 30f); } Smoking(1e-5f); Check(r.Picture.PuffCount > 3, $"only {r.Picture.PuffCount} pieces");
            var u = r.Picture.Puffs[r.Picture.PuffCount / 2]; var mid = new Vector3(u.A.X, u.A.Y, u.A.Z); float wide = u.A.W; var side = Vector3.Normalize(new Vector3(-1, 0, 3));
            foreach (var (name, eye, look, most) in new[] { ("in it", mid, mid + new Vector3(3, -0.6f, 1), 0.006f), ("beside it", mid + side * wide * 1.3f, mid, 0.014f), ("above it", mid + new Vector3(-4, wide * 1.2f, 0), mid + new Vector3(10, -6, 3), 0.014f) })
            {
                r.Eye = eye; r.Look = look; Smoking(1e-5f); var a = r.Pixels(); Smoking(1e-5f); var b = r.Pixels(); var empty = r.Empty(); foreach (float v in b) Check(v >= -0.0005f && v < 16f, $"{name}: value {v}");
                float seen = Rig.Differ(b, empty, 160).mean, grain = Rig.Differ(a, b, 160).mean; Note($"{name}: grain {grain:F4}, smoke changes the picture by {seen:F2}"); Check(seen > 0.05f, $"{name}: no smoke to be seen"); Check(grain < most, $"{name}: grain {grain:F4}");
            }
        });
    }
}
