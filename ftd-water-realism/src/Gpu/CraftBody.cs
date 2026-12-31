using System;
using System.Collections.Generic;
using FtdWaterRealism.Core;

namespace FtdWaterRealism.Gpu
{
    /// <summary>One craft's hull shape and deck water on the GPU.</summary>
    public sealed unsafe class CraftBody : IDisposable
    {
        internal readonly Resource Shape, Share, Bed, Face; internal readonly Resource? Edges;
        internal Resource Deck, DeckNext, Wet, WetNext;
        internal readonly int Width, Length, EdgeCount, Fine;
        public readonly float Low, High;
        public readonly DeckMap Map;
        internal Pose Pose, Old; internal float VelX, VelY, VelZ, AccX, AccY, AccZ; internal int Known;
        internal bool Fresh = true, BedKnown;
        /// <summary>The craft jumped, for example because the world origin moved. Its speed is unknown until the next frame.</summary>
        public volatile bool Jumped; private float pace; private bool physics;

        /// <summary>Size of the picture BedFrom needs: one pixel per cell.</summary>
        public int CellsX => Width; public int CellsZ => Length;
        public float CellSize => Map.Size / Fine;

        public CraftBody(GpuDevice gpu, DeckMap map, int mostCells)
        {
            Map = map;
            Fine = map.Size >= 0.9f && (long)map.Width * map.Length * 16 <= mostCells ? 4 : map.Size >= 0.45f && (long)map.Width * map.Length * 4 <= mostCells ? 2 : 1;
            Width = map.Width * Fine; Length = map.Length * Fine;
            var shape = new float[map.Width * map.Length * 2]; Low = float.MaxValue; High = float.MinValue; var holes = map.Holes();
            for (int i = 0; i < map.Top.Length; i++)
            {
                bool solid = map.Top[i] != DeckMap.Empty;
                shape[i * 2] = solid ? map.Top[i] : -2e6f; shape[i * 2 + 1] = solid ? map.Bottom[i] : 2e6f;
                if (holes[i] >= 0) { shape[i * 2] = map.Top[holes[i]] - 4e6f; shape[i * 2 + 1] = map.Bottom[holes[i]]; } // empty for all but the waves, see Sea.hlsl
                if (solid) { Low = MathF.Min(Low, map.Bottom[i]); High = MathF.Max(High, map.Top[i]); }
            }
            fixed (float* p = shape) Shape = gpu.Texture(map.Width, map.Length, Format.Rg32F, pixels: p, pixelBytes: 8);
            // 32 bits: at 16 the hardware rounds every write down, which drains a deck within a minute.
            Deck = gpu.Texture(Width, Length, Format.Rgba32F, write: true); DeckNext = gpu.Texture(Width, Length, Format.Rgba32F, write: true);
            Wet = gpu.Texture(Width, Length, Format.Rg16F, write: true); WetNext = gpu.Texture(Width, Length, Format.Rg16F, write: true);
            Bed = gpu.Texture(Width, Length, Format.R32F, write: true); Face = gpu.Texture(Width, Length, Format.Rgba16F, write: true);
            Share = gpu.Texture(Width, Length, Format.R16F, write: true);

            var edges = new List<F4>();
            foreach (var e in map.Edges) edges.Add(new F4(e.X, e.Y, e.Z, e.Nx > 0 ? 0 : e.Nx < 0 ? 1 : e.Nz > 0 ? 2 : 3));
            for (int z = 1; z < map.Length - 1; z++) // steps down to a lower deck pour as well
                for (int x = 1; x < map.Width - 1; x++)
                {
                    int i = z * map.Width + x; if (map.Top[i] == DeckMap.Empty) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int dx = k == 0 ? 1 : k == 1 ? -1 : 0, dz = k == 2 ? 1 : k == 3 ? -1 : 0; float next = map.Top[i + dx + dz * map.Width];
                        if (next != DeckMap.Empty && map.Top[i] - next > 0.9f) edges.Add(new F4(map.LocalX(x) + dx * map.Size * 0.5f, map.Top[i], map.LocalZ(z) + dz * map.Size * 0.5f, k));
                    }
                }
            EdgeCount = edges.Count;
            if (EdgeCount > 0) fixed (F4* p = edges.ToArray()) Edges = gpu.Structured(EdgeCount, 16, p, write: false);
        }

        /// <summary>
        /// Which cells the sea does not reach, one bit per layer from the lowest block up. Then a second bit for each: in such a cell it
        /// means a roof, so that no spray gets there either, elsewhere water with walls around it. None as long as that is not known.
        /// </summary>
        internal volatile Resource? Inside; internal float Floor; private volatile ulong[]? cells;

