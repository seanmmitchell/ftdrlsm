using System;
using System.Diagnostics;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;
using Pose = FtdExplosionRealism.Core.Pose;

namespace FtdExplosionRealism.Game
{
    /// <summary>One wish of the game to show an explosion. Sure: the cause is known, so it is not looked for. Late: frames it has waited.</summary>
    internal struct Request { public Vector3 At; public float Size; public Cause Cause; public bool Sure; public byte Late; }

    /// <summary>
    /// Makes Blasts of what the hook noted: joins what belongs together, looks at craft, sea and land around each, and follows
    /// those on a hull until it is known where they get out. Main thread only, no memory made after the constructor.
    /// </summary>
    internal sealed class BlastTracker
    {
        private sealed class Track
        {
            public int Id, Mark, Told, Seen, SeenStep, Solves; public float Size, Asked, Born; public Vector3 At, Spot, Local, Normal, InMain, Swing; public Cause Cause; public Contact Contact; public Matter Matter;
            public AllConstruct? Of; public MainConstruct? Main; public IAllBasicsRestricted? All; public bool Open, Done, Wide, Pressed;
            public float Age => Time.time - Born;
            public void Leave() { Of = null; Main = null; All = null; Done = true; }
        }

        /// <summary>The vents last found somewhere. In a burning magazine one blast follows another in the same room.</summary>
        private sealed class Answer { public AllConstruct? Of; public Vector3 Local; public float Time; public int Count; public readonly Vent[] Vents = new Vent[Limits.MostVents]; }

        private const float JoinTime = 0.1f, JoinSpace = 0.5f, SmallestHull = 4f, WaitForDeaths = 0.4f, GiveUp = 0.5f, Patience = 1f, HoldsFor = 0.12f, WideFrom = 8f, Edge = 4f, SeamsFrom = 8f; private const int Settle = 3, MostSolves = 3, Through = 8;
        private readonly Track[] tracks = new Track[Limits.MostBlasts]; private readonly float[] sizes = new float[Director.MostRequests];
        private readonly VentFinder[] finders = { new VentFinder(), new VentFinder() }; private readonly HullGrid[] grids = { new HullGrid(), new HullGrid() }; private readonly Track?[] owner = new Track?[2]; private readonly bool[] wide = new bool[2];
        private readonly Answer[] answers = { new Answer(), new Answer(), new Answer(), new Answer() }; private readonly Vent[] single = new Vent[1], seams = new Vent[VentFinder.MostSeams];
        private readonly HullGrid grid = new HullGrid(); private readonly HullWatch hulls; private readonly Surroundings around; private int answerAt, step; private uint seed = 1;

        /// <summary>Openings found so far, and seconds from the last blast in a hull until its fresh breach was known. For the overlay and the probe.</summary>
        public int VentsFound { get; private set; } public float LastDelay { get; private set; }
        /// <summary>Blasts so far that found no way out and pressed through the joints of the plating.</summary>
        public int Seeped { get; private set; }
        /// <summary>Seconds from the last blast that pressed through the plating to its first jet.</summary>
        public float LastSeep { get; private set; }

        public BlastTracker(HullWatch hulls, Surroundings around) { this.hulls = hulls; this.around = around; for (int i = 0; i < tracks.Length; i++) tracks[i] = new Track(); }

        /// <summary>A physics step begins. Blocks die in physics steps, so waiting is counted in them.</summary>
        public void PhysicsStep() => step++;

        // ---- from requests to blasts ----

