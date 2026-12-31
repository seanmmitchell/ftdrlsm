using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FtdExplosionRealism.Core
{
    /// <summary>A point or direction. Core and Gpu use no Unity types, so that tests and the lab can run them.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct V3
    {
        private const MethodImplOptions Fast = MethodImplOptions.AggressiveInlining; // the game's old compiler does not do it by itself
        public float X, Y, Z;
        [MethodImpl(Fast)] public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static readonly V3 Up = new V3(0f, 1f, 0f);
        [MethodImpl(Fast)] public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        [MethodImpl(Fast)] public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        [MethodImpl(Fast)] public static V3 operator *(V3 a, float k) => new V3(a.X * k, a.Y * k, a.Z * k);
        [MethodImpl(Fast)] public static float Dot(V3 a, V3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public float Length => MathF.Sqrt(Dot(this, this));
        /// <summary>Length one, or the other direction if this one has no length.</summary>
        public V3 Unit(V3 otherwise) { float n = Length; return n > 1e-5f ? this * (1f / n) : otherwise; }
        public bool Finite => !float.IsNaN(X + Y + Z) && !float.IsInfinity(X + Y + Z);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct F4
    {
        public float X, Y, Z, W;
        public F4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public F4(V3 v, float w) { X = v.X; Y = v.Y; Z = v.Z; W = w; }
        public V3 Xyz => new V3(X, Y, Z);
    }

    /// <summary>Four columns, the memory order of both Unity and HLSL.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct F44 { public F4 A, B, C, D; }

    /// <summary>Rigid transform from a craft or turret to the world. The axes are its right, up and forward.</summary>
    public struct Pose
    {
        public V3 At, Right, Up, Ahead;
        public V3 Turn(V3 v) => Right * v.X + Up * v.Y + Ahead * v.Z;
        public V3 Point(V3 v) => At + Turn(v);
        public static Pose Level(V3 at) => new Pose { At = at, Right = new V3(1f, 0f, 0f), Up = V3.Up, Ahead = new V3(0f, 0f, 1f) };
    }
}
