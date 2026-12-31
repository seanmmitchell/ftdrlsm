using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static unsafe class PictureTests
{
    static readonly Vent[] side = [new Vent { At = new V3(6.5f, 4, 0), Normal = new V3(1, 0, 0), Area = 9, Fresh = 9, Distance = 4 }];

    /// <summary>Share of the picture that differs clearly from the empty one.</summary>
    static double Covered(float[] now, float[] empty, float by = 0.03f) { int n = 0; for (int i = 0; i < now.Length; i += 4) if (MathF.Abs(now[i] - empty[i]) + MathF.Abs(now[i + 1] - empty[i + 1]) + MathF.Abs(now[i + 2] - empty[i + 2]) > by * 3) n++; return n * 4.0 / now.Length; }
    static void Sound(float[] p, int width, string when) { for (int i = 0; i < p.Length; i++) Check(p[i] >= -0.0005f && p[i] < 16f, $"{when}: value {p[i]} in channel {i % 4} at pixel {i / 4 % width} {i / 4 / width}"); }

    /// <summary>What has outlived its life is no longer drawn and may be cleared at any time. So may the few sparks that hit the ground in the last frame.</summary>
    static void Same(byte[] a, byte[] b, int each, string fields)
    {
        var names = fields.Split(' '); int landed = 0; float Of(byte[] x, int i, int at) => BitConverter.ToSingle(x, i / each * each + at);
        for (int i = 0; i < a.Length; i += 4)
        {
            if (BitConverter.ToInt32(a, i) == BitConverter.ToInt32(b, i) || Of(a, i, 12) > Of(a, i, 28)) continue;
            if (each == Picture.SparkBytes && Of(b, i, 28) == 0f && ++landed <= 4) continue;
            Check(false, $"{(each == Picture.ParcelBytes ? "parcel" : "spark")} {i / each}: {names[i % each / 4]} went from {BitConverter.ToSingle(a, i)} to {BitConverter.ToSingle(b, i)}");
        }
    }

    public static void Run(GpuDevice g)
    {
        Test("picture: untouched bit for bit when nothing lives, before and after a blast", () =>
        {
            foreach (bool linear in new[] { true, false })
            {
                using var r = new Rig(g, Quality.Medium, linear: linear); r.Stage.Fill(r.Picture); r.Describe(); r.Background(); var empty = r.Bytes(); r.Step(); Check(r.Bytes().AsSpan().SequenceEqual(empty), "changed although there never was a blast");
                r.Stage.Begin(Rig.Blast(0, 6, 0, 2)); r.Step(); r.Step(); Check(!r.Bytes().AsSpan().SequenceEqual(empty), "a blast in the middle of the picture changed nothing"); float t = 0; while (r.Stage.Alive && t < 60) { r.Step(1f / 15f); t += 1f / 15f; }
                r.Step(); r.Background(); empty = r.Bytes(); r.Step(); Check(r.Bytes().AsSpan().SequenceEqual(empty), "something is left after the last cloud ended"); r.Stage.Begin(Rig.Blast(0, 6, 0, 9)); r.Run(0.1f); r.Stage.Clear(); r.Step(); Check(r.Bytes().AsSpan().SequenceEqual(empty), "something is left after Clear");
            }
        });

        (string name, Blast blast, bool vents)[] kinds =
        [
            ("small in the air", Rig.Blast(0, 9, 0, 1.2f), false), ("flak", Rig.Blast(0, 9, 0, 4, cause: Cause.Flak), false), ("large in the air", Rig.Blast(0, 14, 0, 14), false), ("on the ground", Rig.Blast(0, 0.4f, 0, 8, medium: Medium.Ground, contact: Contact.Skin, matter: Matter.Sand), false), ("on the sea", Rig.Blast(0, 0.5f, 0, 10), false),
            ("deep", Rig.Blast(0, -30, 0, 10), false), ("inside with a vent", Rig.Blast(3, 4, 0, 9, medium: Medium.Air, contact: Contact.Inside), true), ("sealed in", Rig.Blast(3, 4, 0, 9, medium: Medium.Air, contact: Contact.Inside), false), ("magazine", Rig.Blast(0, 9, 0, 18, cause: Cause.Magazine), false), ("fuel", Rig.Blast(0, 9, 0, 9, cause: Cause.Fuel), false), ("nuclear", Rig.Blast(0, 5, 0, 60, cause: Cause.Nuke), false),
        ];
        for (int half = 0; half < 2; half++)
        {
            int part = half; Test($"picture: finite and never negative from the first to the last moment of every kind of blast, {part + 1} of 2", () =>
            {
                for (int k = part; k < kinds.Length; k += 2)
                {
                    var (name, blast, vents) = kinds[k]; using var r = new Rig(g, Quality.Low, 128, 80); float s = MathF.Max(blast.Size, 4f); r.Eye = new Vector3(s * 3.2f, 5 + s * 0.4f, -s * 1.5f); r.Look = new Vector3(0, MathF.Max(blast.At.Y, 1), 0); int id = r.Stage.Begin(blast); Check(id != 0, $"{name}: refused"); double most = 0; float[]? empty = null;
                    for (int i = 0; r.Stage.Alive && i < 900; i++) { if (vents && i == 4) r.Stage.Open(id, side, 1, Pose.Level(default)); r.Step(i < 60 ? 1f / 60f : 1f / 15f); if (i > 20 && i % 12 != 0) continue; var p = r.Pixels(); Sound(p, 128, $"{name}, step {i}"); empty ??= r.Empty(); if (i < 40) most = Math.Max(most, Covered(p, empty)); }
                    Note($"{name}: covers {most:P1} of the picture"); Check(name is "sealed in" or "deep" || most > 0.002, $"{name}: nothing to see");
                }
            });
        }

        Test("picture: a blast a little below the surface throws up water", () =>
        {
            using var r = new Rig(g, Quality.Medium) { Eye = new(36, 9, -14), Look = new(0, 6, 0) }; r.Stage.Begin(Rig.Blast(0, -4, 0, 10)); r.Run(1f); double c = Covered(r.Pixels(), r.Empty()); Note($"covers {c:P1}"); Check(c > 0.02, "nothing to see");
        });

        Test("picture: finite in every corner case of the camera", () =>
        {
            using var r = new Rig(g, Quality.Medium, 128, 80); r.Stage.Begin(Rig.Blast(0, 6, 0, 12)); r.Stage.Begin(Rig.Blast(14, 0.5f, 0, 9, 2)); r.Run(0.25f); var rnd = new Random(2);
            for (int i = 0; i < 60; i++)
            {
                r.Eye = i switch { 0 => new(0, 6, 0), 1 => new(0, 0.001f, 0), 2 => new(0, -2, 0), 3 => new(0, 300, 0), _ => new(rnd.NextSingle() * 60 - 30, rnd.NextSingle() * 40 - 5, rnd.NextSingle() * 60 - 30) }; r.Look = i switch { 3 => new(0.01f, 0, 0), 4 => r.Eye + Vector3.UnitX, 5 => r.Eye + Vector3.UnitZ, 6 => r.Eye - Vector3.UnitX, _ => new(rnd.NextSingle() * 20, 5, rnd.NextSingle() * 20) };
                r.Step(1f / 120f); Sound(r.Pixels(), 128, $"view {i} from {r.Eye}");
            }
        });

        Test("picture: from inside a thick cloud the world is hidden all round", () =>
        {
            using var r = new Rig(g, Quality.High); r.Stage.Begin(Rig.Blast(0, 20, 0, 14)); r.Stage.Begin(Rig.Blast(2, 21, 0, 14, 5)); r.Run(0.3f); r.Eye = new(0, 20, 0); string all = ""; double least = 1;
            foreach (var way in new Vector3[] { new(1, 0.1f, 0), new(-1, 0, 0.2f), new(0.1f, 0.5f, 1) }) { r.Look = r.Eye + way; r.Step(); var p = r.Pixels(); double c = Covered(p, r.Empty(), 0.02f); least = Math.Min(least, c); all += $" {c:P0}"; } Note("covered:" + all); Check(least > 0.9, "holes in the smoke around the camera:" + all);
        });

        Test("picture: a shift of the game's origin in the middle of a blast changes nothing", () =>
        {
            foreach (bool between in new[] { false, true })
            {
                Rig New() { var r = new Rig(g, Quality.Medium); r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Stage.Begin(Rig.Blast(12, 0.5f, 3, 8, 2)); return r; } using var a = New(); using var b = New(); a.Run(0.3f); b.Run(0.3f); var by = new Vector3(512, 0, -256);
                if (between) { a.Pass(1f / 60f); b.Pass(1f / 60f); } b.Stage.Shift(new V3(by.X, by.Y, by.Z)); b.Eye += by; b.Look += by; if (between) { a.Take(); b.Take(); } else { a.Step(); b.Step(); }
                var first = Rig.Differ(a.Pixels(), b.Pixels(), 160, 4); a.Run(0.7f); b.Run(0.7f); var later = Rig.Differ(a.Pixels(), b.Pixels(), 160, 4); Note($"{(between ? "between Step and Fill" : "between frames")}: at once {first.most:F4} at most, {first.mean:F5} on average, 0.7 s later {later.most:F4}"); Check(first.most < 0.06f && first.mean < 0.001f, "the picture jumped at once"); Check(later.most < 0.06f && later.mean < 0.004f, "the blast went another way afterwards");
            }
        });

        Test("picture: the same with the projection upside down, as the game draws into textures", () =>
        {
            Rig New(bool flip) { var r = new Rig(g, Quality.Medium) { Flip = flip }; r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Stage.Begin(Rig.Blast(12, 0.5f, 3, 8, 2)); return r; } using var a = New(false); using var b = New(true);
            foreach (float t in new[] { 0.1f, 0.4f, 1f }) { a.Run(t); b.Run(t); var d = Rig.Differ(a.Pixels(), b.Pixels(), 160, 10, flipB: true); Note($"after {t} s more: {d.most:F3} at most, {d.mean:F4} on average"); Check(d.most < 0.10f && d.mean < 0.006f, "the two pictures differ"); }
        });

        Test("picture: rubbish in new memory does not show", () =>
        {
            byte[] Run(bool junk) { using var r = new Rig(g, Quality.Medium, linear: false); if (junk) Note($"{Junk.Fill(g, r.Blasts)} textures and buffers filled with rubbish"); r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Stage.Begin(Rig.Blast(12, 0.5f, 3, 8, 2)); r.Run(0.4f); return r.Bytes(); } Check(Run(true).AsSpan().SequenceEqual(Run(false)), "the picture depends on what the memory held before");
        });

        Test("picture: nothing of the last picture is needed for the next, except parcels, sparks and grids", () =>
        {
            // The small pictures in between are made anew each time. If one is read before it is drawn, it shows here.
            using var a = new Rig(g, Quality.Medium, linear: false); using var b = new Rig(g, Quality.Medium, linear: false); foreach (var r in new[] { a, b }) { r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Run(0.2f); } int n = Junk.Fill(g, b.Blasts, targetsOnly: true); a.Step(); b.Step(); Note($"{n} pictures filled with rubbish"); Check(n > 0 && a.Bytes().AsSpan().SequenceEqual(b.Bytes()), "a picture in between keeps something");
        });

        Test("picture: a paused game keeps every parcel where it is", () =>
        {
            using var r = new Rig(g, Quality.Medium); r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Run(0.3f); var before = r.Parcels(); var sparks = g.ReadBack(r.Blasts.Sparks, Picture.SparkBytes); for (int i = 0; i < 10; i++) r.Step(0f); var seen = r.Pixels(); for (int i = 0; i < 20; i++) r.Step(0f); // grids that waited for their turn may still catch up at first
           
            Same(before, r.Parcels(), Picture.ParcelBytes, "place place place age speed speed speed life size heat mass mix tag seed light light"); Same(sparks, g.ReadBack(r.Blasts.Sparks, Picture.SparkBytes), Picture.SparkBytes, "place place place age speed speed speed life size heat tag seed");
            // The view rays start a little elsewhere in every picture, so the grain at edges still moves. More than that would be the cloud.
            var last = r.Pixels(); var d = Rig.Differ(seen, last, 160, 4); Note($"grain between two paused pictures: {Rig.Differ(seen, last, 160).most:F2} at most in one pixel, {d.most:F3} over 4 x 4"); Check(d.most < 0.2f && d.mean < 0.003f, $"the picture changed by {d.most:F3} at most, {d.mean:F4} on average");
        });

        Test("picture: a blast behind a wall leaves the wall alone", () =>
        {
            using var r = new Rig(g, Quality.Medium) { Wall = 0.2f / 12f }; r.Stage.Begin(Rig.Blast(0, 9, 0, 8)); r.Run(0.5f); var d = Rig.Differ(r.Pixels(), r.Empty(), 160, 4); Check(d.most < 0.02f, $"the wall changed by {d.most:F3}"); r.Wall = 0f; r.Step(); Check(Covered(r.Pixels(), r.Empty()) > 0.05, "nothing there without the wall either");
        });

        Test("picture: the size of the picture may change in the middle of a blast", () =>
        {
            using var r = new Rig(g, Quality.Medium); r.Stage.Begin(Rig.Blast(0, 9, 0, 9)); r.Run(0.2f); double before = Covered(r.Pixels(), r.Empty()); r.Resize(213, 131); r.Step(); var p = r.Pixels(); Sound(p, 213, "after the change"); double after = Covered(p, r.Empty()); r.Resize(161, 99); r.Step(); Sound(r.Pixels(), 161, "after the second change"); Check(Math.Abs(before - after) < 0.08, $"covered {before:P0} before and {after:P0} after");
        });

        Test("picture: the format of the picture may change too", () =>
        {
            // Dark at first, then daylight: a stale copy would show the dark.
            using var r = new Rig(g, Quality.Medium, linear: false); using var control = new Rig(g, Quality.Medium); foreach (var x in new[] { r, control }) { x.Stage.Begin(Rig.Blast(0, 9, 0, 9)); x.Run(0.2f); }
            r.Colour.Dispose(); r.Colour = g.Texture(160, 100, Format.Rgba16F, target: true); r.Linear = true; r.Look = control.Look = new(6, 12, 0); r.Step(); control.Step(); var d = Rig.Differ(r.Pixels(), control.Pixels(), 160, 4); Check(d.most < 0.02f, $"differs from a picture that had this format all along by {d.most:F3} at most, {d.mean:F4} on average");
        });

        Test("picture: eight pictures in turn, as the game uses them, look the same as one", () =>
        {
            using var one = new Rig(g, Quality.Low); using var turn = new Rig(g, Quality.Low); using var twin = new Rig(g, Quality.Low); var slots = Enumerable.Range(0, 8).Select(_ => new Picture()).ToArray(); foreach (var x in new[] { one, turn, twin }) x.Stage.Begin(Rig.Blast(0, 6, 0, 10)); one.Describe(); float mist = 0f;
            for (int i = 0; i < 14; i++) { turn.Picture = slots[i % 8]; one.Step(); turn.Step(); twin.Step(); mist = MathF.Max(mist, turn.Picture.Fronts[0].Wave.W); float most = Rig.Differ(one.Pixels(), turn.Pixels(), 160).most, chance = Rig.Differ(one.Pixels(), twin.Pixels(), 160).most; Check(most <= 2f * chance + 0.004f, $"picture {i} differs by {most:F4}, two alike by {chance:F4}"); } // a card adds up in no fixed order, so two alike need not agree to the last digit
            Check(mist > 0.05f, "no mist behind the wave, so this proves nothing");
        });

        Test("picture: fire is brighter than the sky, soot is darker, steam is not grey", () =>
        {
            using var r = new Rig(g, Quality.High); (float red, float green, float blue) Middle() { var p = r.Pixels(); float a = 0, b = 0, c = 0; for (int y = 45; y < 55; y++) for (int x = 75; x < 85; x++) { int at = (y * 160 + x) * 4; a += p[at]; b += p[at + 1]; c += p[at + 2]; } return (a / 100, b / 100, c / 100); }
            r.Eye = new(34, 20, -14); r.Look = new(0, 20, 0); r.Stage.Begin(Rig.Blast(0, 20, 0, 8, 1, Medium.Air)); r.Run(0.05f); var fire = Middle(); r.Run(3.5f); r.Look = new(9, 33, 3); r.Step(); var soot = Middle(); /* by now it has burnt out, risen and drifted */ r.Stage.Clear(); r.Look = new(0, 5, 0); r.Stage.Begin(Rig.Blast(0, 0.5f, 0, 8, 1, Medium.Sea)); r.Run(2f); var steam = Middle();
            string all = $"fire {fire.red:F2} {fire.green:F2} {fire.blue:F2}, soot {soot.red:F2} {soot.green:F2} {soot.blue:F2}, steam {steam.red:F2} {steam.green:F2} {steam.blue:F2}"; Note(all); Check(fire.red > 0.7f && fire.red > fire.blue && soot.green < 0.4f && soot.blue > soot.red * 0.6f && steam.green > soot.green * 1.5f && steam.blue > steam.red * 0.7f, all);
        });
    }
}
