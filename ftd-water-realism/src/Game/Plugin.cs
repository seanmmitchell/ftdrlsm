using System;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Modding;
using UnityEngine;

namespace FtdWaterRealism.Game
{
    public sealed class Plugin : GamePlugin
    {
        public string name => "ftd-water-realism";
        public Version version => typeof(Plugin).Assembly.GetName().Version;
        public void OnSave() { }

        /// <summary>
        /// The game loads mods on a worker thread while the main thread already runs frames. Made there, the
        /// director could be asked for a frame before it was ready.
        /// </summary>
        public void OnLoad() { if (!GameEvents.Callbacks.DispatchToMainThread(Begin, false)) Begin(); }

        private void Begin()
        {
            var host = new GameObject("ftd-water-realism") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<WaterDirector>();
            Log.Info("loaded, version " + version.ToString(3));
        }
    }

    internal static class Log
    {
        public static void Info(string text) => AdvLogger.LogInfo("ftd-water-realism: " + text, LogOptions.None);
        public static void Warn(string text) => AdvLogger.LogWarning("ftd-water-realism: " + text, LogOptions.None);
        public static void Error(string text, Exception e) => AdvLogger.LogException("ftd-water-realism: " + text, e, LogOptions.None);
    }
}
