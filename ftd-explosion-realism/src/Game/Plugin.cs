using System;
using BrilliantSkies.Core.Logger;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Modding;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    public sealed class Plugin : GamePlugin
    {
        public string name => "ftd-explosion-realism";
        public Version version => typeof(Plugin).Assembly.GetName().Version;
        public void OnSave() { }

        /// <summary>The game loads mods on a thread of its own while the main one already draws frames. Made there, the mod was now and then asked for a frame before it was ready.</summary>
        public void OnLoad() { if (!GameEvents.Callbacks.DispatchToMainThread(Begin, false)) Begin(); }

        private void Begin()
        {
            var host = new GameObject("ftd-explosion-realism") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.AddComponent<Director>();
            Log.Info("loaded, version " + version.ToString(3));
        }
    }

    internal static class Log
    {
        public static void Info(string text) => AdvLogger.LogInfo("ftd-explosion-realism: " + text, LogOptions.None);
        public static void Warn(string text) => AdvLogger.LogWarning("ftd-explosion-realism: " + text, LogOptions.None);
        public static void Error(string text, Exception e) => AdvLogger.LogException("ftd-explosion-realism: " + text, e, LogOptions.None);
    }
}
