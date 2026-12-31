namespace FtdExplosionRealism.Core
{
    public enum Quality { Low, Medium, High, Ultra }

    /// <summary>
    /// Every ceiling of the mod. All memory is made from these numbers when the mod starts and nothing grows later.
    /// DESIGN.md says what happens when one is reached.
    /// </summary>
    public sealed class Limits
    {
        /// <summary>Array sizes in Common.hlsli. No quality may ask for more.</summary>
        public const int MostClouds = 64, MostLamps = 8, MostFronts = 8, MostMarks = 16, MostEmitters = 64, MostVents = 8, MostBlasts = 96;

        /// <summary>Cells along the side of a large cloud. Middle ones have half, small ones a quarter.</summary>
        public int Cells;
        public int Large, Middle, Small;
        /// <summary>Cells of all clouds that are rebuilt for one picture, with the coarse half of each grid (an eighth more).</summary>
        public int CellsPerPicture;
        public int Parcels, Sparks;
        /// <summary>Steps of one view ray through one cloud, and millions of steps for one picture.</summary>
        public int RaySteps; public float RayBudget;
        /// <summary>Clouds are drawn at 1/Divide of the resolution, each way.</summary>
        public int Divide;
        public int Lamps, Fronts, Marks;
        /// <summary>Metres beyond which a blast is not shown at all, and within which hulls are searched for vents.</summary>
        public float Range, HullRange;
        /// <summary>Multiplies the number of parcels and sparks. A player's setting.</summary>
        public float Amount = 1f;

        public int Clouds => Large + Middle + Small;

        public static Limits For(Quality q) => q switch
        {
            Quality.Low => new Limits { Cells = 64, Large = 1, Middle = 4, Small = 16, CellsPerPicture = 330_000, Parcels = 8192, Sparks = 2048, RaySteps = 16, RayBudget = 4f, Divide = 3, Lamps = 2, Fronts = 2, Marks = 4, Range = 1500f, HullRange = 250f },
            Quality.Medium => new Limits { Cells = 64, Large = 2, Middle = 8, Small = 24, CellsPerPicture = 660_000, Parcels = 16384, Sparks = 4096, RaySteps = 24, RayBudget = 10f, Divide = 2, Lamps = 4, Fronts = 4, Marks = 8, Range = 2500f, HullRange = 400f },
            Quality.High => new Limits { Cells = 96, Large = 3, Middle = 8, Small = 40, CellsPerPicture = 2_000_000, Parcels = 32768, Sparks = 12288, RaySteps = 36, RayBudget = 24f, Divide = 2, Lamps = 6, Fronts = 6, Marks = 12, Range = 4000f, HullRange = 600f },
            _ => new Limits { Cells = 128, Large = 3, Middle = 8, Small = 48, CellsPerPicture = 4_300_000, Parcels = 65536, Sparks = 32768, RaySteps = 56, RayBudget = 60f, Divide = 2, Lamps = 8, Fronts = 8, Marks = 16, Range = 6000f, HullRange = 900f }
        };

        /// <summary>
        /// Every cloud has a fixed place in one 3D texture. That is a row of cubes with side Cells: one per large cloud, then
        /// one per eight middle ones, then one per 64 small ones. Clouds are numbered in the same order.
        /// </summary>
        public int AtlasWidth => Cells * (Large + (Middle + 7) / 8 + (Small + 63) / 64);

        /// <summary>First cell of a cloud in that texture, and cells along its side.</summary>
        public void Place(int cloud, out int x, out int y, out int z, out int side)
        {
            int split, cube, i;
            if (cloud < Large) { split = 1; cube = cloud; i = 0; }
            else if (cloud < Large + Middle) { split = 2; i = cloud - Large; cube = Large + i / 8; i %= 8; }
            else { split = 4; i = cloud - Large - Middle; cube = Large + (Middle + 7) / 8 + i / 64; i %= 64; }
            side = Cells / split;
            x = cube * Cells + i % split * side; y = i / split % split * side; z = i / split / split * side;
        }
    }
}
