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
        public bool Enabled = true;
        public Quality Quality = Quality.High;
        /// <summary>Multiplies the number of parcels, sparks and pieces, 0.25 to 2. The ceilings stay.</summary>
        public float Amount = 1f;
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

        [JsonIgnore] public Limits Limits { get { var l = Limits.For(Quality); l.Amount = Amount; return l; } }

        private static string PathOnDisk => Path.Combine(Path.GetDirectoryName(typeof(Settings).Assembly.Location) ?? ".", "ftd-explosion-realism.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(PathOnDisk))
                {
                    var s = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(PathOnDisk)) ?? new Settings();
                    s.Amount = float.IsNaN(s.Amount) ? 1f : Math.Min(Math.Max(s.Amount, 0.25f), 2f);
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

        public void Save()
        {
            try { File.WriteAllText(PathOnDisk, JsonConvert.SerializeObject(this, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter())); }
            catch (Exception e) { Log.Warn("Could not save ftd-explosion-realism.json: " + e.Message); }
        }
    }
}
