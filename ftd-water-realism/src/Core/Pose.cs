namespace FtdWaterRealism.Core
{
    /// <summary>Rigid craft-to-world transform. Columns are the craft's right, up and forward axes.</summary>
    public struct Pose
    {
        public float Px, Py, Pz;
        public float Rx, Ry, Rz, Ux, Uy, Uz, Fx, Fy, Fz;

        public float WorldX(float x, float y, float z) => Px + Rx * x + Ux * y + Fx * z;
        public float WorldY(float x, float y, float z) => Py + Ry * x + Uy * y + Fy * z;
        public float WorldZ(float x, float y, float z) => Pz + Rz * x + Uz * y + Fz * z;

        public static Pose Level(float height) => new Pose { Py = height, Rx = 1f, Uy = 1f, Fz = 1f };
    }
}
