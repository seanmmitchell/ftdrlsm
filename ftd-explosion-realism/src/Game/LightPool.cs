using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Real lights of the game for the lamps that Stage asks for. Hulls and land are deferred, so a light without shadow costs
    /// only the pixels it reaches and knows their true colour. Smoke and sea are lit by our own shaders instead.
    /// </summary>
    internal sealed class LightPool
    {
        // Unity's falloff is about 1 / (1 + 25 d^2) with d in reaches, so 0.8 at a tenth. The game's noon, sun and sky together,
        // is about 1.4 in its gamma picture, where light adds up as it is.
        // Together: what all blasts may add up to. In a gamma picture several weak lights add up to more than one that is as strong as all of them, so the share that Stage gives each is not enough.
        private const float Falloff = 0.8f, Noon = 1.4f, Most = 6f, Together = 5f;
        private readonly Light[] lights = new Light[Limits.MostLamps]; private bool lit;

        public LightPool(Transform parent)
        {
            for (int i = 0; i < lights.Length; i++)
            {
                var o = new GameObject("ftd-explosion-realism light") { hideFlags = HideFlags.HideAndDontSave }; o.transform.SetParent(parent, false);
                lights[i] = o.AddComponent<Light>(); lights[i].type = LightType.Point; lights[i].shadows = LightShadows.None; lights[i].renderMode = LightRenderMode.ForcePixel; lights[i].enabled = false;
            }
        }

        /// <summary>Call in LateUpdate, before the camera sorts out what it sees.</summary>
        public void Show(Lamp[] lamps, bool[] lasting, int count)
        {
            if (count == 0 && !lit) return;
            lit = count > 0; bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear; float all = 0f; for (int i = 0; i < count && i < lights.Length; i++) if (!lasting[i]) all += Strength(lamps[i], linear); float share = all > Together ? Together / all : 1f;
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i]; if (l == null) continue; if (i >= count) { if (l.enabled) l.enabled = false; continue; }
                var a = lamps[i].At; var c = lamps[i].Light; float most = Mathf.Max(c.X, Mathf.Max(c.Y, c.Z)); if (!(most > 1e-3f) || !(a.W > 0f)) { l.enabled = false; continue; }
                l.transform.position = new Vector3(a.X, a.Y, a.Z); l.range = a.W; l.enabled = true;
                l.color = new Color(Mathf.Pow(c.X / most, 1 / 2.2f), Mathf.Pow(c.Y / most, 1 / 2.2f), Mathf.Pow(c.Z / most, 1 / 2.2f)); // Unity takes colours in gamma in both cases
                l.intensity = Strength(lamps[i], linear) * (lasting[i] ? 1f : share);
            }
        }

        private static float Strength(in Lamp lamp, bool linear) { var c = lamp.Light; float most = Mathf.Max(c.X, Mathf.Max(c.Y, c.Z)); return most > 1e-3f ? Mathf.Min((linear ? most : Noon * Mathf.Pow(most, 1 / 2.2f)) / Falloff, Most) : 0f; }

        public void Off() => Show(System.Array.Empty<Lamp>(), System.Array.Empty<bool>(), 0);
    }
}
