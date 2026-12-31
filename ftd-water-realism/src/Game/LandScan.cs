using System;
using System.Diagnostics;
using BrilliantSkies.Ftd.Terrain;
using UnityEngine;

namespace FtdWaterRealism.Game
{
    /// <summary>
    /// Heights of the land around the water, so that waves can break on it. Read from the game a few at a time, nearest
    /// first, into a square map that repeats: a place keeps its cell while the map moves along with the ship.
    /// </summary>
    internal sealed class LandScan
    {
        public const int Cells = 128; public const float Size = 4f; private const float Unknown = -60f;
        private static readonly int[] order = Order();
        private readonly long[] holds = new long[Cells * Cells];
        private int centreX, centreZ, next; private bool started;
        public readonly float[] Heights = new float[Cells * Cells];
        /// <summary>Goes up when the map changed enough to hand it on.</summary>
        public int Version { get; private set; }
        public float X => centreX * Size;
        public float Z => centreZ * Size;

        public LandScan() => Forget();

        /// <summary>World coordinates moved, so every place has a new name.</summary>
        public void Forget() { started = false; next = 0; for (int i = 0; i < holds.Length; i++) { holds[i] = long.MinValue; Heights[i] = Unknown; } Version++; }

        public void Follow(Vector3 centre, float reach, Stopwatch clock)
        {
            if (TerrainReadiness.NoTerrainInThisMode) { if (started) Forget(); return; }
            int x = Mathf.RoundToInt(centre.x / Size), z = Mathf.RoundToInt(centre.z / Size);
            if (!started || Math.Abs(x - centreX) + Math.Abs(z - centreZ) > 4) { centreX = x; centreZ = z; next = 0; started = true; Version++; }
            int rings = Math.Min((int)(reach / Size) + 6, Cells / 2 - 1), last = (2 * rings + 1) * (2 * rings + 1); if (next >= last) return;
            double until = clock.Elapsed.TotalMilliseconds + 0.25; bool changed = false; // each height takes some microseconds
            for (int k = 0; next < last; next++)
            {
                int cx = centreX + (order[next] & 255) - Cells / 2, cz = centreZ + (order[next] >> 8) - Cells / 2, i = (cz & Cells - 1) * Cells + (cx & Cells - 1);
                long name = (long)cx << 32 | (uint)cz; if (holds[i] == name) continue;
                if ((++k & 7) == 0 && clock.Elapsed.TotalMilliseconds > until) break;
                holds[i] = name; changed = true;
                Heights[i] = Mathf.Clamp(StaticTerrainAltitude.AltitudeForGameWorldPositionInMainFrame(new Vector3((cx + 0.5f) * Size, 0f, (cz + 0.5f) * Size)), Unknown, 60f);
            }
            if (changed) Version++;
        }

        private static int[] Order()
        {
            var o = new int[Cells * Cells]; for (int i = 0; i < o.Length; i++) o[i] = i / Cells << 8 | i % Cells;
            int Far(int c) { int x = (c & 255) - Cells / 2, z = (c >> 8) - Cells / 2; return Math.Max(Math.Abs(x), Math.Abs(z)); }
            Array.Sort(o, (a, b) => Far(a).CompareTo(Far(b))); return o; // square rings from the middle outwards
        }
    }
}