        /// <summary>Returns how many requests are left at the start of the list for the next frame, because the time was up.</summary>
        public int Take(Request[] requests, int count, Stage stage, Limits limits, Vector3 eye, long until)
        {
            if (count == 0) return 0;
            for (int i = 0; i < count; i++) { ref var r = ref requests[i]; if (!r.Sure && Force(r.At, out var f)) { if (f.Flak) { r.Cause = Cause.Flak; r.Sure = true; } else if (f.Radius > r.Size * 1.05f) { if (Burns(r.Size, f.Radius)) r.Cause = Cause.Magazine; r.Size = f.Radius; } } sizes[i] = r.Size; }
            Array.Sort(sizes, requests, 0, count); int looks = 0, left = 0;
            for (int i = count - 1; i >= 0; i--) // the largest first: the others join it
            {
                ref var r = ref requests[i]; if (Joined(r, stage)) continue;
                bool near = r.Cause != Cause.Nuke && (r.At - eye).sqrMagnitude < limits.HullRange * limits.HullRange, small = r.Size < SmallestHull;
                if (near && !small && looks++ >= 2 && r.Late < 5 && Stopwatch.GetTimestamp() > until) { r.Late++; requests[count - ++left] = r; continue; } // these places were dealt with already
                var b = new Blast { At = V(r.At), Size = r.Size, Cause = r.Cause, OverSea = around.OverSea(r.At), OverLand = around.OverLand(r.At), Seed = seed = seed * 1664525u + 1013904223u };
                HullWatch.Hull? on = null; var local = default(Vector3); if (near) { on = Find(r.At, small ? 1 : 3, out local); if (on != null) Touch(ref b, r, on, local); }
                Surface(ref b, r.At);
                int id = stage.Begin(b); if (id == 0) continue;
                Publish(b); var t = Free(); if (t == null) continue;
                t.Id = id; t.Size = b.Size; t.Asked = r.Size; t.Born = Time.time; t.At = t.Spot = r.At; t.Cause = b.Cause; t.Contact = b.Contact; t.Matter = b.Matter; t.Open = t.Wide = t.Pressed = false; t.Solves = 0; t.Swing = default; t.Normal = default; t.Done = false;
                if (on == null || small) { t.Leave(); continue; }
                t.Of = on.Of; t.Main = on.Main; t.All = on.All; t.Local = local; t.Normal = on.Of.myTransform.InverseTransformDirection(U(b.Normal)); t.InMain = InMain(t); t.Mark = t.Told = t.Seen = on.Before(r.Late > 0); t.SeenStep = step;
            }
            if (left > 0) Array.Copy(requests, count - left, requests, 0, left); return left;
        }

        /// <summary>One shell may ask twice, and a chain of clips asks many times. What is close in time and place is one blast.</summary>
        private bool Joined(in Request r, Stage stage)
        {
            foreach (var t in tracks)
            {
                if (t.Id == 0 || t.Age > JoinTime || r.Cause == Cause.Nuke && t.Cause != Cause.Nuke) continue; float reach = Mathf.Max(JoinSpace, 0.5f * Mathf.Max(t.Size, r.Size)); if ((t.At - r.At).sqrMagnitude > reach * reach) continue;
                if (r.Size > t.Size) { stage.Grow(t.Id, r.Size, r.Sure ? r.Cause : t.Cause); t.Size = r.Size; } return true;
            }
            return false;
        }

