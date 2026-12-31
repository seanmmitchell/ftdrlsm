using System.Runtime.InteropServices;
using FtdWaterRealism.Core;

namespace FtdWaterRealism.Gpu
{
    [StructLayout(LayoutKind.Sequential)]
    public struct F4
    {
        public float X, Y, Z, W;
        public F4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
    }

    /// <summary>Four columns, the memory order of both Unity and HLSL.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct F44 { public F4 A, B, C, D; }

    /// <summary>Matches cbuffer Frame in Common.hlsli.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameData
    {
        public F44 ViewProj, InvViewProj;
        /// <remarks>SunLight.W, set after Light, says how far under the waves the eye is, or 0 when it is above them.</remarks>
        public F4 Eye, Sun, SunLight, Ambient, Fog, Wave, WaveB, WaveDir, SeaPlane, Body, Screen, Grid, GridOld, Hull, DryPos, DrySize;
        public F44 DryTurn;
        public F4 Land;
        /// <summary>Outline of the leading ship from above: way ahead x and z, half width, half length. Wind chop dies down under it.</summary>
        public F4 Berth;
        internal F4 Sudden;

        /// <summary>
        /// Set the light. The game's daylight is nearly all flat ambient light, which would make water look painted, so
        /// part of it is moved to the sun. White foam ends up as bright as a white block of the game, never brighter.
        /// </summary>
        public void Light(F4 sun, F4 ambient)
        {
            float sunny = (sun.X + sun.Y + sun.Z) / 3f, flat = (ambient.X + ambient.Y + ambient.Z) / 3f, moved = sunny > 0.02f ? 0.45f : 0f, k = sunny > 0.02f ? 1f + moved * flat / sunny : 1f;
            float total = flat * (1f - moved) + sunny * k * 0.9f, dim = total > 0.86f ? 0.86f / total : 1f;
            SunLight = new F4(sun.X * k * dim, sun.Y * k * dim, sun.Z * k * dim, 0f); dim *= 1f - moved; Ambient = new F4(ambient.X * 0.90f * dim, ambient.Y * dim, ambient.Z * 1.10f * dim, 0f);
        }
    }

    /// <summary>Matches cbuffer Hulls in Water.hlsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct HullsData { public fixed float V[4 * 20]; } // for each craft its axes and position, its map, and the size of that

    /// <summary>Matches cbuffer Craft in Common.hlsli.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CraftData
    {
        public F4 Right, Up, Ahead, OldRight, OldUp, OldAhead, Map, Cells, Push, Region, Extent;
        public void Set(in Pose now, in Pose old)
        {
            Right = new F4(now.Rx, now.Ry, now.Rz, now.Px); Up = new F4(now.Ux, now.Uy, now.Uz, now.Py); Ahead = new F4(now.Fx, now.Fy, now.Fz, now.Pz);
            OldRight = new F4(old.Rx, old.Ry, old.Rz, old.Px); OldUp = new F4(old.Ux, old.Uy, old.Uz, old.Py); OldAhead = new F4(old.Fx, old.Fy, old.Fz, old.Pz);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RippleData { public F4 Patch, Wind, PatchB; }

    /// <summary>Everything the render thread needs for one picture. Filled on the main thread.</summary>
    public sealed class FrameInput
    {
        public FrameData Data;
        public float Seconds;          // game time since the previous frame, zero while paused
        public float WaveTimeOld;
        public bool DrawSea, DrawDeck, DrawSpray, Linear, NewOrigin;
        /// <summary>A fresh picture of craft Seen from above, or -1.</summary>
        public int Seen = -1; public System.IntPtr Above; public float AboveFar, AboveNear;
        /// <summary>Height of the land above calm water, in a square map that repeats: the world cell x lies at x mod LandCells. A new version is sent to the GPU.</summary>
        public float[]? Land; public int LandCells, LandVersion; public float LandX, LandZ, LandSize;
        public System.IntPtr SkyCube;  // the game's sky, when it changed and every five seconds, otherwise zero
        /// <summary>A texture (R32F, as large as the picture) to fill with the depths of all that is solid and of the sea, or zero.</summary>
        public System.IntPtr Depths;
        public readonly CraftBody?[] Crafts = new CraftBody?[WaterGpu.MaxCrafts];
        public readonly Pose[] Poses = new Pose[WaterGpu.MaxCrafts];
        /// <summary>Metres per second according to the game's physics, or NaN when unknown.</summary>
        public readonly float[] Speeds = { float.NaN, float.NaN, float.NaN, float.NaN };
    }
}
