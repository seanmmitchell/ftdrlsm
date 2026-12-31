using System;

namespace FtdWaterRealism.Core
{
    /// <summary>Snapshot of the game's wave state.</summary>
    public struct WaveState
    {
        public float Amplitude, Frequency, Chop, Time, Smooth, Speed;
        public int Octaves;
        public bool Opposing;
        /// <summary>cos/sin of the wave direction.</summary>
        public float Cos, Sin;
        public float ShiftX, ShiftZ;
        /// <summary>World height of the undisturbed sea at the place that is asked for.</summary>
        public float SeaLevel;
        /// <summary>Factor on the wave height, for the fall-off with camera distance. 1 is the full wave, and all that is asked for now.</summary>
        public float Scale;
    }

    /// <summary>
    /// Allocation-free port of the game's WaveQuery height function, safe to call from any thread.
    /// The hash table is filled by the game's own Hash(): it computes frac(101 * n) for n in the
    /// millions, so the result depends on the runtime's float precision and must not be re-derived.
    /// </summary>
    public sealed class WaveField
    {
        private const float RotC = 0.8660254f, RotS = 0.5f; // the game's fixed 30 degree rotation
        private readonly float[] hash = new float[256];

        /// <summary>The hash table, row by row, for the shaders.</summary>
        public float[] Table => hash;

        /// <param name="gameHash">hash(x, y) for integer lattice points 0..15, tiling at 16.</param>
        public WaveField(Func<int, int, float> gameHash)
        {
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    hash[y * 16 + x] = gameHash(x, y);
        }

        /// <summary>World-space water height at a world XZ position.</summary>
        public float Height(in WaveState s, float x, float z) => Raw(s, x, z, s.Time) * s.Scale + s.SeaLevel;

        /// <summary>Vertical speed of the surface in m/s.</summary>
        public float Rise(in WaveState s, float x, float z, float heightNow)
        {
            const float dt = 0.05f;
            float later = Raw(s, x, z, s.Time + dt * s.Speed) * s.Scale + s.SeaLevel;
            return (later - heightNow) / dt;
        }

        private float Raw(in WaveState s, float px, float pz, float time)
        {
            float x = (px + s.ShiftX) * 0.1f, z = (pz + s.ShiftZ) * 0.1f;
            float ux = x * s.Cos - z * s.Sin, uy = x * s.Sin + z * s.Cos;
            float vx = ux * RotC - uy * RotS, vy = ux * RotS + uy * RotC;
            float freq = s.Frequency, amp = s.Amplitude, chop = s.Chop, h = 0f;
            for (int i = 0; i < s.Octaves; i++)
            {
                float d = Octave((ux + time) * freq, (uy + time) * freq, chop);
                float f2 = freq * 0.7f;
                d += s.Opposing
                    ? Octave((vx - time) * f2, (vy - time) * f2, chop)
                    : Octave((vx + time * 0.5f) * f2, (vy + time * 0.5f) * f2, chop) * 1.5f;
                h += d * amp;
                float nx = (ux * RotC - uy * RotS) * s.Smooth, ny = (ux * RotS + uy * RotC) * s.Smooth;
                ux = vx = nx;
                uy = vy = ny;
                freq *= 2f;
                amp *= 0.2f;
                chop += (1f - chop) * 0.2f;
            }
            return h - s.Amplitude * 1.5f;
        }

        private float Octave(float x, float y, float chop)
        {
            float n = Noise(x, y);
            x += n; y += n;
            x -= 16f * MathF.Floor(x / 16f);
            y -= 16f * MathF.Floor(y / 16f);
            float wx = 1f - MathF.Abs(MathF.Sin(x)), wy = 1f - MathF.Abs(MathF.Sin(y));
            wx += (MathF.Abs(MathF.Cos(x)) - wx) * wx;
            wy += (MathF.Abs(MathF.Cos(y)) - wy) * wy;
            return MathF.Pow(1f - MathF.Pow(wx * wy, 0.501f), chop);
        }

        private float Noise(float x, float y)
        {
            float fx = MathF.Floor(x), fy = MathF.Floor(y);
            int x0 = (int)fx & 15, y0 = (int)fy & 15, x1 = (x0 + 1) & 15, y1 = (y0 + 1) & 15;
            x -= fx; y -= fy;
            x = x * x * (3f - 2f * x);
            y = y * y * (3f - 2f * y);
            float a = hash[y0 * 16 + x0], b = hash[y0 * 16 + x1];
            float c = hash[y1 * 16 + x0], d = hash[y1 * 16 + x1];
            a += (b - a) * x;
            c += (d - c) * x;
            return -1f + 2f * (a + (c - a) * y);
        }
    }
}
