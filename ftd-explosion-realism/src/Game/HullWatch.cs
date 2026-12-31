using System;
using System.Collections.Generic;
using System.Reflection;
using BrilliantSkies.Common.Explosions;
using BrilliantSkies.Core;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Knows the craft and turrets near the camera and how many dead blocks each had a moment ago, because blocks may die before
    /// we hear of the blast. Also reads how large the game made each explosion. Reads only, main thread only, no memory made after the constructor.
    /// </summary>
    internal sealed class HullWatch
    {
        internal sealed class Hull
        {
            public AllConstruct Of = null!; public MainConstruct Main = null!; public IAllBasicsRestricted All = null!; public List<ExplosionForce>? Forces; public bool Seen;
            private readonly int[] dead = new int[8]; private int at;
            public bool Gone => Of.Destroyed || Of.myTransform == null;
            public void Start(AllConstruct of, MainConstruct main) { Of = of; Main = main; All = of.AllBasicsRestricted; Forces = null; for (int i = 0; i < dead.Length; i++) dead[i] = All.Dead.Count; }
            public void Note() { at = (at + 1) & 7; dead[at] = All.Dead.Count; }
            /// <summary>
            /// Length of the list of dead blocks before a blast that is new in this frame. The oldest number we have if the blast had to wait, and on a client,
            /// where it is not certain whether the blast or its dead blocks come first.
            /// </summary>
            public int Before(bool late) { int n = Math.Min(dead[at], All.Dead.Count); if (late || Net.IsClient) for (int i = 0; i < dead.Length; i++) n = Math.Min(n, dead[i]); return n; }
        }

        /// <summary>One explosion as the game worked it out. Known only where a craft was in reach, and not on a client.</summary>
        internal struct Force { public Vector3 At; public float Radius, Time; public bool Flak; }

        private const int Most = 160; private const float NotesEvery = 0.035f; // eight notes: a quarter of a second
        // The game's explosion regulator pushes the craft and forgets the list in the same physics step.
        private static readonly FieldInfo? List = typeof(ExplosionRegulator).GetField("Forces", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Hull[] hulls = new Hull[Most]; private readonly List<MainConstruct> present = new List<MainConstruct>(64);
        private float nextSurvey, nextNote; private int forceAt; private bool blind = List == null;
        public readonly Force[] Forces = new Force[64]; public int ForceCount => Math.Min(forceAt, Forces.Length);
        public int Count { get; private set; }
        public Hull this[int i] => hulls[i];

        public HullWatch() { for (int i = 0; i < Most; i++) hulls[i] = new Hull(); if (blind) Log.Warn("the true size of explosions cannot be read in this game version, so magazines look smaller than they are"); }

        /// <summary>Twice a second: which hulls are near enough. All craft first, then their turrets.</summary>
        public void Survey(Vector3 eye, float range)
        {
            if (Time.unscaledTime < nextSurvey) return;
            nextSurvey = Time.unscaledTime + 0.5f; present.Clear(); lock (StaticConstructablesManager.LOCK) present.AddRange(StaticConstructablesManager.Constructables);
            for (int i = 0; i < Count; i++) hulls[i].Seen = false;
            foreach (var c in present) if (c != null && !c.Destroyed && c.myTransform != null && c.AABB != null && c.AABB.ShortestDistanceFromPoint(eye) < range) See(c, c);
            int mains = Count;
            for (int i = 0; i < mains; i++) { if (!hulls[i].Seen || !ReferenceEquals(hulls[i].Of, hulls[i].Main)) continue; var below = hulls[i].All.AllSubconstructsBelowUs; for (int k = 0; k < below.Count; k++) { var s = below[k]; if (s != null && !s.Destroyed && s.myTransform != null) See(s, hulls[i].Main); } }
            for (int i = Count - 1; i >= 0; i--) if (!hulls[i].Seen) { Count--; (hulls[i], hulls[Count]) = (hulls[Count], hulls[i]); hulls[Count].Of = null!; hulls[Count].Main = null!; hulls[Count].All = null!; hulls[Count].Forces = null; }
            present.Clear();
        }

        private void See(AllConstruct c, MainConstruct main)
        {
            Hull? h = null; for (int i = 0; i < Count; i++) if (ReferenceEquals(hulls[i].Of, c)) { h = hulls[i]; break; }
            if (h == null) { if (Count == Most) return; h = hulls[Count++]; h.Start(c, main); }
            h.Seen = true; if (!blind && ReferenceEquals(c, main) && main.PlatformPhysicsRestricted?.ExplosionRegulator is ExplosionRegulator r) h.Forces = (List<ExplosionForce>?)List!.GetValue(r); // made once per craft, so it can be kept
        }

        /// <summary>At the end of each frame, so that the last note is older than any blast of the next one.</summary>
        public void Note() { if (Time.unscaledTime < nextNote) return; nextNote = Time.unscaledTime + NotesEvery; for (int i = 0; i < Count; i++) if (!hulls[i].Of.Destroyed) hulls[i].Note(); }

        /// <summary>Before each physics step, just before the game clears its lists. False if there was nothing new.</summary>
        public bool ReadForces()
        {
            int had = forceAt; if (blind) return false;
            for (int i = 0; i < Count; i++)
            {
                var list = hulls[i].Forces; if (list == null || list.Count == 0) continue;
                for (int k = 0; k < list.Count; k++)
                {
                    var f = list[k]; if (f == null) continue; var at = f.Position; bool twice = false; // every craft in reach has the same one
                    for (int j = Math.Max(0, forceAt - Forces.Length); j < forceAt && !twice; j++) { ref var o = ref Forces[j & 63]; twice = o.Radius == f.ExplosionRadius && Time.time - o.Time < 0.1f && (o.At - at).sqrMagnitude < 0.01f; }
                    if (twice) continue;
                    // Radius = damage^0.3 for all but flak, which has three times that.
                    float damage = f.ForceMagnitude / StaticPhysics.explosionDamageToForceFactor; Forces[forceAt++ & 63] = new Force { At = at, Radius = f.ExplosionRadius, Time = Time.time, Flak = f.ExplosionRadius > 4f && f.ExplosionRadius > 1.5f * Mathf.Pow(damage, 0.3f) };
                    if (forceAt > 1 << 30) forceAt -= 1 << 29;
                }
            }
            return forceAt != had;
        }

        /// <summary>Stop reading sizes after a fault. The mod goes on without them.</summary>
        public void GoBlind(Exception e) { if (blind) return; blind = true; Log.Warn("the true size of explosions cannot be read, so magazines look smaller than they are: " + e.Message); }

        public void Shift(Vector3 by) { for (int i = 0; i < Forces.Length; i++) Forces[i].At += by; }
        public void Clear() { for (int i = 0; i < Count; i++) { hulls[i].Of = null!; hulls[i].Main = null!; hulls[i].All = null!; hulls[i].Forces = null; } Count = forceAt = 0; nextSurvey = 0f; }
    }
}
