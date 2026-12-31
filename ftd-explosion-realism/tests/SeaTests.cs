using System.Numerics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

/// <summary>Blasts on waves as high as a storm makes them. The rig has the game's own waves here.</summary>
static unsafe class SeaTests
{
    private struct Bit { public Vector3 At; public float Age, Life, Size, Heat, Mass; public uint Kind; }

    /// <summary>All living parcels, or sparks, in the world.</summary>
    private static List<Bit> Bits(Rig r, bool sparks = false)
    {
        var b = sparks ? r.G.ReadBack(r.Blasts.Sparks, Picture.SparkBytes) : r.Parcels(); int step = sparks ? Picture.SparkBytes : Picture.ParcelBytes; var all = new List<Bit>(); float F(int at) => BitConverter.ToSingle(b, at);
        for (int i = 0; i + step <= b.Length; i += step)
        {
            uint tag = BitConverter.ToUInt32(b, i + (sparks ? 40 : 48)); var c = r.Picture.Clouds[tag & 255]; if (!(F(i + 28) > 0f) || !(F(i + 12) > 0f) || c.Place.W <= 0f || tag >> 16 != (uint)c.Look.Y) continue;
            all.Add(new Bit { At = new(F(i) + c.Origin.X, F(i + 4) + c.Origin.Y, F(i + 8) + c.Origin.Z), Age = F(i + 12), Life = F(i + 28), Size = F(i + 32), Heat = F(i + 36), Mass = sparks ? 1f : F(i + 40), Kind = tag >> 8 & 255 });
        }
        return all;
    }

    /// <summary>Share of the places under a cloud where its underside hangs more than so high over the water, and how high in the mean.</summary>
    private static (float share, float mean, int places) Hangs(Rig r, float over = 1.5f)
    {
        var low = new Dictionary<(int, int), (float gap, int n)>();
        foreach (var b in Bits(r)) { if (b.Kind != 0 || b.Heat >= 0f || b.Mass <= 0f) continue; var k = ((int)MathF.Floor(b.At.X / 3f), (int)MathF.Floor(b.At.Z / 3f)); low.TryGetValue(k, out var had); float gap = b.At.Y - b.Size * 0.5f - r.Water(b.At.X, b.At.Z); low[k] = (had.n == 0 ? gap : MathF.Min(had.gap, gap), had.n + 1); }
        var all = low.Values.Where(v => v.n >= 4).ToArray(); return all.Length == 0 ? (0f, 0f, 0) : ((float)all.Count(v => v.gap > over) / all.Length, all.Average(v => MathF.Max(v.gap, 0f)), all.Length);
    }

