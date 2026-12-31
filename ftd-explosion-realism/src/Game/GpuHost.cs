using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;
using UnityEngine.Rendering;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Connects BlastGpu to the game's camera. The render thread calls Render once per submitted picture. Nothing here or in
    /// a constructor may use the device context: with a window, the game renders on another thread.
    /// </summary>
    internal sealed class GpuHost
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void RenderEvent(int slot);
        /// <summary>Hulls, both kinds of sea, atmosphere, clouds and glass are drawn. Bloom, colour and sharpening still come.</summary>
        private const CameraEvent When = CameraEvent.AfterForwardAlpha;
        /// <summary>Hulls and land are drawn, and neither kind of sea is. What is solid is remembered here, so that foam stays off a deck that lies as low as the waves.</summary>
        private const CameraEvent Early = CameraEvent.AfterForwardOpaque;
        private const string Name = "ftd-explosion-realism";
        private const int Slots = 8;
        private readonly GpuDevice gpu; private readonly BlastGpu blasts;
        private readonly RenderEvent callback; private readonly IntPtr pointer;
        private readonly Picture[] pictures = new Picture[Slots];
        private readonly CommandBuffer commands = new CommandBuffer { name = Name }, early = new CommandBuffer { name = Name + " solid" };
        private Camera? camera; private int next, notes, buffers; private uint lastWidth, lastBind; private float nextLook;
        private volatile string? failure;

        /// <summary>Set by the render thread when something went wrong. The mod then stands down.</summary>
        public string? Failure => failure;
        /// <summary>What the first pictures were drawn into, for the log.</summary>
        public volatile string? Note;
        public double GpuMs => blasts.Clock.Total; public double CpuMs { get; private set; }
        public bool Timing { get => blasts.Clock.Enabled; set => blasts.Clock.Enabled = value; }
        /// <summary>Milliseconds per stage, for the probe.</summary>
        public string Timings { get { try { var s = ""; foreach (var p in new Dictionary<string, double>(blasts.Clock.Ms)) if (p.Key.Length > 0) s += $"{p.Key} {p.Value:F3}  "; return s; } catch (InvalidOperationException) { return ""; } } }

        public GpuHost(Limits limits)
        {
            var seed = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            try { gpu = GpuDevice.FromResource(seed.GetNativeTexturePtr()); } finally { UnityEngine.Object.Destroy(seed); }
            try { blasts = new BlastGpu(gpu, limits, Shader); } catch { gpu.Dispose(); throw; }
            for (int i = 0; i < Slots; i++) pictures[i] = new Picture();
            callback = Render; pointer = Marshal.GetFunctionPointerForDelegate(callback);
        }

        private static byte[] Shader(string name)
        {
            using var s = typeof(GpuHost).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Shader missing: " + name);
            var b = new byte[s.Length]; int at = 0, n; while (at < b.Length && (n = s.Read(b, at, b.Length - at)) > 0) at += n;
            return b;
        }

        /// <summary>Call every LateUpdate while there is something to show. Keeps our buffer last at its event, so that ftd-water-realism does not learn our smoke as sky.</summary>
        public void Attach(Camera to)
        {
            if (camera != to) { Detach(); camera = to; to.AddCommandBuffer(When, commands); to.AddCommandBuffer(Early, early); nextLook = 0f; }
            // Pictures drawn straight to the window are upside down. Never put back: another mod may rely on it, and ftd-water-realism puts back what it found.
            if (!to.forceIntoRenderTexture) to.forceIntoRenderTexture = true;
            // ftd-water-realism learns the sky from its first pictures after it is switched on, so a new buffer is met at once. The list costs an array, the count nothing.
            if (Time.unscaledTime < nextLook && to.commandBufferCount == buffers) return;
            nextLook = Time.unscaledTime + 0.5f; buffers = to.commandBufferCount; var all = to.GetCommandBuffers(When);
            if (all.Length == 0 || all[all.Length - 1].name != Name) { to.RemoveCommandBuffer(When, commands); to.AddCommandBuffer(When, commands); }
        }

        /// <summary>The next picture's inputs. Slots rotate because the render thread may be a frame or two behind.</summary>
        public Picture Next() { next = (next + 1) % Slots; return pictures[next]; }
        /// <summary>Queue the inputs last given out by Next for the picture about to be taken.</summary>
        public void Submit()
        {
            commands.Clear(); early.Clear(); var p = pictures[next]; if (p.Frame.Sea.Z > 0.5f && p.Frame.Sea.W < 0.5f && p.MarkCount + p.LampCount > 0) early.IssuePluginEvent(pointer, next + Slots); commands.IssuePluginEvent(pointer, next);
        }
        /// <summary>Nothing to show in the coming picture.</summary>
        public void Rest() { commands.Clear(); early.Clear(); }

        public void Detach() { if (camera != null) { camera.RemoveCommandBuffer(When, commands); camera.RemoveCommandBuffer(Early, early); } camera = null; }

        /// <summary>Release once no queued picture can still use it.</summary>
        public bool TryDispose(int since)
        {
            if (Time.frameCount - since <= 6) return false;
            commands.Release(); early.Release(); blasts.Dispose(); gpu.Dispose(); return true;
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
                    if (slot >= Slots) { if (t.HasDepth && t.DepthDesc.Samples <= 1) blasts.KeepSolid(t); return; }
                    if (notes < 4 && (t.ColourDesc.Width != lastWidth || t.ColourDesc.Bind != lastBind))
                    {
                        notes++; lastWidth = t.ColourDesc.Width; lastBind = t.ColourDesc.Bind;
                        Note = $"drawing into {t.ColourDesc.Width}x{t.ColourDesc.Height} {t.ColourDesc.Format} as {t.ViewFormat}, depth {t.DepthDesc.Format}, thread {System.Threading.Thread.CurrentThread.ManagedThreadId}";
                    }
                    if (t.ColourDesc.Samples > 1) { failure = "this camera setup is not supported"; return; }
                    if (t.HasColour && t.HasDepth) blasts.Render(pictures[slot], t);
                }
                finally { gpu.Unbind(); gpu.End(ref t); }
            }
            catch (Exception e) { failure = e.ToString(); }
            CpuMs += ((System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency - CpuMs) * 0.05;
        }
    }
}
