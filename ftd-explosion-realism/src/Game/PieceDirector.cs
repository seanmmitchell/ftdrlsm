using System;
using System.Diagnostics;
using System.Threading.Tasks;
using BrilliantSkies.Ftd.Planets.World;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Runs the pieces of killed blocks: finds who died and of what, breaks it, takes the game's own piece away, lets time pass and draws.
    /// A fault in here ends the pieces only. The blasts go on, and the game shows its own pieces again. Main thread only. See PIECES.md.
    /// </summary>
    internal sealed class PieceDirector
    {
        private sealed class Below : IPieceGround
        {
            private readonly Surroundings around; public Below(Surroundings around) { this.around = around; }
            public float OverSea(V3 at) => around.OverSea(BlastTracker.U(at));
            public float OverLand(V3 at) => around.OverLand(BlastTracker.U(at));
        }

        private const float Blows = 0.6f, ReviewEvery = 0.5f, Around = 20f; // a piece flies about 20 m from one review to the next
        private readonly HullWatch hulls; private readonly PieceWatch watch; private readonly PieceMesh mesh = new PieceMesh(); private readonly Below ground; private readonly Gusts gusts = new Gusts(); private readonly Stopwatch clock = new Stopwatch();
        // Slots of Pieces.Carriers: craft and turrets that pieces can touch.
        private readonly AllConstruct?[] craft = new AllConstruct?[PieceLimits.MostCarriers]; private readonly MainConstruct?[] mains = new MainConstruct?[PieceLimits.MostCarriers]; private readonly HullGrid[] grids = new HullGrid[PieceLimits.MostCarriers]; private readonly bool[] near = new bool[PieceLimits.MostCarriers];
        private Pieces? pieces; private Crew? crew; private Task<PieceShapes>? shapes; private bool failed, shifted, bound; private float nextReview; private uint seed = 1;

        public PieceDirector(HullWatch hulls, Surroundings around) { this.hulls = hulls; ground = new Below(around); watch = new PieceWatch(hulls); for (int i = 0; i < grids.Length; i++) grids[i] = new HullGrid(); }

        /// <summary>For the overlay and the probe.</summary>
        public int Count => pieces?.Count ?? 0;
        public int Refused => pieces?.Refused ?? 0;
        public int Draws => mesh.Draws;
        public double Ms { get; private set; }
        /// <summary>Blocks broken since the start, by Fate.</summary>
        public readonly int[] Broken = new int[4];
        public string Status => failed ? "stopped, see log" : pieces == null ? "off" : "on";

        /// <summary>Once per frame, after the blasts were taken and before Stage.Step. On false it gives everything back and costs nothing.</summary>
        public void Step(bool on, Quality quality, float amount, Stage stage, Camera camera, Vector3 eye, float seconds)
        {
            if (failed) return; if (!on) { if (pieces != null) Stop(); return; }
            clock.Restart();
            try { if (pieces == null && !Start(quality, amount)) return; Work(pieces!, stage, camera, eye, seconds); }
            catch (Exception e) { failed = true; Stop(); Log.Error("pieces of blocks stopped after an error. The game's own pieces are back.", e); }
            Ms += (clock.Elapsed.TotalMilliseconds - Ms) * 0.05;
        }

        private bool Start(Quality quality, float amount)
        {
            // Making the shapes takes about 150 ms, once, and touches nothing of the game: so another thread does it, and they are kept.
            shapes ??= Task.Run(() => new PieceShapes()); if (!shapes.IsCompleted) return false; var made = shapes.Result; var limits = PieceLimits.For(quality);
            if (!mesh.Prepare(limits)) { failed = true; mesh.Dispose(); Log.Warn("the game's block shaders were not found, so blocks do not go to pieces. The game's own pieces stay."); return false; }
            crew = new Crew(Crew.Helpers); pieces = new Pieces(limits, made, amount) { Crew = crew }; mesh.Crew = crew; return true;
        }

        private void Work(Pieces p, Stage stage, Camera camera, Vector3 eye, float seconds)
        {
            if (seconds > 0f)
            {
                Lap(-1); watch.Look(eye, p.Limits.Range); Lap(0); if (watch.Count == 0 && p.Count == 0) { Release(p); mesh.Rest(); return; }
                stage.Blowing(gusts, Blows); watch.Settle(gusts); Lap(1); Follow(p); Break(p, BlastTracker.V(eye)); Lap(2); if (Time.time >= nextReview && p.Count > 0) Review(p);
                var wind = WorldSpecification.i?.Physics?.WindDirectionAndMagnitude ?? default; if (!(wind.sqrMagnitude < 1e4f)) wind = default;
                p.Step(seconds, BlastTracker.V(eye), BlastTracker.V(wind), gusts, ground); Lap(3); stage.Show(p.Events, p.EventCount); Lap(4);
            }
            else if (shifted) Follow(p);
            shifted = false; mesh.Draw(p, camera, eye, seconds <= 0f); if (seconds > 0f) Lap(5);
        }

        // Where the time goes, for the probe.
        private static readonly string[] steps = { "look", "settle", "break", "step", "show", "draw" }; private readonly double[] laps = new double[6]; private double lap;
        private void Lap(int step) { double now = clock.Elapsed.TotalMilliseconds; if (step >= 0) laps[step] += (now - lap - laps[step]) * 0.05; lap = now; }
        public string Timings { get { var s = ""; for (int i = 0; i < laps.Length; i++) s += $"{steps[i]} {laps[i]:F3} "; return s; } }

        // ---- from blocks to pieces ----

        private void Break(Pieces p, V3 eye)
        {
            for (int n = 0; n < p.Limits.BlocksPerFrame; n++)
            {
                int i = watch.Next(); if (i < 0) return;
                // First ours, then theirs. A block we refuse keeps the game's piece.
                if (Describe(p, watch.Waiting[i], out var wreck) && p.Break(wreck, gusts, eye) > 0) { watch.Take(i); Broken[(int)wreck.Fate]++; nextReview = 0f; }
                watch.Drop(i);
            }
        }

        private bool Describe(Pieces p, in PieceWatch.Dead d, out Wreck w)
        {
            w = default; var b = d.Block; var colours = b.MainConstruct?.ColorsRestricted; int slot = colours == null ? -1 : SlotFor(p, d.Of, d.Main); if (slot < 0) return false;
            w.Box = PieceWatch.BoxOf(b, d.Of, out w.Size, out w.InCraft); if (!w.Box.At.Finite) return false;
            Color32 c = colours!.GetColor(b.color); // the paint itself: Block.GetColor is darkened by the damage, to black for a dead block
            ref var on = ref p.Carriers[slot]; w.Speed = on.SpeedAt(w.Box.At); w.Spin = on.Spin; w.Fill = Mathf.Clamp(b.item.SizeInfo.VolumeFactor, 0.05f, 1f); w.Fate = d.Fate; w.Matter = HullGrid.MatterOf(b); w.Look = PieceMesh.LookOf(b, w.Matter);
            w.Paint = c.r | (uint)c.g << 8 | (uint)c.b << 16 | (uint)c.a << 24; w.Carrier = slot; w.Seed = seed = seed * 1664525u + 1013904223u; return true;
        }

        // ---- craft that pieces can touch ----

        private int SlotFor(Pieces p, AllConstruct of, MainConstruct main)
        {
            int free = -1; for (int i = 0; i < craft.Length; i++) { if (ReferenceEquals(craft[i], of)) return i; if (free < 0 && craft[i] is null) free = i; }
            for (int i = 0; free < 0 && i < craft.Length; i++) if (!p.Uses(i)) { Free(p, i); free = i; } // merely near
            if (free < 0) return -1;
            craft[free] = of; mains[free] = main; bound = true; Place(p, free); return free;
        }

        private void Free(Pieces p, int i) { p.Leave(i); grids[i].Use(null); craft[i] = null; mains[i] = null; }
        private void Release(Pieces p) { if (!bound) return; bound = false; for (int i = 0; i < craft.Length; i++) if (!(craft[i] is null)) Free(p, i); }

        private void Follow(Pieces p)
        {
            for (int i = 0; i < craft.Length; i++) { var c = craft[i]; if (c is null) continue; if (c.Destroyed || c.myTransform == null) Free(p, i); else Place(p, i); }
        }

        /// <summary>A turret has the speed of its craft: it has none of its own, and what it adds by turning is small.</summary>
        private void Place(Pieces p, int i)
        {
            var c = craft[i]!; var m = mains[i]!; c.myTransform.GetPositionAndRotation(out var at, out var turn); grids[i].Use(c);
            var n = new Carrier { Here = true, Pose = PieceWatch.PoseOf(at, turn), Grid = grids[i], Centre = BlastTracker.V(at) };
            if (!m.Destroyed)
            {
                var v = m.PartPhysicsRestricted.iVelocities; V3 speed = BlastTracker.V(v.VelocityVector), spin = BlastTracker.V(v.AngularVelocity), centre = BlastTracker.V(m.CentreOfMass);
                if (speed.Finite && spin.Finite && centre.Finite) { n.Speed = speed; n.Spin = spin; n.Centre = centre; }
            }
            p.Carriers[i] = n;
        }

        /// <summary>Twice a second, and when blocks broke: craft that loose pieces may reach get a slot, and those with nothing near or on them lose it.</summary>
        private void Review(Pieces p)
        {
            nextReview = Time.time + ReviewEvery; float x0 = 1e9f, y0 = 1e9f, z0 = 1e9f, x1 = -1e9f, y1 = -1e9f, z1 = -1e9f; var list = p.List;
            for (int i = 0; i < list.Length; i++)
            {
                ref var c = ref list[i]; if (!c.Used || c.Rides) continue; var a = c.At;
                x0 = Mathf.Min(x0, a.X); y0 = Mathf.Min(y0, a.Y); z0 = Mathf.Min(z0, a.Z); x1 = Mathf.Max(x1, a.X); y1 = Mathf.Max(y1, a.Y); z1 = Mathf.Max(z1, a.Z);
            }
            Array.Clear(near, 0, near.Length);
            for (int pass = 0; pass < 2; pass++) // those that have a slot first, so that it is known which can go
            {
                for (int h = 0; h < hulls.Count && x0 <= x1; h++)
                {
                    var hull = hulls[h]; var box = hull.Of.AABB; if (box == null || hull.Gone) continue; Vector3 low = box.m, high = box.M;
                    if (low.x - Around > x1 || high.x + Around < x0 || low.y - Around > y1 || high.y + Around < y0 || low.z - Around > z1 || high.z + Around < z0) continue;
                    int slot = -1, free = -1; for (int i = 0; i < craft.Length; i++) if (ReferenceEquals(craft[i], hull.Of)) slot = i; else if (free < 0 && craft[i] is null) free = i;
                    if (slot >= 0) near[slot] = true; else if (pass == 1 && free >= 0) near[SlotFor(p, hull.Of, hull.Main)] = true;
                }
                if (pass == 0) for (int i = 0; i < craft.Length; i++) if (!(craft[i] is null) && !near[i] && !p.Uses(i)) Free(p, i);
            }
        }

        // ---- special moments ----

        public void Shift(Vector3 by) { pieces?.Shift(BlastTracker.V(by)); mesh.Stale(); shifted = true; }
        /// <summary>A battle was left, or the map is open.</summary>
        public void Clear() { if (pieces != null) { Release(pieces); pieces.Clear(); } watch.Clear(); mesh.Rest(); gusts.Count = 0; nextReview = 0f; }
        /// <summary>Off, or another quality: memory goes too.</summary>
        public void Stop() { Clear(); mesh.Dispose(); pieces = null; mesh.Crew = null; crew?.Dispose(); crew = null; }
    }
}
