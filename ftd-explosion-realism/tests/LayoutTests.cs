using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using static Suite;

static class LayoutTests
{
    public static void Run()
    {
        Test("layout: every struct has the same fields at the same bytes in C# and in the compiled shaders", () =>
        {
            var code = Shaders.Check("Touch", "cs_5_0"); int looked = 0;
            void Same<T>(string buffer, string variable, int most) where T : struct
            {
                var (fields, elements, bytes) = Shaders.Layout(code, buffer, variable); Check(Unsafe.SizeOf<T>() == bytes, $"{typeof(T).Name}: {Unsafe.SizeOf<T>()} bytes in C#, {bytes} in HLSL"); Check(elements == most, $"{buffer} holds {elements}, Limits says {most}");
                var ours = typeof(T).GetFields().Where(f => !f.IsStatic).ToDictionary(f => f.Name == "Count" && typeof(T) == typeof(Emitter) ? "Number" : f.Name, f => (int)Marshal.OffsetOf<T>(f.Name));
                Check(ours.Count == fields.Count, $"{typeof(T).Name}: {ours.Count} fields in C#, {fields.Count} in HLSL"); foreach (var (name, at) in ours) { Check(fields.TryGetValue(name, out int there) && there == at, $"{typeof(T).Name}.{name}: byte {at} in C#, {(fields.ContainsKey(name) ? there : "missing")} in HLSL"); looked++; }
            }
            Same<FrameData>("Frame", "", 0); Same<Cloud>("CloudList", "Clouds", Limits.MostClouds); Same<Lamp>("LampList", "Lamps", Limits.MostLamps); Same<Front>("FrontList", "Fronts", Limits.MostFronts); Same<Mark>("MarkList", "Marks", Limits.MostMarks); Same<Swell>("SwellNow", "Tide", 0); Same<Emitter>("EmitterList", "Emitters", Limits.MostEmitters); Same<Hearth>("HearthList", "Hearths", Limits.MostHearths); Same<Flame>("FlameList", "Flames", Limits.MostHearths * Limits.MostFlames);
            { var (fields, _, bytes) = Shaders.Layout(code, "AllPuffs", "$Element"); Check(Unsafe.SizeOf<Puff>() == bytes, $"Puff: {Unsafe.SizeOf<Puff>()} bytes in C#, {bytes} in HLSL"); foreach (var f in typeof(Puff).GetFields()) { Check(fields.TryGetValue(f.Name, out int there) && there == (int)Marshal.OffsetOf<Puff>(f.Name), $"Puff.{f.Name} moved"); looked++; } }
            var parcel = Shaders.Layout(code, "AllParcels", "$Element"); var spark = Shaders.Layout(code, "AllSparks", "$Element");
            Check(parcel.bytes == Picture.ParcelBytes && spark.bytes == Picture.SparkBytes, $"parcel {parcel.bytes}, spark {spark.bytes} bytes");
            foreach (var (name, at) in new[] { ("p", 0), ("age", 12), ("v", 16), ("life", 28), ("size", 32), ("heat", 36), ("mass", 40), ("mix", 44), ("tag", 48), ("seed", 52), ("light", 56) }) Check(parcel.fields.TryGetValue(name, out int there) && there == at, $"parcel.{name} moved to {there}"); // the tests read these back
            Check(looked == 61, $"{looked} fields compared");
        });

        Test("layout: arrays and rings hold what each quality asks for", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var l = Limits.For(q); Check(l.Clouds <= Limits.MostClouds && l.Lamps <= Limits.MostLamps && l.Fronts <= Limits.MostFronts && l.Marks <= Limits.MostMarks, $"{q} asks for more than the shaders hold");
                Check(l.Parcels % 64 == 0 && l.Sparks % 64 == 0 && l.Cells % 16 == 0 && l.Divide >= 1, $"{q}: odd sizes"); Check(l.Cells * l.Cells * l.Cells <= l.CellsPerPicture, $"{q}: one large cloud needs {l.Cells * l.Cells * l.Cells} cells, a picture builds {l.CellsPerPicture}, so it would never be built");
                Check(l.AtlasWidth <= 2048, $"{q}: the atlas is {l.AtlasWidth} wide, Direct3D 11 allows 2048"); Check((long)l.CellsPerPicture * 16 < 128L << 20, $"{q}: scratch buffer above 128 MB");
            }
        });

        Test("atlas: all clouds lie inside and no two overlap, at every quality", () =>
        {
            foreach (var q in Enum.GetValues<Quality>())
            {
                var l = Limits.For(q); var owner = new int[l.AtlasWidth * l.Cells * l.Cells]; int last = int.MaxValue;
                for (int i = 0; i < l.Clouds; i++)
                {
                    l.Place(i, out int x, out int y, out int z, out int n); Check(x >= 0 && y >= 0 && z >= 0 && x + n <= l.AtlasWidth && y + n <= l.Cells && z + n <= l.Cells, $"{q}: cloud {i} sticks out"); Check(n <= last && n >= 16, $"{q}: cloud {i} has side {n} after {last}"); last = n; Check(x % 2 == 0 && y % 2 == 0 && z % 2 == 0 && n % 2 == 0, $"{q}: cloud {i} does not fit the light map of half the size");
                    for (int c = z; c < z + n; c++) for (int b = y; b < y + n; b++) for (int a = x; a < x + n; a++) { ref int o = ref owner[(c * l.Cells + b) * l.AtlasWidth + a]; Check(o == 0, $"{q}: clouds {o - 1} and {i} overlap"); o = i + 1; }
                }
            }
        });
    }
}
