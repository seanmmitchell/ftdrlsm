using System;
using System.Runtime.InteropServices;
using FtdExplosionRealism.Core;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>
    /// cbuffer SwellNow, b9. The waves of the sea as the numbers of the game's own formula, so that whatever falls into the water
    /// meets the surface that is drawn. All 0: the sea is taken to be flat.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Swell
    {
        /// <summary>Strength in metres (0: flat), waves per 10 m, how pointed they are, how much finer the next layer is drawn.</summary>
        public F4 Form;
        /// <summary>Cosine and sine of the way they run, layers, 1 if two sets of waves run against each other.</summary>
        public F4 Turn;
        /// <summary>What the game adds to x and z of a place, the clock of the waves, level of the calm sea below the camera.</summary>
        public F4 Now;
        /// <summary>The same three when the last picture was taken. w: metres by which the calm sea sinks with the square of the distance, as the planet is round.</summary>
        public F4 Old;
    }

    /// <summary>The game's wave height (WaveQuery) without its cost: one question to the game takes 3.5 us. Common.hlsli holds the same for the card.</summary>
    public sealed class SwellShape
    {
        /// <summary>cbuffer SwellNoise, b10: 16 rows of 16 random numbers. They must come from the game, as they depend on how it rounds.</summary>
        public readonly float[] Lattice = new float[256];
        public SwellShape(Func<int, int, float> number) { for (int i = 0; i < 256; i++) Lattice[i] = number(i & 15, i >> 4); }

        /// <summary>Height of the water that a camera sees at this place. Far waves are drawn flatter.</summary>
        public float Height(in Swell s, float x, float z, V3 eye)
        {
            float dx = x - eye.X, dz = z - eye.Z, calm = s.Now.W - (dx * dx + dz * dz) * s.Old.W;
            return s.Form.X <= 0f ? calm : calm + Raw(s, x, z) * MathF.Exp(-Fade * new V3(dx, calm - eye.Y, dz).Length);
        }
        public const float Fade = 5f / 1200f;

        /// <summary>Metres above or below the calm sea, as the game's physics have it.</summary>
        public float Raw(in Swell s, float px, float pz)
        {
            float x = (px + s.Now.X) * 0.1f, z = (pz + s.Now.Y) * 0.1f, t = s.Now.Z, ux = x * s.Turn.X - z * s.Turn.Y, uy = x * s.Turn.Y + z * s.Turn.X, vx = ux * C30 - uy * S30, vy = ux * S30 + uy * C30, many = s.Form.Y, tall = s.Form.X, sharp = s.Form.Z, h = 0f;
            for (int i = 0; i < (int)s.Turn.Z; i++)
            {
                float f = many * 0.7f; h += tall * (Crests((ux + t) * many, (uy + t) * many, sharp) + (s.Turn.W > 0.5f ? Crests((vx - t) * f, (vy - t) * f, sharp) : Crests((vx + t * 0.5f) * f, (vy + t * 0.5f) * f, sharp) * 1.5f));
                float next = (ux * C30 - uy * S30) * s.Form.W; uy = vy = (ux * S30 + uy * C30) * s.Form.W; ux = vx = next; many *= 2f; tall *= 0.2f; sharp += (1f - sharp) * 0.2f;
            }
            return h - s.Form.X * 1.5f;
        }
        private const float C30 = 0.8660254f, S30 = 0.5f;

        private float Crests(float x, float y, float sharp)
        {
            float n = Lump(x, y); x += n; y += n; x -= 16f * MathF.Floor(x / 16f); y -= 16f * MathF.Floor(y / 16f);
            float a = 1f - MathF.Abs(MathF.Sin(x)), b = 1f - MathF.Abs(MathF.Sin(y)); a += (MathF.Abs(MathF.Cos(x)) - a) * a; b += (MathF.Abs(MathF.Cos(y)) - b) * b;
            return MathF.Pow(MathF.Max(1f - MathF.Pow(MathF.Max(a * b, 1e-9f), 0.501f), 1e-9f), sharp);
        }

        private float Lump(float x, float y)
        {
            float fx = MathF.Floor(x), fy = MathF.Floor(y); int x0 = (int)fx & 15, y0 = ((int)fy & 15) << 4, x1 = x0 + 1 & 15, y1 = y0 + 16 & 240; x -= fx; y -= fy; x = x * x * (3f - 2f * x); y = y * y * (3f - 2f * y);
            float a = Lattice[y0 + x0], b = Lattice[y1 + x0]; a += (Lattice[y0 + x1] - a) * x; b += (Lattice[y1 + x1] - b) * x; return 2f * (a + (b - a) * y) - 1f;
        }
    }
}
