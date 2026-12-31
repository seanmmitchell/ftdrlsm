using System;
using System.Collections.Generic;

namespace FtdExplosionRealism.Gpu
{
    /// <summary>GPU time per stage, read back a few frames later so it never stalls.</summary>
    public sealed unsafe class GpuClock : IDisposable
    {
        private const int Frames = 6, Most = 40;
        private readonly GpuDevice g; private readonly ComObject[,] stamps = new ComObject[Frames, Most]; private readonly ComObject[] spans = new ComObject[Frames];
        private readonly string[,] names = new string[Frames, Most]; private readonly int[] used = new int[Frames]; private int frame; private bool open;
        public readonly Dictionary<string, double> Ms = new Dictionary<string, double>(); public double Total; public bool Enabled;

        public GpuClock(GpuDevice gpu) { g = gpu; for (int f = 0; f < Frames; f++) { spans[f] = g.TimeQuery(true); for (int i = 0; i < Most; i++) stamps[f, i] = g.TimeQuery(false); } }

        public void Begin()
        {
            if (!Enabled) return;
            int f = frame % Frames; if (used[f] > 0) Read(f);
            used[f] = 0; g.BeginQuery(spans[f]); open = true; Mark("");
        }
        /// <summary>A picture in which nothing ran.</summary>
        public void Rest() { if (!Enabled) return; Total *= 0.9; foreach (var name in new List<string>(Ms.Keys)) Ms[name] *= 0.9; }
        public void Mark(string name) { if (!open) return; int f = frame % Frames; if (used[f] >= Most) return; names[f, used[f]] = name; g.EndQuery(stamps[f, used[f]++]); }
        public void End() { if (!open) return; g.EndQuery(spans[frame % Frames]); open = false; frame++; }

        private void Read(int f)
        {
            ulong* span = stackalloc ulong[2]; if (!g.QueryResult(spans[f], span, 16) || (uint)span[1] != 0) return;
            ulong last = 0, first = 0; var sum = new Dictionary<string, double>();
            for (int i = 0; i < used[f]; i++)
            {
                ulong t; if (!g.QueryResult(stamps[f, i], &t, 8)) return;
                if (i == 0) first = t; else { sum.TryGetValue(names[f, i], out double had); sum[names[f, i]] = had + (t - last) * 1000.0 / span[0]; }
                last = t;
            }
            foreach (var p in sum) Ms[p.Key] = Ms.TryGetValue(p.Key, out double old) ? old + (p.Value - old) * 0.1 : p.Value;
            foreach (var name in new List<string>(Ms.Keys)) if (!sum.ContainsKey(name)) Ms[name] *= 0.9; // a pass that did not run costs nothing
            double total = (last - first) * 1000.0 / span[0]; Total = Total == 0 ? total : Total + (total - Total) * 0.1;
        }
        public void Dispose() { foreach (var s in stamps) s.Dispose(); foreach (var s in spans) s.Dispose(); }
    }
}
