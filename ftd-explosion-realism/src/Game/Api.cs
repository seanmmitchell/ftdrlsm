using UnityEngine;

namespace FtdExplosionRealism
{
    /// <summary>
    /// For other mods, for example a water mod that wants to answer to blasts. Find this type by looking through
    /// AppDomain.CurrentDomain.GetAssemblies() for the assembly FtdExplosionRealism. Main thread only. Names and meaning stay as they are.
    /// </summary>
    public static class Api
    {
        public const int Version = 1;
        /// <summary>Blasts shown so far. The newest is number (Count - 1) % 32. Keep your own count to miss none.</summary>
        public static int Count;
        /// <summary>Place in the game's current frame, and Time.time when it went off. Kept right when the frame shifts.</summary>
        public static readonly Vector4[] Where = new Vector4[32];
        /// <summary>Radius in metres, strength 0 to 1, height above the sea in metres (negative: below), number of the blast.</summary>
        public static readonly Vector4[] What = new Vector4[32];
    }
}
