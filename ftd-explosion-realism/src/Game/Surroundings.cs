using System;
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
