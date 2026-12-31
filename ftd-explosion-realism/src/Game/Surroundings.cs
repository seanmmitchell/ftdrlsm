using System;
using System.Reflection;
using BrilliantSkies.Core.Enumerations;
using BrilliantSkies.Core.SeaSurface;
using BrilliantSkies.Core.UniverseRepresentation;
using BrilliantSkies.Environments;
using BrilliantSkies.Ftd.Planets.World;
using BrilliantSkies.Ftd.Terrain;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdExplosionRealism.Game
{
    /// <summary>Sea, land, wind and light, read from the game.</summary>
    internal sealed class Surroundings
    {
        private Light? sun; private WaveSettings? waves; private IEnvInputs? inputs; private bool land; private float nextLight, nextSun, seconds, damp = 0.5f; private F4 toSun = new F4(0f, 1f, 0f, 0f), sunLight, ambient = new F4(0.7f, 0.7f, 0.7f, 0f);

        /// <summary>Once per frame, before anything else here.</summary>
        public void Look(IEnvironmentManager env, IEnvInputs inputs)
        {
            this.inputs = inputs; var ocean = env.Ocean; waves = inputs.RenderOcean && ocean != null && ocean.Hydrofoam != null ? env.GetCurrentWaveSettings() : null; land = !TerrainReadiness.NoTerrainInThisMode;
        }

        // ---- waves ----
        private SwellShape? shape; private Swell swell; private bool asked, trusted; private int looks;
        private float Calm(Vector3 at) => UniMath.MainFrame.GetWaterHeightAtFramePoint(waves!, at, QueryType.Waveless);
        /// <summary>
        /// The waves as numbers for our own copy of the game's formula, which costs next to nothing where a question to the game takes
        /// 3.5 us. Now and then one place is compared. Should the game or another mod come to use other waves, the sea counts as flat.
        /// </summary>
        public void Tell(Stage stage, Vector3 eye)
        {
            if (waves == null || !(waves.Amplitude > 0.02f)) { stage.Sea(default, null); return; }
            if (!asked) { asked = true; try { var m = typeof(WaveQuery).GetMethod("Hash", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingMethodException("WaveQuery", "Hash"); var hash = (Func<Vector2, float, float>)Delegate.CreateDelegate(typeof(Func<Vector2, float, float>), m); shape = new SwellShape((x, y) => hash(new Vector2(x, y), 16f)); } catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("the waves of this game version are unknown, so spray falls onto a flat sea: " + e.Message); } }
            if (shape == null) { stage.Sea(default, null); return; }
            float turn = waves.direction * Mathf.Deg2Rad, level = Calm(eye); swell.Form = new F4(waves.Amplitude, waves.frequency, waves.chop, waves.Smooth); swell.Turn = new F4(Mathf.Cos(turn), Mathf.Sin(turn), Mathf.Min(waves.VertComplexity, 8), waves.opposingWaves ? 1f : 0f); swell.Now = new F4(WaveSettings.Shift.x, WaveSettings.Shift.z, waves.Time, level);
            if (looks % 60 == 0)
            {
                float worst = 0f; for (int i = 0; i < (looks == 0 ? 16 : 1); i++) { var at = eye + new Vector3((i % 4 - 2) * 37.3f + looks % 97, 0f, (i / 4 - 2) * 41.9f); worst = Mathf.Max(worst, Mathf.Abs(shape.Raw(swell, at.x, at.z) + Calm(at) - UniMath.MainFrame.GetWaterHeightAtFramePoint(waves, at, QueryType.Full))); }
                bool same = worst < 0.05f + 0.02f * waves.Amplitude; if (same != trusted || looks == 0) { string found = $"waves of {waves.Amplitude:F1} m, ours differ from the game's by up to {worst * 1000f:F1} mm"; if (same) Log.Info(found); else Log.Warn(found + ". Spray falls onto a flat sea."); }
                trusted = same; swell.Old = new F4(0f, 0f, 0f, (level - Calm(eye + new Vector3(1000f, 0f, 0f))) * 1e-6f);
            }
            looks++; stage.Sea(swell, trusted ? shape : null);
        }

        /// <summary>Which way the air moves, in metres per second. None if the game says something senseless.</summary>
        public static Vector3 Wind { get { var wind = WorldSpecification.i?.Physics?.WindDirectionAndMagnitude ?? default; return wind.sqrMagnitude < 1e4f ? wind : default; } }

        public float OverSea(Vector3 at) => waves == null ? Blast.Nothing : at.y - UniMath.MainFrame.GetWaterHeightAtFramePoint(waves, at, QueryType.Full);
        public float OverLand(Vector3 at) => land ? at.y - Ground(at) : Blast.Nothing;
        private static float Ground(Vector3 at) => StaticTerrainAltitude.AltitudeForGameWorldPositionInMainFrame(new Vector3(at.x, 0f, at.z));

        /// <summary>Which way the land faces, over two metres.</summary>
        public static Vector3 Slope(Vector3 at) { float h = Ground(at); return new Vector3(h - Ground(at + new Vector3(2f, 0f, 0f)), 2f, h - Ground(at + new Vector3(0f, 0f, 2f))).normalized; }

        /// <summary>Everything of the frame data that comes from the game.</summary>
        public void Describe(ref FrameData d, Camera camera)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear; if (Time.unscaledTime >= nextLight) { nextLight = Time.unscaledTime + 0.2f; ReadLight(linear); }
            // The game renders into a texture, which Unity stores upside down compared with the screen.
            var m = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix; d.ViewProj = Matrix(m); d.InvViewProj = Matrix(m.inverse);
            var eye = camera.transform.position; seconds = (seconds + Time.deltaTime) % 3000f; d.Eye = new F4(eye.x, eye.y, eye.z, seconds);
            d.Sun = new F4(toSun.X, toSun.Y, toSun.Z, linear ? 0f : 1f); d.Light(sunLight, ambient);
            var fog = Light(RenderSettings.fogColor, 1f, linear); d.Fog = new F4(fog.X, fog.Y, fog.Z, !RenderSettings.fog ? 0f : RenderSettings.fogMode == FogMode.ExponentialSquared ? -RenderSettings.fogDensity : RenderSettings.fogDensity);
            var wind = Wind; d.Wind = new F4(wind.x, wind.y, wind.z, damp);
            bool sea = waves != null; float level = 0f; bool under = false;
            if (sea) { level = UniMath.MainFrame.GetWaterHeightAtFramePoint(waves!, eye, QueryType.Waveless); under = OverSea(eye) < 0.15f && inputs != null && !inputs.IsCamInSealedSpace && !inputs.IsCamInAtLeastPartiallySubmergedSealedSpace; } // a dry room in a submarine is not under water
            d.Sea = new F4(level, sea ? waves!.Amplitude : 0f, sea ? 1f : 0f, under ? 1f : 0f);
        }

        private void ReadLight(bool linear)
        {
            if ((sun == null || !sun.isActiveAndEnabled) && Time.unscaledTime >= nextSun)
            {
                nextSun = Time.unscaledTime + 5f; sun = RenderSettings.sun; // the search is slow, and there may be no sun at all
                if (sun == null) foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && (sun == null || l.intensity > sun.intensity)) sun = l;
            }
            var sky = RenderSettings.ambientMode == AmbientMode.Trilight ? RenderSettings.ambientSkyColor : RenderSettings.ambientLight; ambient = Light(sky, Mathf.Max(RenderSettings.ambientIntensity, 0f), linear);
            ambient.X = Mathf.Max(ambient.X, 0.004f); ambient.Y = Mathf.Max(ambient.Y, 0.005f); ambient.Z = Mathf.Max(ambient.Z, 0.008f);
            if (sun == null) { sunLight = default; toSun = new F4(0f, 1f, 0f, 0f); } else { var to = -sun.transform.forward; toSun = new F4(to.x, to.y, to.z, 0f); sunLight = Light(sun.color, sun.isActiveAndEnabled ? sun.intensity : 0f, linear); }
            // The game has no humidity. Rain and mist are the best signs of it, and air over the sea is damp anyway.
            var w = FtdEnvironmentManager.Instance?.CurrentWeather; damp = Mathf.Clamp01((waves != null ? 0.6f : 0.35f) + (w == null ? 0f : 0.25f * Mathf.Clamp01(w.RainLevel) + 0.2f * Mathf.Clamp01(w.MistLevel)));
        }

        private static F44 Matrix(in Matrix4x4 m) => new F44 { A = new F4(m.m00, m.m10, m.m20, m.m30), B = new F4(m.m01, m.m11, m.m21, m.m31), C = new F4(m.m02, m.m12, m.m22, m.m32), D = new F4(m.m03, m.m13, m.m23, m.m33) };

        /// <summary>Linear light, whichever colour space the game uses.</summary>
        private static F4 Light(Color c, float k, bool linear)
        {
            if (linear) { c = c.linear; return new F4(c.r * k, c.g * k, c.b * k, 0f); }
            return new F4(Mathf.Pow(Mathf.Max(c.r * k, 0f), 2.2f), Mathf.Pow(Mathf.Max(c.g * k, 0f), 2.2f), Mathf.Pow(Mathf.Max(c.b * k, 0f), 2.2f), 0f);
        }
    }
}
