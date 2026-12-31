using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>Smoke that keeps coming out of something, see Plumes.hlsl. Nothing here runs while nothing smokes.</summary>
    public sealed unsafe partial class BlastGpu
    {
        private const int Bins = 512; private const float FewestSteps = 8f; /* across the whole width of a plume. As for clouds, this wins over the budget: with fewer, smoke close to the eye turns to grain */ private ComObject plumeVs = null!, plumePs = null!; private Resource puffList = null!; private Puff[] sorted = null!; private int[] keys = null!; private readonly int[] bins = new int[Bins + 1]; private int puffs; private float share; // of the steps, what the budget leaves

        private void MakePlumes(Func<string, byte[]> shader)
        {
            plumeVs = Own(g.VertexShader(shader("PlumeVertex"))); plumePs = Own(g.PixelShader(shader("PlumePixel"))); puffList = Own(g.Structured(limits.Knots, sizeof(Puff), write: false)); sorted = new Puff[limits.Knots]; keys = new int[limits.Knots];
        }

        /// <summary>Leaves out what the picture does not show, puts the rest in order from far to near, and gives each piece its steps across its width within the budget.</summary>
        private void SortPlumes(Picture p, float zoom, float screen)
        {
            puffs = 0; if (p.PuffCount == 0) return; ref var m = ref p.Frame.ViewProj; var eye = p.Frame.Eye.Xyz; float all = 0f, sideX = new V3(m.A.X, m.B.X, m.C.X).Length + 1f, sideY = new V3(m.A.Y, m.B.Y, m.C.Y).Length + 1f; Array.Clear(bins, 0, bins.Length);
            for (int i = 0; i < p.PuffCount; i++)
            {
                ref var o = ref p.Puffs[i]; keys[i] = -1; var mid = (o.A.Xyz + o.B.Xyz) * 0.5f; float wide = MathF.Max(o.A.W, o.B.W), length = (o.B.Xyz - o.A.Xyz).Length, r = wide + length * 0.5f;
                float x = m.A.X * mid.X + m.B.X * mid.Y + m.C.X * mid.Z + m.D.X, y = m.A.Y * mid.X + m.B.Y * mid.Y + m.C.Y * mid.Z + m.D.Y, w = m.A.W * mid.X + m.B.W * mid.Y + m.C.W * mid.Z + m.D.W; if (!(w > -r) || MathF.Abs(x) > w + r * sideX || MathF.Abs(y) > w + r * sideY) continue;
                float far = (mid - eye).Length, scale = zoom / MathF.Max(far, wide), pixels = wide * scale; if (MathF.Max(o.CutA.W, o.CutB.W) * wide * MathF.Min(1f, pixels) < 0.004f) continue;
                o.Look.Z = Math.Clamp(4f + pixels * 0.10f, 4f, limits.PlumeSteps); all += MathF.Min(2.4f * MathF.Max(pixels, 1f) * (length * scale + 1.5f * pixels + 1f), screen) * (1f + MathF.Max(3f, o.Look.Z * MathF.Min(0.65f * length / wide, 1f))); // a ray gets its steps by how much of the width it crosses, and a piece is mostly shorter than it is wide
                Seen(ref o.A, ref o.CutA, eye, zoom); Seen(ref o.B, ref o.CutB, eye, zoom); int b = Bins - 1 - Math.Clamp((int)(MathF.Log(1f + far) * 55f), 0, Bins - 1); keys[i] = b; bins[b + 1]++; puffs++;
            }
            if (puffs == 0) return; for (int b = 0; b < Bins; b++) bins[b + 1] += bins[b]; share = MathF.Min(limits.PlumeBudget * 1e6f / MathF.Max(all, 1f), 1f);
            for (int i = 0; i < p.PuffCount; i++) if (keys[i] >= 0) { ref var o = ref sorted[bins[keys[i]]++]; o = p.Puffs[i]; o.Look.Z = MathF.Max(MathF.Min(o.Look.Z, FewestSteps), o.Look.Z * share); }
        }

        // What is thinner than a pixel is drawn a pixel wide and so much fainter, or it breaks into dots.
        private static void Seen(ref F4 at, ref F4 cut, V3 eye, float zoom) { float least = 0.75f * (at.Xyz - eye).Length / zoom; if (at.W >= least) return; float k = at.W / least; cut.W *= k * k; at.W = least; }

        /// <summary>Onto the clouds as marched. Before the flames, which then know what smoke is in front of them.</summary>
        private void DrawPlumes()
        {
            if (puffs == 0) return; fixed (Puff* first = sorted) g.UpdateFront(puffList, first, puffs * sizeof(Puff));
            g.Upload(passCb, new F4(share, limits.PlumeSteps, 0f, 0f)); g.Copy(halfFar!, rawFar!); g.VsRead(10, puffList); g.PsRead(10, puffList); g.PsRead(2, noise); g.PsRead(5, sceneDepth); g.PsRead(8, halfFar); g.Pipeline(plumeVs, plumePs, over, always, anySide); g.Draw(36 * puffs); g.PsRead(8, null); g.PsRead(10, null); g.VsRead(10, null); Clock.Mark("plumes");
        }
    }
}
