using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FtdExplosionRealism.Core
{
    /// <summary>
    /// How a block died, which decides how it goes to pieces. Blown: shatters and flies. Burned: charred, sags and crumbles downwards.
    /// Cut: glowing edges, drops. Struck: a modest version of Blown, by shell, ram or anything not known.
    /// </summary>
    public enum Fate : byte { Blown, Burned, Cut, Struck }

    /// <summary>One block that has just died and is to be replaced by pieces. World axes unless said otherwise.</summary>
    public struct Wreck
    {
        /// <summary>At: centre of the block's box. The axes are those of the block.</summary>
        public Pose Box;
        /// <summary>Whole box along the block's own axes, metres.</summary>
        public V3 Size;
        /// <summary>The same centre in the axes of the craft or turret, so that the texture of a piece goes on where the hull's ends.</summary>
        public V3 InCraft;
        /// <summary>Velocity of the craft at this place, and its turning in rad/s.</summary>
        public V3 Speed, Spin;
        /// <summary>How much of its box is solid: 1 for a cube, about a half for a slope. Weight comes from this and the matter, not from the game.</summary>
        public float Fill;
        public Fate Fate; public Matter Matter;
        /// <summary>Which material draws it, 0 to PieceLimits.MostLooks - 1.</summary>
        public byte Look;
        /// <summary>Paint as the game gives it to a block's corners: red in the low byte, then green, blue, how much paint.</summary>
        public uint Paint;
        /// <summary>Slot in Pieces.Carriers of the craft or turret it was part of.</summary>
        public int Carrier;
        public uint Seed;
    }

    /// <summary>A craft or turret near pieces. They bounce off it, lie on it and move with it. It never feels them.</summary>
    public struct Carrier
    {
        public bool Here; public Pose Pose;
        /// <summary>Velocity of its centre of mass, turning in rad/s, and that centre. World axes.</summary>
        public V3 Speed, Spin, Centre;
        /// <summary>Its blocks. Cells of blocks that are killed do not stop a piece.</summary>
        public IHull? Grid;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public V3 SpeedAt(V3 at) => Speed + V3X.Cross(Spin, at - Centre);
    }

    /// <summary>A recent blast, as pieces feel it.</summary>
    public struct Gust { public V3 At, Carry; public float Size, Age; public Cause Cause; public Medium Medium; public Contact Contact; public int Vents; }

    /// <summary>Recent blasts with their openings. Vents of blast i start at i * Limits.MostVents, in world axes. Filled by Stage.Blowing.</summary>
    public sealed class Gusts
    {
        public const int Most = 32;
        public readonly Gust[] List = new Gust[Most]; public readonly Vent[] Vents = new Vent[Most * Limits.MostVents]; public int Count;
    }

    /// <summary>Sea and land below a place, Blast.Nothing if there is none. May be slow: pieces ask seldom.</summary>
    public interface IPieceGround { float OverSea(V3 at); float OverLand(V3 at); }

    /// <summary>What a piece does besides being seen. The Stage makes smoke, sparks and drops of it.</summary>
    public enum PieceDeed : byte { Splash, Dust, Smoke, Embers, Ash }
    /// <summary>Size: of the piece in metres. Heat: 0 to 1. Seconds: over which it happened, for trails.</summary>
    /// <remarks>OverSea, OverLand: metres down to them, or Blast.Nothing.</remarks>
    public struct PieceEvent { public V3 At, Speed; public float Size, Heat, Seconds, OverSea, OverLand; public PieceDeed Deed; public Matter Matter; }

    /// <summary>One piece. At and Turn: its centre of mass and rotation, in world axes, or in those of its carrier while it Rides.</summary>
    public struct Chunk
    {
        public V3 At, Speed, Spin; public Q4 Turn;
        /// <summary>Half extents the shape is stretched to. Scale: 1 at birth, less as it crumbles or fades.</summary>
        public V3 Half; public float Scale;
        /// <summary>One over its mass in tonnes, metres of its widest radius, density against water.</summary>
        public float Light, Radius, Density;
        public float Age, Life, Heat, Char;
        /// <summary>Seconds it still hangs where the block was, and seconds it has hardly moved.</summary>
        public float Hold, Still;
        /// <summary>Metres down to sea and land when last asked, and when to ask again.</summary>
        public float OverSea, OverLand, AskAt;
        /// <summary>Where the middle of the shape was in the axes of the craft, for the texture.</summary>
        public V3 Grain;
        public uint Paint, Seed; public ushort Shape; public sbyte Carrier; public byte Look; public Matter Matter; public Fate Fate; public bool Used, Rides, Wet;
    }

    /// <summary>
    /// Corner of a piece as the mesh wants it. The game's shader for blocks with a UV map reads all five. Normal and Tangent: four signed bytes.
    /// Colour: paint, see PieceWriter.Paint. Uv: two halves, metres on the surface.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PieceVertex { public V3 At; public uint Normal, Tangent, Colour, Uv; }

    /// <summary>Every ceiling of the pieces. PIECES.md says what happens when one is reached.</summary>
    public sealed class PieceLimits
    {
        /// <summary>Materials drawn at once, craft pieces can touch at once, corners any shape may have, all told for one picture.</summary>
        public const int MostLooks = 8, MostCarriers = 16, MostCorners = 48, MostEvents = 48;
        public int Pieces, PerBlock, BlocksPerFrame;
        /// <summary>Of the one mesh. Indices have 16 bits, so never more than 65535 corners.</summary>
        public int Vertices, Indices;
        /// <summary>Cells of craft read, and questions about sea and land asked, in one frame.</summary>
        public int Reads, Asks;
        /// <summary>Metres beyond which blocks keep the game's own piece, and beyond which pieces throw no shadow.</summary>
        public float Range, ShadowRange;

        public static PieceLimits For(Quality q) => q switch
        {
            Quality.Low => new PieceLimits { Pieces = 96, PerBlock = 3, BlocksPerFrame = 8, Vertices = 6_000, Indices = 12_000, Reads = 400, Asks = 8, Range = 150f, ShadowRange = 0f },
            Quality.Medium => new PieceLimits { Pieces = 256, PerBlock = 5, BlocksPerFrame = 16, Vertices = 14_000, Indices = 28_000, Reads = 900, Asks = 16, Range = 300f, ShadowRange = 120f },
            Quality.High => new PieceLimits { Pieces = 600, PerBlock = 8, BlocksPerFrame = 24, Vertices = 30_000, Indices = 60_000, Reads = 1800, Asks = 24, Range = 500f, ShadowRange = 250f },
            _ => new PieceLimits { Pieces = 1200, PerBlock = 12, BlocksPerFrame = 40, Vertices = 60_000, Indices = 120_000, Reads = 3600, Asks = 40, Range = 800f, ShadowRange = 400f }
        };
    }

    /// <summary>A rotation.</summary>
    public struct Q4
    {
        public float X, Y, Z, W;
        public Q4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public static readonly Q4 None = new Q4(0f, 0f, 0f, 1f);
        /// <summary>First b, then a.</summary>
        public static Q4 operator *(Q4 a, Q4 b) => new Q4(a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y, a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X, a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W, a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
        public Q4 Back => new Q4(-X, -Y, -Z, W);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public V3 Turn(V3 v) { var u = new V3(X, Y, Z); var t = V3X.Cross(u, v) * 2f; return v + t * W + V3X.Cross(u, t); }
        /// <summary>Turned by a spin in rad/s, world axes, for so long. Stays of length one.</summary>
        public Q4 After(V3 spin, float seconds)
        {
            var h = spin * (0.5f * seconds); var d = new Q4(h.X, h.Y, h.Z, 0f) * this; float x = X + d.X, y = Y + d.Y, z = Z + d.Z, w = W + d.W, k = 1f / MathF.Sqrt(x * x + y * y + z * z + w * w);
            return new Q4(x * k, y * k, z * k, w * k);
        }
        /// <summary>From axes at right angles, each of length one.</summary>
        public static Q4 From(in Pose p)
        {
            float a = p.Right.X, b = p.Up.Y, c = p.Ahead.Z, t = a + b + c;
            if (t > 0f) { float s = MathF.Sqrt(t + 1f) * 2f; return new Q4((p.Up.Z - p.Ahead.Y) / s, (p.Ahead.X - p.Right.Z) / s, (p.Right.Y - p.Up.X) / s, s * 0.25f); }
            if (a > b && a > c) { float s = MathF.Sqrt(1f + a - b - c) * 2f; return new Q4(s * 0.25f, (p.Up.X + p.Right.Y) / s, (p.Ahead.X + p.Right.Z) / s, (p.Up.Z - p.Ahead.Y) / s); }
            if (b > c) { float s = MathF.Sqrt(1f + b - a - c) * 2f; return new Q4((p.Up.X + p.Right.Y) / s, s * 0.25f, (p.Ahead.Y + p.Up.Z) / s, (p.Ahead.X - p.Right.Z) / s); }
            { float s = MathF.Sqrt(1f + c - a - b) * 2f; return new Q4((p.Ahead.X + p.Right.Z) / s, (p.Ahead.Y + p.Up.Z) / s, s * 0.25f, (p.Right.Y - p.Up.X) / s); }
        }
    }

    public static class V3X
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static V3 Cross(V3 a, V3 b) => new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        /// <summary>From the world into the axes of a pose.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static V3 Into(this in Pose p, V3 v) => new V3(V3.Dot(v, p.Right), V3.Dot(v, p.Up), V3.Dot(v, p.Ahead));
    }
}
