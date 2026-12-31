using System;
using UnityEngine;

namespace FtdWaterRealism.Game
{
    /// <summary>
    /// Photographs a ship's depth from straight above, one pixel per water cell. That gives the water the deck as it
    /// really looks, with slopes, turrets and hatches, where the block grid only knows whole blocks.
    /// </summary>
    internal sealed class DeckView : IDisposable
    {
        private const float Above = 40f, Near = 0.5f; // masts and turrets may stand higher than the hull's own blocks
        private readonly RenderTexture picture;
        private static Camera? camera;

        public readonly IntPtr Native;
        public float FarHeight, NearHeight;
        public static double Ms;

        public DeckView(int width, int length)
        {
            picture = new RenderTexture(width, length, 32, RenderTextureFormat.Depth) { name = "ftd-water-realism deck", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            picture.Create(); Native = picture.GetNativeDepthBufferPtr();
        }

        private const int Layer = 31;

        /// <summary>
        /// The game draws a hull for its own cameras only, so a camera of ours sees none of it, just the loose parts such as
        /// propellers. Therefore the hull's meshes are queued here for this camera, and it looks at nothing else.
        /// </summary>
        private static void Queue(MainConstruct of, Matrix4x4 at)
        {
            if (!(of.Chunks is BrilliantSkies.Common.ChunkCreators.ConstructableMeshMergerCommon<AllConstruct, Block, BlockPart> hull)) return;
            foreach (var chunks in hull.D.Values)
                foreach (var chunk in chunks)
                {
                    var mesh = chunk.GetMesh(); var material = chunk.GetMaterial();
                    if (mesh != null && material != null && mesh.vertexCount > 0) Graphics.DrawMesh(mesh, at, material, Layer, camera, 0, null, false, false, false);
                }
        }

        public void Take(MainConstruct of, Transform craft, Core.DeckMap map, float low, float high)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (camera == null)
            {
                camera = new GameObject("ftd-water-realism deck view") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Camera>();
                camera.enabled = false; camera.orthographic = true; camera.clearFlags = CameraClearFlags.SolidColor; camera.renderingPath = RenderingPath.Forward;
                camera.allowHDR = camera.allowMSAA = false; camera.useOcclusionCulling = false; camera.depthTextureMode = DepthTextureMode.None; camera.nearClipPlane = Near;
                camera.cullingMask = 1 << Layer;
            }
            float sizeX = map.Width * map.Size, sizeZ = map.Length * map.Size, top = high + Above;
            var centre = new Vector3(map.OriginX + (map.Width - 1) * map.Size * 0.5f, top, map.OriginZ + (map.Length - 1) * map.Size * 0.5f);
            camera.transform.SetPositionAndRotation(craft.TransformPoint(centre), Quaternion.LookRotation(-craft.up, craft.forward));
            camera.orthographicSize = sizeZ * 0.5f; camera.aspect = sizeX / sizeZ; camera.farClipPlane = top - low + 2f; camera.targetTexture = picture;
            FarHeight = low - 2f; NearHeight = top - Near;
            Queue(of, craft.localToWorldMatrix);
            var shadows = QualitySettings.shadows; int lights = QualitySettings.pixelLightCount;
            QualitySettings.shadows = ShadowQuality.Disable; QualitySettings.pixelLightCount = 0;
            try { camera.Render(); }
            finally { QualitySettings.shadows = shadows; QualitySettings.pixelLightCount = lights; camera.targetTexture = null; }
            Ms = clock.Elapsed.TotalMilliseconds;
        }

        public void Dispose() { picture.Release(); UnityEngine.Object.Destroy(picture); }
        public static void Close() { if (camera != null) UnityEngine.Object.Destroy(camera.gameObject); camera = null; }
    }
}