    public static void Run(GpuDevice g)
    {
        Test("waves: the card and the processor find the same height, now and one picture ago", () =>
        {
            using var r = new Rig(g, Quality.Low) { Storm = 3f }; r.Stage.Begin(Rig.Blast(0, 0.5f, 0, 6)); r.Pass(0.1f); r.Take(); float[] before = new float[64], now = new float[64]; float X(int i) => i % 8 * 23.7f - 90f; float Z(int i) => i / 8 * 31.3f - 100f;
            for (int i = 0; i < 64; i++) before[i] = r.Water(X(i), Z(i)); r.Pass(0.1f); for (int i = 0; i < 64; i++) now[i] = r.Water(X(i), Z(i)); r.Stage.Fill(r.Picture); r.Describe();
            using var frame = g.Constants(sizeof(FrameData)); using var tide = g.Constants(sizeof(Swell)); using var lattice = g.Constants(1024); using var told = g.Structured(64, 16); using var ask = g.ComputeShader(Shaders.Check("AskSea", "cs_5_0"));
            g.Upload(frame, r.Picture.Frame); g.Upload(tide, r.Picture.Tide); g.Upload(lattice, Rig.Shape.Lattice, 256); g.Constant(0, frame); g.Constant(9, tide); g.Constant(10, lattice); g.CsWrite(2, told); g.Compute(ask, 1, 1); g.CsWrite(2, null); var b = g.ReadBack(told, 16); float worst = 0, old = 0, moved = 0, high = 0, low = 0;
            for (int i = 0; i < 64; i++) { float a = BitConverter.ToSingle(b, i * 16 + 8), c = BitConverter.ToSingle(b, i * 16 + 12); worst = MathF.Max(worst, MathF.Abs(a - now[i])); old = MathF.Max(old, MathF.Abs(c - before[i])); moved = MathF.Max(moved, MathF.Abs(now[i] - before[i])); high = MathF.Max(high, a); low = MathF.Min(low, a); }
            Note($"off by {worst * 1000:0.0} mm now and {old * 1000:0.0} mm a picture ago, waves from {low:0.0} to {high:0.0} m that moved by up to {moved:0.00} m"); Check(worst < 0.01f && old < 0.01f, "two different seas"); Check(high > 1f && low < -1f && moved > 0.03f, "no waves");
        });

        Test("spray: does not hang over a trough, it comes down on the wave that is there", () =>
        {
            foreach (float y in new[] { 0.5f, -5f })
                for (int place = 0; place < 3; place++)
                {
                    float[] worst = new float[2], mean = new float[2];
                    foreach (bool known in new[] { false, true })
                    {
                        using var r = Crest(g, place, y, out _); r.Known = known; int seen = 0;
                        for (int k = 1; k <= 150; k++) { r.Step(1f / 30f); if (k % 15 != 0) continue; var h = Hangs(r); Check(h.places > 10, $"only {h.places} places with spray after {k / 30f:0.0} s"); seen++; mean[known ? 1 : 0] += h.share; worst[known ? 1 : 0] = MathF.Max(worst[known ? 1 : 0], h.share); }
                        mean[known ? 1 : 0] /= seen;
                    }
                    Note($"{(y > 0 ? "on" : "under")} crest {place}: {mean[1]:0%} of the spray hangs, at worst {worst[1]:0%}; on a sea taken to be flat {mean[0]:0%} and {worst[0]:0%}");
                    Check(mean[0] > 0.4f, "this test would not see it hang"); Check(mean[1] < 0.05f && worst[1] < 0.2f, "it hangs in the air");
                }
        });

        Test("drops: splash on the wave, not beside it", () =>
        {
            foreach (bool known in new[] { false, true })
            {
                using var r = Crest(g, 0, 0.5f, out _); r.Known = known; int all = 0, off = 0, flying = 0, under = 0;
                for (int k = 1; k <= 120; k++) { r.Step(1f / 30f); if (k % 6 != 0) continue; foreach (var b in Bits(r, true)) { float over = b.At.Y - r.Water(b.At.X, b.At.Z); if (b.Kind == 12) { all++; if (MathF.Abs(over) > 0.05f) off++; } else if (b.Kind == 10) { flying++; if (over < -0.05f) under++; } } }
                Note($"{(known ? "known" : "flat")}: {off} of {all} splashes beside the surface, {under} of {flying} drops below it"); Check(all > 50 && flying > 200, "too few to tell"); if (known) Check(off == 0 && under == 0, "drops do not meet the water"); else Check(off > all / 2, "this test would not see it");
            }
        });

        Test("spray: a jump of the game's coordinates in high waves changes nothing", () =>
        {
            List<Bit> Fly(bool jump)
            {
                using var r = Crest(g, 1, 0.5f, out _); var by = new V3(512, 0, -256);
                for (int k = 1; k <= 60; k++) { if (jump && k == 25) { r.Stage.Shift(by); r.Eye += new Vector3(by.X, by.Y, by.Z); r.Look += new Vector3(by.X, by.Y, by.Z); r.Moved = by; } r.Step(1f / 30f); }
                var all = Bits(r); if (jump) for (int i = 0; i < all.Count; i++) { var b = all[i]; b.At -= new Vector3(by.X, by.Y, by.Z); all[i] = b; } return all;
            }
            var a = Fly(false); var c = Fly(true); Check(a.Count == c.Count && a.Count > 500, $"{a.Count} and {c.Count} parcels"); float far = 0f; double sum = 0; for (int i = 0; i < a.Count; i++) { float d = MathF.Abs(a[i].At.Y - c[i].At.Y); far = MathF.Max(far, d); sum += d; } Note($"{a.Count} parcels, heights differ by {sum / a.Count * 1000:0.0} mm, at most {far * 1000:0} mm"); Check(sum / a.Count < 0.03, "the water jumped");
        });
    }

    /// <summary>A blast on the highest crest of a storm around here, or so far below it.</summary>
    private static Rig Crest(GpuDevice g, int place, float over, out float level)
    {
        var r = new Rig(g, Quality.Medium) { Storm = 3f }; float x = 0, z = 0; level = float.MinValue;
        for (int i = 0; i < 1600; i++) { float u = i % 40 * 1.5f + place * 70f - 100f, v = i / 40 * 1.5f + place * 60f - 90f; r.Eye = new(u + 40, 12, v - 15); float h = r.Water(u, v); if (h > level) { level = h; x = u; z = v; } }
        r.Eye = new(x + 40, 12, z - 15); r.Look = new(x, 5, z); r.Step(0f); var b = Rig.Blast(x, level + over, z, 12, 3, cause: Cause.Magazine); /* shown in full, which a shell is not */ b.OverSea = over; b.Medium = over < 0f ? Medium.Deep : Medium.Sea; r.Stage.Begin(b); return r;
    }
}
