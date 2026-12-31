using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FtdWaterRealism.Core;
using FtdWaterRealism.Gpu;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdWaterRealism.Game
{
    /// <summary>Connects the GPU water to the game's camera. The game's render thread calls Render once per picture.</summary>
    internal sealed class GpuHost
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void RenderEvent(int slot);
        private const CameraEvent When = CameraEvent.BeforeForwardAlpha; // hull and lighting are done, glass and effects come after
        private const int Slots = 8;
        private readonly GpuDevice gpu;
        private readonly WaterGpu water;
        private readonly RenderEvent callback, looking;
        private readonly IntPtr pointer, skyPointer;
        private readonly FrameInput[] inputs = new FrameInput[Slots];
        private readonly CommandBuffer commands = new CommandBuffer { name = "ftd-water-realism" }, last = new CommandBuffer { name = "ftd-water-realism sky" };
        private const CameraEvent Finished = CameraEvent.AfterForwardAlpha; // the game draws atmosphere and clouds after the sea
        private int pictures;
        private readonly Queue<(int frame, IDisposable what)> retired = new Queue<(int, IDisposable)>();
        private Camera? camera;
        private int next; private bool forced;
        private int notes; private uint lastWidth, lastBind;
        private volatile string? failure;
        private volatile bool measure;

        /// <summary>Set by the render thread when something went wrong. The mod then stands down.</summary>
        public string? Failure => failure;
        public volatile string? Note;
        public double GpuMs => water.Clock.Total;
        public float Reach => water.Reach;
        /// <summary>Whether the ship-wave grid follows this ship. Otherwise it follows the camera.</summary>
        public bool Covers(Vector3 ship, Vector3 eye) => water.Covers(ship.x - eye.x, ship.z - eye.z);
        public double CpuMs { get; private set; }
        public bool Timing { get => water.Clock.Enabled; set => water.Clock.Enabled = value; }
        public string Timings { get { try { var s = ""; foreach (var p in new Dictionary<string, double>(water.Clock.Ms)) if (p.Key.Length > 0) s += $"{p.Key} {p.Value:F3}  "; return s; } catch (InvalidOperationException) { return ""; } } }

        // Filled on request, for the probe. It makes the CPU wait, so the mod itself never asks.
        public float DeckVolume { get; private set; }
        public int Drops { get; private set; }
        /// <summary>Parts of the hull that the picture from above showed, and that it left open.</summary>
        public string DeckSeen { get; private set; } = "";
        public void Measure() => measure = true;
        private volatile string? skyFile;
        internal void SaveSky(string file) => skyFile = file;

        public GpuHost(WaterOptions options, float[] waveHash)
        {
            var seed = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            try { gpu = GpuDevice.FromResource(seed.GetNativeTexturePtr()); } finally { UnityEngine.Object.Destroy(seed); }
            water = new WaterGpu(gpu, options, Shader, waveHash);
            for (int i = 0; i < Slots; i++) inputs[i] = new FrameInput();
            callback = Render; pointer = Marshal.GetFunctionPointerForDelegate(callback); looking = Look; skyPointer = Marshal.GetFunctionPointerForDelegate(looking);
        }

        private static byte[] Shader(string name)
        {
            using var s = typeof(GpuHost).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Shader missing: " + name);
            var b = new byte[s.Length]; int at = 0, n; while (at < b.Length && (n = s.Read(b, at, b.Length - at)) > 0) at += n;
            return b;
        }

        public CraftBody Body(DeckMap map, WaterOptions options) => new CraftBody(gpu, map, options.DeckCells);
        /// <summary>Tell which parts of a hull the sea does not reach.</summary>
        public void Enclose(CraftBody body, ulong[] inside, float floor) => Retire(body.Enclose(gpu, inside, floor));

        /// <summary>The next frame's inputs. Slots rotate because the render thread may be a frame or two behind.</summary>
        public FrameInput Next() { next = (next + 1) % Slots; return inputs[next]; }

        public void Attach(Camera to)
        {
            if (camera == to) return;
            Detach(); camera = to; to.AddCommandBuffer(When, commands); to.AddCommandBuffer(Finished, last);
            // Pictures drawn straight to the window are upside down compared with textures. This keeps to one of the two.
            forced = to.forceIntoRenderTexture; to.forceIntoRenderTexture = true;
        }

        /// <summary>Queue the inputs last given out by Next for the picture about to be taken.</summary>
        public void Submit()
        {
            // The game's fog bank comes after our sea and asks this texture how far away things are. Until it is done the sea is in it too.
            bool fogged = Fogged && !Flat && camera != null; inputs[next].Depths = fogged ? Depths(camera!.pixelWidth, camera.pixelHeight) : IntPtr.Zero;
            commands.Clear();
            commands.IssuePluginEvent(pointer, next);
            last.Clear();
            if (fogged) { commands.SetGlobalTexture(DepthName, depths); last.SetGlobalTexture(DepthName, BuiltinRenderTextureType.ResolvedDepth); }
            last.IssuePluginEvent(skyPointer, pictures++ < 16 || pictures % 8 == 0 ? next + Slots : next);
            while (retired.Count > 0 && Time.frameCount - retired.Peek().frame > 6) retired.Dequeue().what.Dispose();
        }

        private static readonly int DepthName = UnityEngine.Shader.PropertyToID("_CameraDepthTexture"), BankName = UnityEngine.Shader.PropertyToID("_FogBankDensity");
        /// <summary>Whether the game lays its fog bank over this picture.</summary>
        public static bool Fogged => UnityEngine.Shader.GetGlobalFloat(BankName) > 0f;
        internal static bool Flat = false; // for the probe: leave the fog bank as it is
        private RenderTexture? depths;
        private IntPtr Depths(int width, int height)
        {
            if (depths != null && (depths.width != width || depths.height != height)) { var old = depths; depths = null; Retire(new Unwanted(old)); }
            if (depths == null) { depths = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { name = "ftd-water-realism depths", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point }; depths.Create(); }
            return depths.GetNativeTexturePtr();
        }
        private sealed class Unwanted : IDisposable { private readonly RenderTexture what; public Unwanted(RenderTexture what) => this.what = what; public void Dispose() { what.Release(); UnityEngine.Object.Destroy(what); } }

        public void Detach() { if (camera != null) { camera.RemoveCommandBuffer(When, commands); camera.RemoveCommandBuffer(Finished, last); camera.forceIntoRenderTexture = forced; } camera = null; }

        /// <summary>Release once no queued picture can still use it.</summary>
        public void Retire(IDisposable? what) { if (what != null) retired.Enqueue((Time.frameCount, what)); }

        public bool TryDispose(int since)
        {
            if (Time.frameCount - since <= 6) return false;
            while (retired.Count > 0) retired.Dequeue().what.Dispose();
            commands.Release(); last.Release(); water.Dispose(); gpu.Dispose(); if (depths != null) new Unwanted(depths).Dispose(); depths = null;
            return true;
        }

        private void Render(int slot)
        {
            if (failure != null) return;
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var t = gpu.Begin();
                try
                {
                    var input = inputs[slot];
                    if (notes < 4 && (t.ColourDesc.Width != lastWidth || t.ColourDesc.Bind != lastBind))
                    {
                        notes++; lastWidth = t.ColourDesc.Width; lastBind = t.ColourDesc.Bind;
                        Note = $"drawing into {t.ColourDesc.Width}x{t.ColourDesc.Height} {t.ColourDesc.Format} as {t.ViewFormat}, use {t.ColourDesc.Bind}, depth {t.DepthDesc.Format}, linear {input.Linear}, thread {System.Threading.Thread.CurrentThread.ManagedThreadId}";
                        if (t.ColourDesc.Samples > 1) { failure = "this camera setup is not supported (" + Note + ")"; return; }
                    }
                    if (!t.HasColour || !t.HasDepth) return;
                    water.Clock.Begin();
                    water.Simulate(input);
                    water.Draw(input, t);
                    water.Clock.End();
                    if (measure) { measure = false; Count(input); }
                }
                finally { gpu.End(ref t); }
            }
            catch (Exception e) { failure = e.ToString(); }
            CpuMs += ((System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency - CpuMs) * 0.05;
        }

        private void Look(int slot)
        {
            if (failure != null) return;
            bool learn = slot >= Slots; var input = inputs[slot % Slots];
            try
            {
                var t = gpu.Begin();
                try { if (t.HasColour && t.HasDepth && t.ColourDesc.Samples <= 1) water.Finish(input, t, learn && input.DrawSea); } finally { gpu.End(ref t); }
            }
            catch (Exception e) { failure = e.ToString(); }
        }

        private void Count(FrameInput input)
        {
            float v = 0f;
            foreach (var b in input.Crafts)
            {
                if (b == null) continue;
                if (skyFile != null) { System.IO.File.WriteAllBytes(skyFile, gpu.ReadBack(water.SkyMap, 8)); skyFile = null; }
                var bytes = gpu.ReadBack(WaterGpu.DeckOf(b), 16); float cell = b.CellSize;
                var bed = gpu.ReadBack(b.Bed, 4); int blocks = 0, photo = 0, open = 0; // a height taken from the blocks is exact, one from the picture never quite
                for (int i = 0; i < bed.Length / 4; i++) { float top = b.Map.Top[i / b.CellsX / b.Fine * b.Map.Width + i % b.CellsX / b.Fine], y = BitConverter.ToSingle(bed, i * 4); if (top == DeckMap.Empty) continue; blocks++; if (y < -1e5f) open++; else if (y != top) photo++; }
                DeckSeen = $"{photo * 100 / Math.Max(blocks, 1)}% seen {open * 100 / Math.Max(blocks, 1)}% open";
                for (int i = 0; i < bytes.Length; i += 16) v += BitConverter.ToSingle(bytes, i) * cell * cell;
            }
            DeckVolume = v; Drops = BitConverter.ToInt32(gpu.ReadBack(water.Counters, 4), 20);
        }
    }
}
