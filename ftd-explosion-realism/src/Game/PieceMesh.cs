using System;
using BrilliantSkies.Core.ResourceAccess.Async.Materials;
using BrilliantSkies.Modding;
using FtdExplosionRealism.Core;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdExplosionRealism.Game
{
    /// <summary>All pieces as one mesh, drawn by the game's own shaders into its picture and its shadows. One draw per material in use and one for glowing edges.</summary>
    internal sealed class PieceMesh : IDisposable
    {
        /// <summary>From: the game's material it borrows from. Tile: repeats per metre, 0 as the game has it. Metal, Smooth: where there is no texture for it.</summary>
        private readonly struct Kind
        {
            public readonly Guid From; public readonly float Tile, Metal, Smooth; public readonly Color Tint;
            public Kind(string from, float metal, float smooth, float tile = 0f, float r = 1f, float g = 1f, float b = 1f) { From = new Guid(from); Tile = tile; Metal = metal; Smooth = smooth; Tint = new Color(r, g, b); }
        }

        private const int Metal = 0, Alloy = 1, Heavy = 2, Wood = 3, Stone = 4, Rubber = 5, Glass = 6, Machine = 7, Layer = 27; // the layer of the game's own loose blocks
        private const string OfMetal = "db8a891d-1ab0-4665-b643-0ab458289332", OfAlloy = "1964fbbf-bdc4-419f-b6cf-a9788086e8d6", OfHeavy = "323d0ea2-0a02-4ad9-84fb-6e03dc624d76", OfLead = "7e9a5541-27f7-432a-9a26-4e8320758b64";
        private static readonly Kind[] kinds =
        {
            new Kind(OfMetal, 0.7f, 0.5f), new Kind(OfAlloy, 0.6f, 0.6f), new Kind(OfHeavy, 0.7f, 0.3f),
            new Kind("76ce8df4-c475-4311-9701-947f1d5e88ae", 0f, 0.2f, 0.25f), // its picture is a map of a 4 m beam, whose sides take a quarter of it per metre
            new Kind("6bd9140f-e306-47bc-8191-d38f05f48309", 0f, 0.1f), new Kind("deea79e0-aaea-4c42-8743-31c1164b9534", 0f, 0.25f),
            new Kind("00000000-0000-0000-0000-000000000000", 0f, 0.92f, 1f, 0.81f, 0.91f, 0.99f), // the game's glass has no picture and another kind of shader
            new Kind(OfMetal, 0.7f, 0.5f, 1f, 0.8f, 0.8f, 0.8f) // machinery and unknown blocks: finer and darker than plate
        };
        private static readonly Guid metal = new Guid(OfMetal), alloy = new Guid(OfAlloy), heavy = new Guid(OfHeavy), lead = new Guid(OfLead);
        private static readonly int main = Shader.PropertyToID("_MainTex"), metals = Shader.PropertyToID("_MetalMap"), smooths = Shader.PropertyToID("_SmoothMap"), metalness = Shader.PropertyToID("_Metal"), smoothness = Shader.PropertyToID("_Smooth"), colour = Shader.PropertyToID("_Color");
        private static readonly int[] maps = { main, Shader.PropertyToID("_BumpMap"), metals, smooths, Shader.PropertyToID("_OcclusionMap"), Shader.PropertyToID("_PaintMap") }, numbers = { Shader.PropertyToID("_BumpScale"), Shader.PropertyToID("_OcclusionStrength") };
        private const MeshUpdateFlags Quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontResetBoneBounds | MeshUpdateFlags.DontNotifyMeshUsers;

        private readonly Material?[] materials = new Material?[PieceLimits.MostLooks + 1]; private readonly SubMeshDescriptor[] parts = new SubMeshDescriptor[PieceLimits.MostLooks + 1]; private readonly PieceWriter writer = new PieceWriter();
        private Mesh? mesh; private NativeArray<PieceVertex> vertices; private NativeArray<ushort> indices; private Vector3 anchor, from; private Bounds bounds; private bool written; private float nextDress;

        public Crew? Crew { set => writer.Crew = value; }

        /// <summary>Draws asked for in the last picture, not counting shadows.</summary>
        public int Draws { get; private set; }

        /// <summary>Make the memory and the materials. False if the game's shaders are not there: then there can be no pieces.</summary>
        public bool Prepare(PieceLimits limits)
        {
            Dispose(); var solid = R_VehicleShaders.Blocks.Get(); var glow = R_VehicleShaders.EmissiveOnly.Get(); if (solid == null || glow == null) return false;
            for (int i = 0; i < materials.Length; i++) materials[i] = new Material(i == PieceWriter.Glow ? glow : solid) { hideFlags = HideFlags.HideAndDontSave };
            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt16 }; mesh.MarkDynamic();
            // As PieceVertex has it.
            mesh.SetVertexBufferParams(limits.Vertices, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.SNorm8, 4),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2));
            mesh.SetIndexBufferParams(limits.Indices, IndexFormat.UInt16); mesh.subMeshCount = materials.Length;
            vertices = new NativeArray<PieceVertex>(limits.Vertices, Allocator.Persistent, NativeArrayOptions.UninitializedMemory); indices = new NativeArray<ushort>(limits.Indices, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            Dress(); return true;
        }

        /// <summary>Which of our materials shows this block. Slopes and beams have the material of their full block.</summary>
        public static byte LookOf(Block block, Matter matter)
        {
            switch (matter) { case Matter.Wood: return Wood; case Matter.Stone: return Stone; case Matter.Rubber: return Rubber; case Matter.Glass: return Glass; }
            var id = block.item?.MaterialReference?.Reference; if (id is null) return Machine; var g = id.Guid;
            return (byte)(g == metal || g == lead ? Metal : g == alloy ? Alloy : g == heavy ? Heavy : Machine);
        }

        /// <summary>
        /// Take over what the game's materials show. Again every two seconds while pieces are about, because the game loads some textures late and
        /// makes its materials anew when the graphics settings change. The block shader has a white texture where there is none.
        /// </summary>
        private void Dress()
        {
            nextDress = Time.unscaledTime + 2f; var all = Configured.i?.Materials;
            for (int i = 0; i < kinds.Length; i++)
            {
                var m = materials[i]; if (m == null) continue; ref readonly var k = ref kinds[i]; var theirs = k.From == Guid.Empty || all == null ? null : all.Find(k.From); var source = theirs?.Material; bool paint = false; float tile = k.Tile;
                if (source != null)
                {
                    foreach (int n in maps) if (source.HasProperty(n) && m.HasProperty(n)) m.SetTexture(n, source.GetTexture(n));
                    foreach (int n in numbers) if (source.HasProperty(n) && m.HasProperty(n)) m.SetFloat(n, source.GetFloat(n));
                    paint = source.IsKeywordEnabled("_PAINT"); if (tile == 0f) tile = theirs!.TextureScale;
                }
                if (paint) m.EnableKeyword("_PAINT"); else m.DisableKeyword("_PAINT");
                m.mainTextureScale = Vector2.one * (tile > 0f ? tile : 0.5f); m.SetColor(colour, source != null && source.HasProperty(colour) ? source.GetColor(colour) * k.Tint : k.Tint);
                Number(m, source, metals, metalness, k.Metal); Number(m, source, smooths, smoothness, k.Smooth);
            }
        }

        /// <summary>These numbers multiply a texture. Without one the game's would mean polished metal.</summary>
        private static void Number(Material ours, Material? source, int map, int number, float plain) => ours.SetFloat(number, source != null && source.HasProperty(map) && source.GetTexture(map) != null && source.HasProperty(number) ? source.GetFloat(number) : plain);

        /// <summary>Write the pieces and draw them for this camera. Nothing at all happens without pieces. Still: nothing has moved since the last call.</summary>
        public void Draw(Pieces pieces, Camera camera, Vector3 eye, bool still)
        {
            Draws = 0; if (mesh == null || pieces.Count == 0) { written = false; return; }
            if (Time.unscaledTime >= nextDress) Dress();
            if (!still || !written || (eye - from).sqrMagnitude > 100f) Write(pieces, eye);
            if (writer.Indices == 0) return;
            var place = Matrix4x4.Translate(anchor);
            for (int i = 0; i < materials.Length; i++)
            {
                if (writer.Length[i] == 0) continue; bool glows = i == PieceWriter.Glow;
                var p = new RenderParams(materials[i]!) { camera = camera, layer = Layer, worldBounds = bounds, receiveShadows = !glows, shadowCastingMode = writer.Shadows && !glows ? ShadowCastingMode.On : ShadowCastingMode.Off, lightProbeUsage = LightProbeUsage.BlendProbes, reflectionProbeUsage = ReflectionProbeUsage.BlendProbes };
                Graphics.RenderMesh(p, mesh, i, place); Draws++;
            }
        }

        private unsafe void Write(Pieces pieces, Vector3 eye)
        {
            from = eye; anchor = new Vector3(Mathf.Round(eye.x), Mathf.Round(eye.y), Mathf.Round(eye.z)); // whole metres, so that corners keep the same rounding from frame to frame
            writer.Write(pieces, BlastTracker.V(anchor), BlastTracker.V(eye), new Span<PieceVertex>(vertices.GetUnsafePtr(), vertices.Length), new Span<ushort>(indices.GetUnsafePtr(), indices.Length)); written = true; if (writer.Indices == 0) return;
            var box = new Bounds(); box.SetMinMax(BlastTracker.U(writer.Low), BlastTracker.U(writer.High)); bounds = new Bounds(box.center + anchor, box.size);
            mesh!.SetVertexBufferData(vertices, 0, 0, writer.Vertices, 0, Quiet); mesh.SetIndexBufferData(indices, 0, 0, writer.Indices, Quiet); mesh.bounds = box;
            // All at once: one by one, a new part would overlap the last frame's neighbour, and Unity writes a warning to the log each time.
            for (int i = 0; i < materials.Length; i++) parts[i] = new SubMeshDescriptor(writer.First[i], writer.Length[i]) { firstVertex = 0, vertexCount = writer.Vertices, bounds = box };
            mesh.SetSubMeshes(parts, 0, materials.Length, Quiet);
        }

        /// <summary>The frame of the game moved, so the mesh is in the wrong place even if nothing in it moved.</summary>
        public void Stale() => written = false;
        public void Rest() { Draws = 0; written = false; }

        public void Dispose()
        {
            Rest(); if (mesh != null) UnityEngine.Object.Destroy(mesh); mesh = null;
            for (int i = 0; i < materials.Length; i++) { if (materials[i] != null) UnityEngine.Object.Destroy(materials[i]); materials[i] = null; } // ours, never the game's or its textures
            if (vertices.IsCreated) vertices.Dispose(); if (indices.IsCreated) indices.Dispose();
        }
    }
}
