namespace FtdExplosionRealism.Core
{
    /// <summary>What went off. The game rarely says, so Shell means "do not know" as well.</summary>
    public enum Cause : byte { Shell, Flak, Magazine, Fuel, Nuke }

    /// <summary>What surrounds the blast. Sea: the fireball touches the surface. Deep: it starts below it.</summary>
    public enum Medium : byte { Air, Ground, Sea, Deep }

    /// <summary>Free: nothing near. Skin: on the outside of a hull. Inside: enclosed, so it can only leave through vents.</summary>
    public enum Contact : byte { Free, Skin, Inside }

    /// <summary>What was hit or torn open. It decides the colour of dust, fragments and sparks.</summary>
    public enum Matter : byte { Metal, Alloy, Wood, Stone, Glass, Rubber, Earth, Sand }

    /// <summary>One explosion as the game reported it. Places are in the game's current frame, sizes in metres.</summary>
    public struct Blast
    {
        public V3 At;
        /// <summary>Radius in which the game does damage. Energy goes with size^(10/3).</summary>
        public float Size;
        public Cause Cause; public Medium Medium; public Contact Contact; public Matter Matter;
        /// <summary>Unit vector away from the hull or ground that is close, or zero.</summary>
        public V3 Normal;
        /// <summary>Height above the waves. Negative under water, Nothing when there is no sea.</summary>
        public float OverSea;
        /// <summary>Height above the land, or Nothing.</summary>
        public float OverLand;
        /// <summary>Velocity of the craft it happened on.</summary>
        public V3 Carry;
        /// <summary>Makes each blast different and each test repeatable.</summary>
        public uint Seed;
        public const float Nothing = 1e6f;
    }

    /// <summary>An opening through which an enclosed blast leaves, in the axes of the craft or turret it belongs to.</summary>
    public struct Vent
    {
        /// <summary>Middle of the opening, and the way out.</summary>
        public V3 At, Normal;
        /// <summary>Square metres open, and how many of them this blast tore open.</summary>
        public float Area, Fresh;
        /// <summary>Metres the fire travels inside to get here.</summary>
        public float Distance;
        public Matter Matter;
    }

    /// <summary>The blocks of one craft or turret. In the game HullGrid reads the real grid, tests make their own.</summary>
    public interface IHull
    {
        /// <summary>First and last cell in use along each axis.</summary>
        void Bounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1);
        /// <summary>One cell: Air, Whole or Broken. A killed block stays in the game's grid, which is how a hole is known.</summary>
        byte Cell(int x, int y, int z);
        /// <summary>Cells z0 to z1 of one column. Writes to cell[at], cell[at + 1] and so on, and only where there is a block.</summary>
        void Column(int x, int y, int z0, int z1, byte[] cell, byte[] matter, int at);
    }

    public static class Cells { public const byte Air = 0, Whole = 1, Broken = 2; }
}
