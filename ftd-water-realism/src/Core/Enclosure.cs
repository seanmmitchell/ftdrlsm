using System.Collections.Generic;

namespace FtdWaterRealism.Core
{
    /// <summary>
    /// Finds the parts of a hull that stay dry. The sea is raised one layer at a time from the keel up and flows into every
    /// cell that it can get to. What it has filled when it stands at the ship's waterline is flooded. Rooms with openings
    /// above that stay dry, even when a wave outside is higher for a moment.
    /// </summary>
    public static class Enclosure
    {
        /// <summary>Layers that are looked at, counted from the lowest block. No ship lies deeper in the water than that.</summary>
        public const int Layers = 64;

        /// <summary>How many cells under the waterline have water in them and walls on all four sides: 0 for a hull that is tight.</summary>
        public static int Flooded(int width, int length, ulong[] solid, ulong[] inside, int water)
        {
            if (water < 0) return 0; int n = width * length, count = 0; ulong below = water >= Layers - 1 ? ulong.MaxValue : (1ul << water + 1) - 1ul; ulong[] right = new ulong[n], ahead = new ulong[n], back = new ulong[width];
            for (int i = n - 1; i >= 0; i--) { if (i % width < width - 1) right[i] = right[i + 1] | solid[i + 1]; if (i < n - width) ahead[i] = ahead[i + width] | solid[i + width]; }
            ulong left = 0ul;
            for (int i = 0; i < n; i++)
            {
                int x = i % width; if (x == 0) left = 0ul;
                for (ulong wet = ~solid[i] & ~inside[i] & left & right[i] & back[x] & ahead[i] & below; wet != 0ul; wet &= wet - 1ul) count++;
                left |= solid[i]; back[x] |= solid[i];
            }
            return count;
        }

        /// <param name="solid">For each column of the map, one bit per layer that holds a block. The border columns are empty.</param>
        /// <param name="water">The highest layer under water while the ship floats at rest. Negative when it does not touch the sea: waves still come up from below then, as if it just did.</param>
        /// <returns>
        /// For each column, one bit per layer where no sea may show. That includes blocks inside the ship, but not those that the
        /// sea touches: they may be slopes, with sea on part of their cell. After those of all columns follow as many again, for
        /// water with walls on three sides or all round, as in a flooded hull.
        /// </returns>
        public static ulong[] Find(int width, int length, ulong[] solid, int water)
        {
            int n = width * length; ulong[] tight = new ulong[n], reached = new ulong[n], level = new ulong[n], flooded = new ulong[n], sea = new ulong[n], inside = new ulong[n * 2];
            bool Border(int i) { int x = i % width, z = i / width; return x == 0 || z == 0 || x == width - 1 || z == length - 1; }
            for (int i = 0; i < n; i++)
            {
                if (Border(i)) { reached[i] = level[i] = flooded[i] = ulong.MaxValue; continue; }
                // A gap of a single block, such as one for a shaft, counts as sealed.
                ulong s = solid[i], up = s >> 1, down = s << 1, across = solid[i - 1] & solid[i + 1], along = solid[i - width] & solid[i + width];
                tight[i] = ~s & (across & along | across & up & down | along & up & down);
            }

            Stack<int> now = new Stack<int>(), above = new Stack<int>(); // column * Layers + layer
            for (int top = 0; top < Layers; top++)
            {
                (now, above) = (above, now);
                for (int x = 1; x < width - 1; x++) { now.Push((width + x) * Layers + top); now.Push(((length - 2) * width + x) * Layers + top); }
                for (int z = 1; z < length - 1; z++) { now.Push((z * width + 1) * Layers + top); now.Push((z * width + width - 2) * Layers + top); }
                if (top == 0) for (int i = 0; i < n; i++) now.Push(i * Layers); // there is sea under the ship as well
                while (now.Count > 0)
                {
                    int cell = now.Pop(), i = cell / Layers, y = cell % Layers; ulong bit = 1ul << y;
                    if (((solid[i] | tight[i] | reached[i]) & bit) != 0) continue;
                    reached[i] |= bit; if (y == top) level[i] |= bit; // otherwise it came over an edge that is higher than this cell
                    now.Push(cell - Layers); now.Push(cell + Layers); now.Push(cell - width * Layers); now.Push(cell + width * Layers);
                    if (y > 0) now.Push(cell - 1);
                    if (y < top) now.Push(cell + 1); else if (y + 1 < Layers) above.Push(cell + 1);
                }
                if (top == System.Math.Max(water, 0) || top == Layers - 1 && water >= Layers) System.Array.Copy(reached, flooded, n);
            }

            // Waves rise from the sea below them and wash over open decks.
            for (int i = 0; i < n; i++)
            {
                ulong air = ~solid[i], roof = solid[i]; for (int k = 1; k < Layers; k <<= 1) roof |= roof >> k;
                ulong rising = flooded[i]; for (int y = 1; y < Layers; y++) rising |= rising << 1 & air & 1ul << y;
                sea[i] = Border(i) ? ulong.MaxValue : rising | level[i] & ~roof;
            }
            // They also reach under a beam and into the frame of a window, but no further: one cell from open water.
            for (int i = 0; i < n; i++) reached[i] = Border(i) ? ulong.MaxValue : sea[i] | level[i] & (sea[i - 1] | sea[i + 1] | sea[i - width] | sea[i + width]);
            for (int i = 0; i < n; i++)
            {
                if (Border(i)) continue;
                ulong own = reached[i], beside = reached[i - 1] | reached[i + 1] | reached[i - width] | reached[i + width] | own << 1 | own >> 1 | 1ul;
                inside[i] = ~own & ~((solid[i] | tight[i]) & beside);
            }
            // Look along each row and column both ways for a wall.
            ulong[] left = new ulong[n], right = new ulong[n], back = new ulong[n], ahead = new ulong[n];
            for (int i = 0; i < n; i++) { if (i % width > 0) left[i] = left[i - 1] | solid[i - 1]; if (i >= width) back[i] = back[i - width] | solid[i - width]; }
            for (int i = n - 1; i >= 0; i--) { if (i % width < width - 1) right[i] = right[i + 1] | solid[i + 1]; if (i < n - width) ahead[i] = ahead[i + width] | solid[i + width]; }
            for (int i = 0; i < n; i++) inside[n + i] = ~solid[i] & ~inside[i] & (left[i] & right[i] & (back[i] | ahead[i]) | back[i] & ahead[i] & (left[i] | right[i]));
            return inside;
        }
    }
}
