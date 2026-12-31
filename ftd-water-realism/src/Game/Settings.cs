using System;
using System.IO;
using Newtonsoft.Json;

namespace FtdWaterRealism.Game
{
    public enum Quality { Low, Medium, High, Ultra }

    /// <summary>User settings, stored as ftd-water-realism.json beside the mod's DLL.</summary>
    public sealed class Settings
    {
        public bool Enabled = true;
        public Quality Quality = Quality.High;
        /// <summary>Draw the sea surface with this mod's shader. Off keeps the game's own sea.</summary>
        public bool Sea = true;
        public bool DeckWater = true;
        public bool Spray = true;
        /// <summary>Multiplies the amount of spray.</summary>
        public float SprayAmount = 1f;

        [JsonIgnore] public int Crafts => Pick(1, 2, 3, 4);
        [JsonIgnore] public float Range => Pick(250, 400, 700, 1000);
        [JsonIgnore] public FtdWaterRealism.Gpu.WaterOptions Gpu => new FtdWaterRealism.Gpu.WaterOptions
        {
            Grid = Pick(256, 512, 512, 1024), Cell = Pick(4, 2, 2, 1) * 0.25f, Drops = Pick(16384, 49152, 131072, 262144), DeckCells = Pick(60_000, 200_000, 400_000, 800_000),
            Levels = Pick(10, 11, 11, 11), DeckSteps = Pick(1, 2, 2, 2), Spray = SprayAmount * Pick(20, 50, 100, 160) * 0.01f
        };

        private int Pick(int low, int medium, int high, int ultra) =>
            Quality == Quality.Low ? low : Quality == Quality.Medium ? medium : Quality == Quality.High ? high : ultra;

        private static string PathOnDisk => Path.Combine(Path.GetDirectoryName(typeof(Settings).Assembly.Location) ?? ".", "ftd-water-realism.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(PathOnDisk))
                {
                    var s = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(PathOnDisk)) ?? new Settings();
                    s.SprayAmount = Math.Min(Math.Max(s.SprayAmount, 0f), 3f);
                    if (!Enum.IsDefined(typeof(Quality), s.Quality)) s.Quality = Quality.High;
                    return s;
                }
            }
            catch (Exception e) { Log.Warn("ftd-water-realism.json is unreadable, using defaults: " + e.Message); return new Settings(); }
            var fresh = new Settings();
            fresh.Save();
            return fresh;
        }

        public void Save()
        {
            try { File.WriteAllText(PathOnDisk, JsonConvert.SerializeObject(this, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter())); }
            catch (Exception e) { Log.Warn("Could not save ftd-water-realism.json: " + e.Message); }
        }
    }
}
