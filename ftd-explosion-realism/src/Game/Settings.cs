using System;
using System.IO;
using FtdExplosionRealism.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>User settings, stored as ftd-explosion-realism.json beside the mod's DLL.</summary>
    public sealed class Settings
    {
        internal const float LeastAmount = 0.25f, MostAmount = 2f, LeastIntensity = 0.25f, MostIntensity = 1.5f;

        public bool Enabled = true;
        public Quality Quality = Quality.High;
        /// <summary>Multiplies the number of parcels, sparks and pieces, 0.25 to 2. The ceilings stay.</summary>
        public float Amount = 1f;
        /// <summary>How large blasts are shown, 0.25 to 1.5. Damage is the same.</summary>
        public float Intensity = 1f;
        /// <summary>Let flashes and fires light hull and land through real lights of the game.</summary>
        public bool Lights = true;
        /// <summary>Blocks that die go to pieces that fly, fall and burn. Off: the game's own single piece.</summary>
        public bool Pieces = true;
        /// <summary>Smoke of missiles, jets, engines, smoke generators and steam vents hangs in the air as solid plumes. Off: the game's own flat pictures.</summary>
        public bool Smoke = true;
        /// <summary>Fires on craft are ours. Off: the game's own flames.</summary>
        public bool Fires = true;
        /// <summary>Ctrl + key: on and off. Ctrl + Shift + key: quality. Shift + key: figures. The game uses every F key but F8.</summary>
        public KeyCode Key = KeyCode.Home;

        [JsonIgnore] public Limits Limits { get { var l = Limits.For(Quality); l.Amount = Amount; l.Intensity = Intensity; return l; } }

        private static string PathOnDisk => Path.Combine(Path.GetDirectoryName(typeof(Settings).Assembly.Location) ?? ".", "ftd-explosion-realism.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(PathOnDisk))
                {
                    var s = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(PathOnDisk)) ?? new Settings();
                    s.Tidy();
                    if (!Enum.IsDefined(typeof(Quality), s.Quality)) s.Quality = Quality.High;
                    if (s.Key == KeyCode.None || !Enum.IsDefined(typeof(KeyCode), s.Key)) s.Key = KeyCode.Home;
                    return s;
                }
            }
            catch (Exception e) { Log.Warn("ftd-explosion-realism.json is unreadable, using defaults: " + e.Message); return new Settings(); }
            var fresh = new Settings();
            fresh.Save();
            return fresh;
        }

        /// <summary>Numbers from the file, or typed in, may be anything.</summary>
        public void Tidy()
        {
            Amount = float.IsNaN(Amount) ? 1f : Math.Min(Math.Max(Amount, LeastAmount), MostAmount); Intensity = float.IsNaN(Intensity) ? 1f : Math.Min(Math.Max(Intensity, LeastIntensity), MostIntensity);
        }

        /// <summary>All as in a new file, but the key stays. In place, because others hold on to this object.</summary>
        public void Reset()
        {
            var n = new Settings(); Enabled = n.Enabled; Quality = n.Quality; Amount = n.Amount; Intensity = n.Intensity; Lights = n.Lights; Pieces = n.Pieces; Smoke = n.Smoke; Fires = n.Fires;
        }

        public void Save()
        {
            try { File.WriteAllText(PathOnDisk, JsonConvert.SerializeObject(this, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter())); }
            catch (Exception e) { Log.Warn("Could not save ftd-explosion-realism.json: " + e.Message); }
        }
    }
}
