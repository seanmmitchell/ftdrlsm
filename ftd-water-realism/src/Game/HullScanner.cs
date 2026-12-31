using System;
using System.Diagnostics;
using FtdWaterRealism.Core;

namespace FtdWaterRealism.Game
{
    /// <summary>
    /// Builds a DeckMap from a craft's blocks a few columns at a time. Block storage is only safe on
    /// the main thread, so this runs there under a time limit instead of on a worker.
    /// </summary>
    internal sealed class HullScanner
    {
        private const int MaxCells = 24576;
        private MainConstruct? craft;
        private int minX, minY, minZ, maxY, width, length, step, column;
        private float[] top = Array.Empty<float>(), bottom = Array.Empty<float>();
        private ulong[] solid = Array.Empty<ulong>(); // one bit per layer that holds a block

        public bool Busy => craft != null;
        public void Cancel() => craft = null;

        public bool Begin(MainConstruct target)
        {
            var blocks = target.AllBasicsRestricted;
            var min = blocks.GetMin(); var max = blocks.GetMax();
            int sx = max.x - min.x + 1, sz = max.z - min.z + 1;
            if (sx <= 0 || sz <= 0 || max.y < min.y || sx > 4000 || sz > 4000) return false;
            step = 1;
            while ((sx / step + 3) * (sz / step + 3) > MaxCells) step++;
            minX = min.x; minY = min.y; minZ = min.z; maxY = max.y;
            width = (sx + step - 1) / step + 2; length = (sz + step - 1) / step + 2;
            if (top.Length != width * length) { top = new float[width * length]; bottom = new float[width * length]; }
            solid = new ulong[width * length]; // a worker may still be reading the last one
            for (int i = 0; i < top.Length; i++) { top[i] = DeckMap.Empty; bottom[i] = 0f; }
            column = 0;
            craft = target;
            return true;
        }

        /// <returns>True once every column has been read.</returns>
        public bool Continue(Stopwatch clock, double untilMs)
        {
            var blocks = craft!.AllBasicsRestricted;
            int inner = (width - 2) * (length - 2);
            while (column < inner)
            {
                int cx = column % (width - 2), cz = column / (width - 2), cell = (cz + 1) * width + cx + 1;
                int high = int.MinValue, low = int.MaxValue; ulong layers = 0;
                for (int dz = 0; dz < step; dz++)
                    for (int dx = 0; dx < step; dx++)
                    {
                        int x = minX + cx * step + dx, z = minZ + cz * step + dz;
                        for (int y = minY; y <= maxY; y++)
                        {
                            if (blocks.GetAliveBlockViaLocalPosition(x, y, z) == null) continue;
                            if (y > high) high = y; if (y < low) low = y; if (y - minY < Enclosure.Layers) layers |= 1ul << y - minY;
                        }
                    }
                solid[cell] = layers;
                if (high != int.MinValue) { top[cell] = high + 0.5f; bottom[cell] = Math.Min(low, high) - 0.5f; }
                column++;
                if ((column & 7) == 0 && clock.Elapsed.TotalMilliseconds > untilMs) return false;
            }
            craft = null;
            return true;
        }

        /// <summary>For each column the layers that hold a block. Never changed after the scan.</summary>
        public ulong[] Solid => solid; public int Width => width; public int Length => length;
        /// <summary>Underside of the lowest layer.</summary>
        public float Floor => minY - 0.5f;

        /// <summary>The finished map, or null when nothing visible from above has changed.</summary>
        public DeckMap? Result(DeckMap? current)
        {
            float ox = minX - step + (step - 1) * 0.5f, oz = minZ - step + (step - 1) * 0.5f;
            if (current != null && current.Width == width && current.Length == length && current.Size == step &&
                current.OriginX == ox && current.OriginZ == oz && Same(current.Top, top) && Same(current.Bottom, bottom)) return null;
            return new DeckMap(width, length, step, ox, oz, (float[])top.Clone(), (float[])bottom.Clone());
        }

        private static bool Same(float[] a, float[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