        /// <summary>The craft or turret with a block next to this place, or around it.</summary>
        private HullWatch.Hull? Find(Vector3 at, int reach, out Vector3 local)
        {
            HullWatch.Hull? best = null; int near = int.MaxValue; local = default;
            for (int i = 0; i < hulls.Count && near > 0; i++)
            {
                var h = hulls[i]; var box = h.Of.AABB; if (box == null || !box.Contains(at, Edge) || h.Gone) continue;
                var p = h.Of.myTransform.InverseTransformPoint(at); grid.Use(h.Of); int d = grid.Near(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z), reach); if (d < near) { near = d; best = h; local = p; }
            }
            if (best == null && reach > 1) // nothing near, but it may be in the middle of a large room
                for (int i = 0; i < hulls.Count; i++)
                {
                    var h = hulls[i]; var box = h.Of.AABB; if (box == null || !box.Contains(at, 0f) || h.Gone) continue;
                    var p = h.Of.myTransform.InverseTransformPoint(at); grid.Use(h.Of); if (VentFinder.Peek(grid, Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y), Mathf.RoundToInt(p.z), out _) != Contact.Inside) continue;
                    best = h; local = p; break;
                }
            grid.Use(null); return best;
        }

        private void Touch(ref Blast b, in Request r, HullWatch.Hull on, Vector3 local)
        {
            grid.Use(on.Of); int x = Mathf.RoundToInt(local.x), y = Mathf.RoundToInt(local.y), z = Mathf.RoundToInt(local.z); var block = grid.At(x, y, z);
            if (!(block is null))
            {
                b.Matter = HullGrid.MatterOf(block);
                // Ammunition and fuel go off in the middle of their own block. A shell never hits that exactly.
                if (!r.Sure && (local - new Vector3(x, y, z)).sqrMagnitude < 0.01f) { var c = HullGrid.CauseOf(block); if (c != Cause.Shell) b.Cause = c; }
            }
            b.Contact = Contact.Skin;
            if (r.Size >= SmallestHull)
            {
                var normal = default(V3); b.Contact = VentFinder.Nearest(grid, V(local), out int a, out int c, out int e) ? VentFinder.Peek(grid, a, c, e, out normal) : Contact.Inside;
                b.Normal = V(on.Of.myTransform.TransformDirection(U(normal)));
                if (block is null && normal.Length > 0.5f) { var n = grid.At(Mathf.RoundToInt(a - normal.X * 1.5f), Mathf.RoundToInt(c - normal.Y * 1.5f), Mathf.RoundToInt(e - normal.Z * 1.5f)) ?? grid.At(Mathf.RoundToInt(a - normal.X), Mathf.RoundToInt(c - normal.Y), Mathf.RoundToInt(e - normal.Z)); if (!(n is null)) b.Matter = HullGrid.MatterOf(n); }
            }
            b.Carry = V(Speed(on.Main, r.At)); if (!b.Carry.Finite) b.Carry = default; grid.Use(null);
        }

        /// <summary>Sea first, because it covers the ground. A blast on a ship is only a blast at sea when it reaches the water.</summary>
        private void Surface(ref Blast b, Vector3 at)
        {
            if (b.Contact == Contact.Inside) return; float s = b.Size, reach = s * (b.Contact == Contact.Skin ? 0.3f : 0.6f);
            if (b.OverSea <= b.OverLand && b.OverSea < reach) { b.Medium = b.OverSea < -0.3f * s ? Medium.Deep : Medium.Sea; return; }
            if (b.OverLand >= reach || b.Contact == Contact.Skin) return;
            b.Medium = Medium.Ground; b.Normal = V(Surroundings.Slope(at)); float high = b.OverSea - b.OverLand; b.Matter = b.OverSea < Blast.Nothing && high < 4f ? Matter.Sand : Matter.Earth; // a beach
        }

        private static void Publish(in Blast b)
        {
            int i = Api.Count % Api.Where.Length; Api.Where[i] = new Vector4(b.At.X, b.At.Y, b.At.Z, Time.time);
            Api.What[i] = new Vector4(b.Size, b.Contact == Contact.Inside ? 0.3f : 1f, b.OverSea, Api.Count); Api.Count++;
        }

        private Track? Free() { foreach (var t in tracks) if (t.Id == 0) return t; return null; }

        // ---- the true size ----

        private bool Force(Vector3 at, out HullWatch.Force force)
        {
            for (int i = 0; i < hulls.ForceCount; i++) { force = hulls.Forces[i]; if (Time.time - force.Time < 0.25f && (force.At - at).sqrMagnitude < 0.02f) return true; }
            force = default; return false;
        }

        /// <summary>Only a block that dies with something in it asks for less than it does.</summary>
        private static bool Burns(float asked, float real) => asked <= 6f && real > asked * 1.3f;

        /// <summary>The game often works out the damage after it asked for the picture. A burst magazine asks for 6 m whatever was in it.</summary>
        public void Resize(Stage stage)
        {
            foreach (var t in tracks)
            {
                if (t.Id == 0 || t.Age > 0.25f || !Force(t.Spot, out var f)) continue;
                if (f.Flak) { if (t.Cause != Cause.Flak) { t.Cause = Cause.Flak; t.Size *= 1.001f; stage.Grow(t.Id, t.Size, t.Cause); } continue; } // Grow only listens to what is larger
                if (f.Radius < t.Size * 1.05f) continue;
                if (t.Cause == Cause.Shell && Burns(t.Asked, f.Radius)) t.Cause = Cause.Magazine;
                t.Size = f.Radius; stage.Grow(t.Id, t.Size, t.Cause);
            }
        }

        // ---- where it gets out ----

        /// <summary>Follow the craft, watch for blocks that die, and look for vents until the time is up.</summary>
        public void Step(Stage stage, float seconds, long until)
        {
            foreach (var t in tracks)
            {
                if (t.Id == 0) continue; if (!stage.Going(t.Id)) { Drop(t); continue; }
                if (t.Of == null) continue; if (t.Done && !t.Open && t.Age > WaitForDeaths) { t.Leave(); continue; }
                if (t.Of.Destroyed || t.Of.myTransform == null) { if (t.Contact == Contact.Inside && !t.Open) Burst(t, stage, Pose.Level(V(t.At)), default, Vector3.up); Release(t); t.Leave(); continue; } // nothing is left to hold it in
                var pose = PoseOf(t.Of.myTransform); t.At = U(pose.Point(V(t.Local))); Swing(t, seconds);
                if (t.Open) { var v = V(Speed(t.Main!, t.At) + t.Swing); stage.Follow(t.Id, pose, v.Finite ? v : default); }
                if (!t.Done) Watch(t, stage, pose);
            }
            for (int i = 0; i < 2; i++)
            {
                var t = owner[i] ?? Next(i); if (t == null) continue; var finder = finders[i]; if (!finder.Busy) continue;
                if (finder.Work(until)) Found(t, i, stage, PoseOf(t.Of!.myTransform));
            }
        }

        private void Watch(Track t, Stage stage, in Pose pose)
        {
            int dead = t.All!.Dead.Count; t.Mark = Math.Min(t.Mark, dead); t.Told = Math.Min(t.Told, dead); // repairs take blocks off the list
            if (dead > t.Seen) t.SeenStep = step; t.Seen = dead; float age = t.Age; int i = Owned(t);
            if (i >= 0 && finders[i].Reading && t.Seen > t.Told) Report(t, i);
            if (i >= 0 && !finders[i].Busy)
            {
                if (Wants(t)) Ask(t, i);
                else if (age > WaitForDeaths || Waiting()) Release(t); // it may ask again
            }
            if (i < 0 && Wants(t) && age > 0.05f && Known(t) is { } a) { Open(t, stage, a.Vents, a.Count, pose); t.Solves++; t.Told = t.Seen; return; }
            if (!t.Pressed && t.Solves > 0 && Shut(t) && age > HoldsFor && dead == t.Told && step - t.SeenStep >= Settle && (i < 0 || !finders[i].Busy)) { t.Pressed = true; Seep(t, stage, pose); } // the search found it sealed and nothing breaks any more. A hole that comes later takes over
            if (age < GiveUp || i >= 0 || age < Patience && Wants(t)) return;
            if (t.Contact == Contact.Inside && !t.Open) { if (t.Solves == 0) Burst(t, stage, pose, t.Local, t.Normal); else Seep(t, stage, pose); } // never got its turn, or is sealed
            t.Done = true;
        }

        /// <summary>At once for a blast that is shut in, and again as soon as more blocks die. For any other when its dead blocks are complete.</summary>
        private bool Wants(Track t) => !t.Done && t.Solves < MostSolves && (t.Contact == Contact.Inside && t.Solves == 0 || t.Seen > t.Told && (Shut(t) || step - t.SeenStep >= Settle || t.Age > WaitForDeaths));
        private static bool Shut(Track t) => t.Contact == Contact.Inside && !t.Open; // its fire waits for the first hole, and what flies out is already on its way
        /// <summary>A blast was shut in a moment ago. Then the search is worth more time than usual.</summary>
        public bool Urgent { get { foreach (var t in tracks) if (t.Id != 0 && t.Of != null && !t.Done && Shut(t) && t.Age < 0.25f) return true; return false; } }
        private int Owned(Track t) => ReferenceEquals(owner[0], t) ? 0 : ReferenceEquals(owner[1], t) ? 1 : -1;
        private bool Waiting() { foreach (var t in tracks) if (t.Id != 0 && t.Of != null && Wants(t) && Owned(t) < 0) return true; return false; }

        private Track? Next(int i)
        {
            Track? best = null; foreach (var t in tracks) if (t.Id != 0 && t.Of != null && (best == null || t.Size > best.Size) && Wants(t) && Owned(t) < 0) best = t;
            if (best != null) { owner[i] = best; grids[i].Use(best.Of); Ask(best, i, true); } return best;
        }

        private static bool Wide(Track t) => t.Wide || t.Size > WideFrom; // how far around the finder reads

        private void Ask(Track t, int i, bool fresh = false)
        {
            if (fresh || wide[i] != Wide(t)) { wide[i] = Wide(t); grids[i].Use(t.Of); finders[i].Begin(grids[i], V(t.Local), wide[i] ? Mathf.Max(t.Size, WideFrom + 1f) : t.Size); t.Told = t.Mark; }
            Report(t, i); if (!fresh) finders[i].Again();
        }

        private void Report(Track t, int i)
        {
            var dead = t.All!.Dead.Blocks; int end = Math.Min(dead.Count, t.Told + 4000);
            for (int k = t.Told; k < end; k++) { var b = dead[k]; if (b is null) continue; var cells = b.LocalPositions; if (cells == null) continue; byte m = (byte)HullGrid.MatterOf(b); for (int c = 0; c < cells.Length; c++) finders[i].Broke(cells[c].x, cells[c].y, cells[c].z, m); }
            t.Told = dead.Count;
        }

        private void Found(Track t, int i, Stage stage, in Pose pose)
        {
            var f = finders[i]; t.Solves++; float torn = 0f; for (int k = 0; k < f.Count; k++) torn += f.Vents[k].Fresh;
            if (t.Contact == Contact.Inside)
            {
                if (f.Count > 0) { Open(t, stage, f.Vents, f.Count, pose); Remember(t, f); }
                else if (f.Contact == Contact.Inside) { if (!Wide(t)) { t.Wide = true; t.Solves--; } else if (t.Age < WaitForDeaths) t.Solves = Math.Min(t.Solves, 1); } // the way out may be at the far end of the room
                else Burst(t, stage, pose, t.Local, U(f.Normal)); // what was around it is gone
            }
            else if (torn > 0f && f.Room >= Through) Open(t, stage, f.Vents, f.Count, pose); // else only a dent
            if (torn > 0f) LastDelay = t.Age;
        }

        private void Open(Track t, Stage stage, Vent[] vents, int count, in Pose pose) { t.Open = true; VentsFound += count; stage.Open(t.Id, vents, count, pose); }

        /// <summary>One wide way out, for a blast that tore away what was around it.</summary>
        private void Burst(Track t, Stage stage, in Pose pose, Vector3 at, Vector3 way)
        {
            if (way.sqrMagnitude < 0.5f) way = U(new V3(pose.Right.Y, pose.Up.Y, pose.Ahead.Y)); // up, in the axes of the craft
            float area = Mathf.Clamp(t.Size * t.Size * 0.5f, 4f, 200f); single[0] = new Vent { At = V(at), Normal = V(way.normalized), Area = area, Fresh = area, Matter = t.Matter }; Open(t, stage, single, 1, pose);
        }

        /// <summary>Nothing gave way. A large blast still shows: gas under that pressure finds the joints where the skin is near and thin. A small one, or one deep in the ship, stays inside.</summary>
        private void Seep(Track t, Stage stage, in Pose pose)
        {
            int all = 0, n = 0;
            if (t.Size >= SeamsFrom || t.Cause == Cause.Magazine || t.Cause == Cause.Fuel) { grid.Use(t.Of); all = VentFinder.Seams(grid, V(t.Local), t.Size, seams); grid.Use(null); }
            for (int i = 0; i < all && n < 2; i++) if ((n == 0 || (seams[i].At - seams[0].At).Length > 0.4f * t.Size) && around.OverSea(U(pose.Point(seams[i].At))) > 0.3f) seams[n++] = seams[i]; // two jets side by side would look like one
            if (n > 0) { t.Open = true; Seeped++; LastSeep = t.Age; } stage.Open(t.Id, seams, n, pose);
        }

        private void Remember(Track t, VentFinder f)
        {
            var a = answers[answerAt = (answerAt + 1) % answers.Length]; a.Of = t.Of; a.Local = t.Local; a.Time = Time.time; a.Count = f.Count; Array.Copy(f.Vents, a.Vents, f.Count);
        }

        private Answer? Known(Track t) { foreach (var a in answers) if (ReferenceEquals(a.Of, t.Of) && Time.time - a.Time < 0.5f && t.Contact == Contact.Inside && (a.Local - t.Local).sqrMagnitude < 36f) return a; return null; }

        // ---- moving along ----

        private static Pose PoseOf(Transform t) => new Pose { At = V(t.position), Right = V(t.right), Up = V(t.up), Ahead = V(t.forward) };

        private static Vector3 Speed(MainConstruct c, Vector3 at) { if (c.Destroyed) return default; var v = c.PartPhysicsRestricted.iVelocities; return v.VelocityVector + Vector3.Cross(v.AngularVelocity, at - c.CentreOfMass); }

        private static Vector3 InMain(Track t) => ReferenceEquals(t.Of, t.Main) || t.Main!.myTransform == null ? default : t.Main.myTransform.InverseTransformPoint(t.Of!.myTransform.TransformPoint(t.Local));

        /// <summary>What a turret adds by turning. Taken from its movement on the craft, because it has no velocity of its own.</summary>
        private static void Swing(Track t, float seconds)
        {
            if (seconds <= 0f || ReferenceEquals(t.Of, t.Main) || t.Main!.myTransform == null) return;
            var now = InMain(t); var v = t.Main.myTransform.TransformDirection(now - t.InMain) / seconds; t.InMain = now; if (v.sqrMagnitude < 1e4f) t.Swing = Vector3.Lerp(t.Swing, v, 0.2f);
        }

        /// <summary>A blast on a craft within the last 0.4 s near this place, for the game's debris.</summary>
        public bool Recent(Vector3 at) { foreach (var t in tracks) if (t.Id != 0 && t.Of != null && t.Size >= 5f && t.Age < 0.4f && (t.At - at).sqrMagnitude < t.Size * t.Size) return true; return false; }
        public bool AnyRecent { get { foreach (var t in tracks) if (t.Id != 0 && t.Of != null && t.Size >= 5f && t.Age < 0.4f) return true; return false; } }

        public void Shift(Vector3 by) { foreach (var t in tracks) { t.At += by; t.Spot += by; } }
        private void Release(Track t) { int i = Owned(t); if (i < 0) return; finders[i].Cancel(); grids[i].Use(null); owner[i] = null; }
        private void Drop(Track t) { Release(t); t.Leave(); t.Id = 0; }
        public void Clear() { foreach (var t in tracks) if (t.Id != 0) Drop(t); foreach (var a in answers) a.Of = null; }

        internal static V3 V(Vector3 v) => new V3(v.x, v.y, v.z);
        internal static Vector3 U(V3 v) => new Vector3(v.X, v.Y, v.Z);
    }
}
