using System;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>
    /// How large a blast is shown. The game's size is the radius of its damage, and a ball of fire that fills it is right for a magazine but
    /// far too much for every shell of a long fight. Only what is drawn shrinks: vents, pieces and the reach below the sea keep the true size (Live.Real).
    /// </summary>
    public sealed partial class Stage
    {
        private struct Hit { public V3 At; public float Weight; }

        // Full: shells up to this size are shown as they are, of what is above only the share Above. Smallest: no crowd makes a blast smaller than this, or it would lose its cloud.
        private const float Full = 3f, Above = 0.45f, Smallest = 1.6f;
        // A hit counts for Memory seconds. Alone: so much may go on before anything shrinks. Leaves: the smallest share that a crowd leaves. Near: metres at which a hit counts half.
        private const float Memory = 2.5f, Alone = 1f, Press = 0.18f, Leaves = 0.4f, Near = 60f;
        /// <summary>Light of all blasts together. A large one alone has as much at its first moment.</summary>
        private const float MostLight = 11.2f;

        private readonly Hit[] hits = new Hit[64]; private int hitAt;
        /// <summary>Share of its size that the last shell was left with because of what went off around it, for the overlay.</summary>
        public float Crowding { get; private set; } = 1f;

        /// <summary>These are what a player waits for, so neither their cause nor a crowd makes them smaller.</summary>
        private static bool Grand(Cause c) => c == Cause.Magazine || c == Cause.Fuel || c == Cause.Nuke;

        /// <summary>Radius to show for a true one. crowd: from Crowd, when it went off.</summary>
        private float Shown(float real, Cause cause, float crowd)
        {
            float s = real; if (!Grand(cause)) { s = real <= Full ? real : Full + (real - Full) * Above; s = MathF.Max(s * crowd, MathF.Min(real, Smallest)); }
            return MathF.Min(s * limits.Intensity, Largest);
        }

        /// <summary>1 in a quiet moment, down to Leaves while many go off around this place.</summary>
        private float Crowd(V3 at)
        {
            float all = 0f; for (int i = 0; i < hits.Length; i++) { float w = hits[i].Weight; if (w <= 0f) continue; float d = (hits[i].At - at).Length / Near; all += w / (1f + d * d); }
            return MathF.Max(Leaves, 1f / (1f + Press * MathF.Max(all - Alone, 0f)));
        }

        private void Remember(V3 at, float real) { hits[hitAt] = new Hit { At = at, Weight = Math.Clamp(real / 8f, 0.1f, 1.5f) }; hitAt = (hitAt + 1) % hits.Length; }
        private void StepCrowd(float seconds) { float k = MathF.Exp(-seconds / Memory); for (int i = 0; i < hits.Length; i++) hits[i].Weight = hits[i].Weight > 0.01f ? hits[i].Weight * k : 0f; }

        /// <summary>In a crowd smoke goes sooner, on top of what its size takes away.</summary>
        private static float Stays(float crowd) => 0.45f + 0.55f * crowd;

        /// <summary>A small blast is a small flash.</summary>
        private static float Bright(float s) => MathF.Min(0.15f + s / 14f, 1f);

        /// <summary>All blasts share one light, or ten hits would add up to a white picture. Call it before the lasting fires add theirs.</summary>
        private void ShareLight()
        {
            float all = 0f, most = MostLight * MathF.Min(limits.Intensity, 1f); for (int i = 0; i < LampCount; i++) { var l = Lamps[i].Light; all += MathF.Max(l.X, l.Y); } if (all <= most) return;
            float k = most / all; for (int i = 0; i < LampCount; i++) { ref var l = ref Lamps[i].Light; l.X *= k; l.Y *= k; l.Z *= k; shine[i] *= k; }
        }
    }
}