        /// <summary>Where a point of the ship lies: 0 out in the open, 1 in a hold that the sea does not reach, 2 there under a roof.</summary>
        internal int Room(float x, float y, float z)
        {
            var c = cells; int cx = (int)MathF.Floor((x - Map.OriginX) / Map.Size + 0.5f), cz = (int)MathF.Floor((z - Map.OriginZ) / Map.Size + 0.5f), k = (int)MathF.Floor(y - Floor);
            if (c == null || cx < 0 || cz < 0 || cx >= Map.Width || cz >= Map.Length || k < 0 || k >= Enclosure.Layers) return 0;
            int i = (cz * Map.Width + cx) * 2; return (c[i] >> k & 1) == 0 ? 0 : (c[i + 1] >> k & 1) != 0 ? 2 : 1;
        }

        /// <summary>Tell which parts of the hull stay dry, as found by Enclosure.</summary>
        /// <param name="floor">Height of the underside of the lowest layer.</param>
        /// <returns>What was known before, to be released once no picture uses it.</returns>
        public IDisposable? Enclose(GpuDevice gpu, ulong[] inside, float floor)
        {
            int n = Map.Width * Map.Length; if (inside.Length != n * 2) throw new ArgumentException("Grid size mismatch.");
            var cells = new ulong[n * 2];
            for (int i = 0; i < n; i++)
            {
                float top = Map.Top[i] == DeckMap.Empty ? 0f : Map.Top[i] - floor; // layers under the highest block of the column
                cells[i * 2] = inside[i]; cells[i * 2 + 1] = inside[n + i] | inside[i] & (top >= 64f ? ulong.MaxValue : (1ul << (int)MathF.Max(top, 0f)) - 1ul);
            }
            this.cells = cells; var before = Inside; Floor = floor; fixed (ulong* p = cells) Inside = gpu.Texture(Map.Width, Map.Length, Format.Rgba32U, pixels: p, pixelBytes: 16); return before;
        }

        /// <summary>A block was built or lost. Keep the motion history of the old shape.</summary>
        public void Inherit(CraftBody o) { pace = o.pace; physics = o.physics; Pose = o.Pose; Old = o.Old; VelX = o.VelX; VelY = o.VelY; VelZ = o.VelZ; AccX = o.AccX; AccY = o.AccY; AccZ = o.AccZ; Known = o.Known; }

        internal void Swap() { (Deck, DeckNext) = (DeckNext, Deck); }
        internal void SwapWet() { (Wet, WetNext) = (WetNext, Wet); }

        /// <summary>Update speed and smoothed acceleration from the new pose.</summary>
        /// <returns>False when the craft did not move there but was put there, by the game or the player.</returns>
        internal bool Follow(in Pose now, float dt, float own)
        {
            if (Jumped || Known == 0) { Jumped = false; Old = Pose = now; Known = 1; VelX = VelY = VelZ = AccX = AccY = AccZ = pace = 0f; return false; }
            Old = Pose; Pose = now; float x = (now.Px - Old.Px) / dt, y = (now.Py - Old.Py) / dt, z = (now.Pz - Old.Pz) / dt;
            // The game moves craft in steps of its own, so even a steady craft seems to stop and go. Only what is far off its usual pace is a jump.
            float speed = MathF.Sqrt(x * x + y * y + z * z); physics |= own > 0.02f; // a guest in a multiplayer game may never be told the speed
            bool turned = now.Fx * Old.Fx + now.Fy * Old.Fy + now.Fz * Old.Fz < 0.95f || now.Ux * Old.Ux + now.Uy * Old.Uy + now.Uz * Old.Uz < 0.95f;
            if (turned || speed > 60f + 3f * pace || physics && speed > 4f + 4f * own) { Old = now; Known = 1; return false; }
            pace += (speed - pace) * (1f - MathF.Exp(-dt * 4f));
            if (Known > 1) { float k = 1f - MathF.Exp(-dt * 8f); AccX += ((x - VelX) / dt - AccX) * k; AccY += ((y - VelY) / dt - AccY) * k; AccZ += ((z - VelZ) / dt - AccZ) * k; }
            VelX = x; VelY = y; VelZ = z; Known = 2; return true;
        }

        public void Dispose() { Inside?.Dispose(); Shape.Dispose(); Share.Dispose(); Bed.Dispose(); Face.Dispose(); Edges?.Dispose(); Deck.Dispose(); DeckNext.Dispose(); Wet.Dispose(); WetNext.Dispose(); }
    }
}
