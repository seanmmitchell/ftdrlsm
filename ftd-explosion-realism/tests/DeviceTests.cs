using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static unsafe class DeviceTests
{
    static float[] Floats(byte[] b) { var f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, b.Length); return f; }
    static float[] Halves(byte[] b) { var f = new float[b.Length / 2]; for (int i = 0; i < f.Length; i++) f[i] = (float)BitConverter.ToHalf(b, i * 2); return f; }

    public static void Run(GpuDevice g)
    {
        Test("device: a volume is written, read back in the right order, and cleared", () =>
        {
            using var v = g.Volume(20, 12, 7, Format.Rgba32F); using var s = g.ComputeShader(Shaders.Check("WriteVolume", "cs_5_0")); g.Default(); g.CsWrite(3, v); g.Compute(s, 20, 12, 7); g.CsWrite(3, null);
            var f = Floats(g.ReadBack(v, 16)); for (int z = 0; z < 7; z++) for (int y = 0; y < 12; y++) for (int x = 0; x < 20; x++) { int at = ((z * 12 + y) * 20 + x) * 4; Check(f[at] == x && f[at + 1] == y && f[at + 2] == z, $"cell {x} {y} {z} holds {f[at]} {f[at + 1]} {f[at + 2]}"); }
            g.ClearWritable(v); Check(Array.TrueForAll(g.ReadBack(v, 16), b => b == 0), "the volume still holds something after ClearWritable");
        });

        Test("device: a raw buffer adds whole numbers and is cleared", () =>
        {
            using var r = g.Raw(256); using var s = g.ComputeShader(Shaders.Check("WriteWords", "cs_5_0")); g.Default(); g.ClearWritable(r); g.CsWrite(4, r); g.Compute(s, 256, 1); g.Compute(s, 256, 1); g.CsWrite(4, null);
            var b = g.ReadBack(r, 4); for (int i = 0; i < 256; i++) Check(BitConverter.ToInt32(b, i * 4) == 2 * (i * 3 + 1), $"word {i} is {BitConverter.ToInt32(b, i * 4)}"); g.ClearWritable(r); Check(Array.TrueForAll(g.ReadBack(r, 4), x => x == 0), "not empty after ClearWritable");
        });

        Test("device: two targets at once, and layers of covering alpha never pass 1", () =>
        {
            using var a = g.Texture(8, 8, Format.Rgba16F, target: true); using var b = g.Texture(8, 8, Format.Rgba16F, target: true); using var vs = g.VertexShader(Shaders.Code("FullVertex")); using var ps = g.PixelShader(Shaders.Check("TwoPixel", "ps_5_0"));
            using var over = g.Blend(2, 6, 15); using var none = g.DepthState(false, false, 8); using var both = g.Raster(1); g.Default(); g.TwoTargets(a, b); g.Clear(a, 0, 0, 0, 0); g.Clear(b, 0, 0, 0, 0); g.Pipeline(vs, ps, over, none, both); float alpha = 0f, red = 0f;
            for (int i = 0; i < 12; i++) { g.Draw(3); alpha += 0.6f * (1f - alpha); red = 0.3f + 0.4f * red; } g.Unbind();
            var p = Halves(g.ReadBack(a, 8)); var q = Halves(g.ReadBack(b, 8)); for (int i = 3; i < p.Length; i += 4) Check(p[i] <= 1.0005f && MathF.Abs(p[i] - alpha) < 0.01f && MathF.Abs(p[i - 3] - red) < 0.01f, $"after 12 layers alpha is {p[i]} and red {p[i - 3]}, expected {alpha} and {red}");
            Check(q[4 * 7] > q[0] && q[3] is > 0.99f and <= 1.0005f, $"the second target holds {q[0]} and {q[4 * 7]}, alpha {q[3]}");
        });

        Test("device: after Unbind a former target can be read", () =>
        {
            using var a = g.Texture(4, 4, Format.Rgba16F, target: true); using var told = g.Structured(1, 16); using var s = g.ComputeShader(Shaders.Check("ReadTarget", "cs_5_0")); g.Default(); g.ClearWritable(told);
            g.Targets(a, null); g.Clear(a, 0.25f, 0.5f, 1f, 1f); g.Unbind(); g.CsRead(0, a); g.CsWrite(2, told); g.Compute(s, 1, 1); g.Unbind(); var f = Floats(g.ReadBack(told, 16)); Check(f[0] == 0.25f && f[2] == 1f, $"read {f[0]} {f[1]} {f[2]}");
        });

        Test("device: when making the GPU side fails half way, nothing of it stays behind", () =>
        {
            uint before = g.References(), after; foreach (string at in new[] { "Shade", "GlareOver" }) { try { new BlastGpu(g, Limits.For(Quality.Low), n => n == at ? throw new IOException("no such shader") : Shaders.Code(n)); Check(false, "it did not fail"); } catch (IOException) { } after = g.References(); Check(after == before, $"failing at {at} left {after - (long)before} references to the device"); }
        });

        Test("device: two mods on the game's device take turns and neither disturbs the other or the game", () =>
        {
            // The game binds its picture, then each mod swaps its own state in and out, as at AfterForwardAlpha.
            const int W = 160, H = 100; byte[] Solo(uint seed) { using var r = new Rig(g, Quality.Low, W, H, linear: false); Blast(r, seed); for (int i = 0; i < 25; i++) r.Step(); return r.Bytes(); }
            static void Blast(Rig r, uint seed) { r.Stage.Begin(Rig.Blast(0, 8, 0, 7, seed)); r.Stage.Begin(Rig.Blast(9, 0.5f, 4, 5, seed + 1)); }
            var alone = Solo(1); var alone2 = Solo(50);
            using var first = new Rig(g, Quality.Low, W, H, linear: false); using var second = new Rig(g, Quality.Low, W, H, linear: false); Blast(first, 1); Blast(second, 50);
            using var m1 = GpuDevice.FromResource((IntPtr)first.Colour.P); using var m2 = GpuDevice.FromResource((IntPtr)first.Colour.P); using var b1 = new BlastGpu(m1, first.Limits, Shaders.Code); using var b2 = new BlastGpu(m2, second.Limits, Shaders.Code); b1.Clock.Enabled = b2.Clock.Enabled = true;
            void Turn(Rig r, GpuDevice m, BlastGpu b)
            {
                g.Targets(r.Colour, r.Depth); var t = m.Begin(); Check(t.HasColour && t.HasDepth && t.Colour == r.Colour.P && t.Depth == r.Depth.P, $"the mod does not see the picture that the game has bound"); b.Render(r.Picture, t); m.Unbind(); m.End(ref t);
                var after = m.Begin(); Check(after.Colour == r.Colour.P && after.Depth == r.Depth.P, $"the game's picture is no longer bound after the mod's turn"); m.End(ref after); g.Unbind();
            }
            for (int i = 0; i < 25; i++)
            {
                foreach (var r in new[] { first, second }) { r.Pass(1f / 60f); r.Take(draw: false); }
                Turn(first, m1, b1); Turn(second, m2, b2); g.Flush(); Thread.Sleep(1); // the clocks are read a few pictures later
            }
            Check(first.Bytes().AsSpan().SequenceEqual(alone), "the first mod's picture differs from the one it draws alone"); Check(second.Bytes().AsSpan().SequenceEqual(alone2), "the second mod's picture differs from the one it draws alone");
            for (int i = 0; i < 60 && !(b1.Clock.Total > 0 && b2.Clock.Total > 0); i++) { Turn(first, m1, b1); Turn(second, m2, b2); g.Flush(); Thread.Sleep(10); } Check(b1.Clock.Total > 0 && b2.Clock.Total > 0, "a clock did not run"); // a busy processor answers late
        });
    }
}
