using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>Fires that last, see Fires.hlsl. Nothing here runs while none burns.</summary>
    public sealed unsafe partial class BlastGpu
    {
        private ComObject flameVs = null!, flamePs = null!; private Resource hearthCb = null!, flameCb = null!, fuel = null!;

        private void MakeFires(Func<string, byte[]> shader)
        {
            compute["Kindle"] = Own(g.ComputeShader(shader("Kindle"))); flameVs = Own(g.VertexShader(shader("FlameVertex"))); flamePs = Own(g.PixelShader(shader("FlamePixel")));
            hearthCb = Own(g.Constants(sizeof(Hearth) * Limits.MostHearths)); flameCb = Own(g.Constants(sizeof(Flame) * Limits.MostHearths * Limits.MostFlames));
            fuel = Own(g.Volume(Limits.FuelWide * Limits.FuelRow, Limits.FuelTall * ((limits.Hearths + Limits.FuelRow - 1) / Limits.FuelRow), Limits.FuelWide, Format.Rgba16F));
        }

        /// <summary>Steps per ray, as for the clouds: fewer for what is small on the screen, and fewer for all when they would cost too much together.</summary>
        private void BudgetFires(Picture p, float zoom, float screen)
        {
            float all = 0f; var eye = p.Frame.Eye.Xyz;
            for (int i = 0; i < p.HearthCount; i++)
            {
                ref var h = ref p.Hearths[i]; float r = (h.High.Xyz - h.Low.Xyz).Length * 0.5f, wide = r * zoom / MathF.Max(((h.High.Xyz + h.Low.Xyz) * 0.5f - eye).Length, r);
                h.Place.W = Math.Clamp(8f + wide * 0.22f, 8f, limits.FlameSteps); all += MathF.Min(2.5f * wide * wide, screen) * h.Place.W;
            }
            float cut = limits.FlameBudget * 1e6f / MathF.Max(all, 1f); if (cut < 1f) for (int i = 0; i < p.HearthCount; i++) p.Hearths[i].Place.W = MathF.Max(6f, p.Hearths[i].Place.W * cut);
        }

        private void KindleFires(Picture p)
        {
            if (p.HearthCount == 0) return; g.Upload(hearthCb, p.Hearths, p.HearthCount); g.Upload(flameCb, p.Flames, p.FlameCount); g.Constant(7, hearthCb); g.Constant(8, flameCb); g.CsWrite(0, fuel);
            for (int i = 0; i < p.HearthCount; i++) { g.Upload(passCb, new F4(BitConverter.Int32BitsToSingle(i), 0f, 0f, 0f)); g.Compute(compute["Kindle"], Limits.FuelWide / 4, Limits.FuelTall / 4, Limits.FuelWide / 4); }
            g.CsWrite(0, null); Clock.Mark("kindle");
        }

        /// <summary>Onto the clouds as marched, before their grain is taken out. Raw and rawFar are the targets, so what lies behind a cloud is told by a copy.</summary>
        private void DrawFires(Picture p)
        {
            if (p.HearthCount == 0) return;
            g.Copy(halfFar!, rawFar!); g.PsRead(0, fuel); g.PsRead(2, noise); g.PsRead(5, sceneDepth); g.PsRead(8, halfFar); g.Pipeline(flameVs, flamePs, over, always, anySide); g.Draw(36, p.HearthCount); g.PsRead(8, null); g.PsRead(0, null); Clock.Mark("flames");
        }
    }
}
