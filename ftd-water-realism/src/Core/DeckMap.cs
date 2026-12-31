using System;
using System.Collections.Generic;

namespace FtdWaterRealism.Core
{
    /// <summary>One side of a hull cell that faces open air or sea.</summary>
    public struct EdgeFace
    {
        public int Cell;
        public sbyte Nx, Nz;
        /// <summary>Craft-local position of the middle of the face, at deck height.</summary>
        public float X, Y, Z;
    }

    /// <summary>
    /// Height map of a craft seen from above, in craft space. Immutable once built, so workers can
    /// share it. The grid always has a one-cell empty border, which the solver relies on.
    /// </summary>
    public sealed class DeckMap
    {
        public const float Empty = float.NegativeInfinity;

        public readonly int Width, Length;
        public readonly float Size, OriginX, OriginZ;
        /// <summary>Top of the highest block in each column, or <see cref="Empty"/>.</summary>
        public readonly float[] Top;
        /// <summary>Underside of the lowest block in each column.</summary>
        public readonly float[] Bottom;
        public readonly EdgeFace[] Edges;
        public readonly float Keel;

        public DeckMap(int width, int length, float size, float originX, float originZ, float[] top, float[] bottom)
        {
            if (top.Length != width * length || bottom.Length != top.Length) throw new ArgumentException("Grid size mismatch.");
            Width = width; Length = length; Size = size; OriginX = originX; OriginZ = originZ;
            Top = top; Bottom = bottom;
            var edges = new List<EdgeFace>();
            Keel = float.PositiveInfinity;
            for (int z = 0; z < length; z++)
                for (int x = 0; x < width; x++)
                {
                    int i = z * width + x;
                    if (top[i] == Empty) continue;
                    if (x == 0 || z == 0 || x == width - 1 || z == length - 1) throw new ArgumentException("The border must be empty.");
                    Keel = MathF.Min(Keel, bottom[i]);
                    if (top[i - 1] == Empty) edges.Add(Face(i, x, z, -1, 0));
                    if (top[i + 1] == Empty) edges.Add(Face(i, x, z, 1, 0));
                    if (top[i - width] == Empty) edges.Add(Face(i, x, z, 0, -1));
                    if (top[i + width] == Empty) edges.Add(Face(i, x, z, 0, 1));
                }
            Edges = edges.ToArray();
        }

        /// <summary>
        /// For each empty column with ship all round it, such as a hole shot through the bottom, the nearest column that holds
        /// a block. Otherwise -1. The water in such a hole moves along with the ship.
        /// </summary>
        public int[] Holes()
        {
            int n = Width * Length; var near = new int[n]; var next = new Queue<int>(); for (int i = 0; i < n; i++) near[i] = Top[i] == Empty ? -2 : i;
            void Spread(int i, int to) { if (near[i] == -2) { near[i] = to; next.Enqueue(i); } }
            void Around(int i, int to) { int x = i % Width; if (x > 0) Spread(i - 1, to); if (x < Width - 1) Spread(i + 1, to); if (i >= Width) Spread(i - Width, to); if (i < n - Width) Spread(i + Width, to); }
            Spread(0, -1); while (next.Count > 0) Around(next.Dequeue(), -1); // the open sea; the border is always empty
            for (int i = 0; i < n; i++) if (near[i] == i) Around(i, i);
            while (next.Count > 0) { int i = next.Dequeue(); Around(i, near[i]); }
            for (int i = 0; i < n; i++) if (near[i] == i) near[i] = -1;
            return near;
        }

        public float LocalX(int x) => OriginX + x * Size;
        public float LocalZ(int z) => OriginZ + z * Size;

        private EdgeFace Face(int cell, int x, int z, int nx, int nz) => new EdgeFace
        {
            Cell = cell, Nx = (sbyte)nx, Nz = (sbyte)nz,
            X = LocalX(x) + nx * Size * 0.5f, Y = Top[cell], Z = LocalZ(z) + nz * Size * 0.5f
        };
    }
}
