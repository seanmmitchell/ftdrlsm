using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage.Effects;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Shows the fires that burn on craft. The game keeps one particle system for each craft on fire and makes a particle for every burning
    /// block, each about every 3 s, on the host and on clients alike. Those particles are read here, a few times a second. Their drawing is
    /// switched off, and they are told to go on while unseen. The fire itself, which a worker thread of the game works out, is never touched.
    /// </summary>
    internal sealed class FireWatch
    {
        private sealed class Blaze { public FireParent Of = null!; public Transform? Craft; public ParticleSystem? System; public Renderer[] Drawn = Array.Empty<Renderer>(); public ParticleSystemCullingMode Culling; public int Number; public float Next; public Vector3 At, Speed; public bool Ours, Seen, Told; }

        private const int Most = 48, MostParticles = 1024; private const float Every = 0.17f, Outward = 0.6f, Shut = 0.12f;
        private static readonly FieldInfo? Parents = typeof(DistributedFireManager).GetField("_parents", BindingFlags.Instance | BindingFlags.NonPublic), Lock = typeof(DistributedFireManager).GetField("_parentsLock", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly Blaze[] blazes = new Blaze[Most]; private readonly ParticleSystem.Particle[] particles = new ParticleSystem.Particle[MostParticles]; private readonly F4[] cells = new F4[MostParticles];
        private readonly HullWatch hulls; private readonly Surroundings around; private readonly HullGrid grid = new HullGrid(); private int count, numbers; private bool blind;

        public static bool Possible => Parents != null && Lock != null;
        /// <summary>Craft on fire that we show, and their burning blocks. For the overlay and the probe.</summary>
        public int Craft { get; private set; } public int Cells { get { int n = 0; for (int i = 0; i < count; i++) if (blazes[i].Ours) n += blazes[i].System == null ? 0 : blazes[i].System!.particleCount; return n; } }

        public FireWatch(HullWatch hulls, Surroundings around)
        {
            this.hulls = hulls; this.around = around; for (int i = 0; i < Most; i++) blazes[i] = new Blaze(); if (!Possible) { blind = true; Log.Warn("fires on craft keep the game's own look in this game version"); }
        }

        /// <summary>Once per frame, before Stage.Step.</summary>
        public void Step(bool on, Stage stage, Vector3 eye, float range, float seconds)
        {
            if (!on || blind) { Release(); return; }
            Survey(); Craft = 0;
            for (int i = 0; i < count; i++)
            {
                var b = blazes[i]; bool near = (b.Craft!.position - eye).sqrMagnitude < range * range * (b.Ours ? 1f : 0.95f); if (near != b.Ours) Take(b, near); if (!b.Ours) continue; Craft++;
                var at = b.Craft.position; if (seconds > 0f) { var v = (at - b.At) / seconds; b.Speed = b.Told && v.sqrMagnitude < 1e6f ? Vector3.Lerp(b.Speed, v, 1f - Mathf.Exp(-6f * seconds)) : Vector3.zero; } b.At = at; b.Told = true;
                var pose = PieceWatch.PoseOf(at, b.Craft.rotation); if (!pose.At.Finite) continue; float over = around.OverSea(at), sea = over < Blast.Nothing * 0.5f ? at.y - over : -1e6f; var speed = BlastTracker.V(b.Speed);
                if (Time.time < b.Next && Time.time > b.Next - 1f) stage.Carry(b.Number, pose, speed, sea);
                else { b.Next = Time.time + Every; stage.Burns(b.Number, cells, Read(b), pose, speed, sea); }
            }
        }

        // Which craft burn. A worker thread of the game adds to its list, so this holds its lock, or waits for the next frame.
        private void Survey()
        {
            var all = DistributedFireManager.Instance; if (all is null || !(Parents!.GetValue(all) is List<FireParent> list)) { Release(); return; } if (list.Count == 0 && count == 0) return; var held = Lock!.GetValue(all); if (held == null || !Monitor.TryEnter(held)) { Drop(false); return; }
            try
            {
                for (int i = 0; i < count; i++) blazes[i].Seen = false;
                for (int k = 0; k < list.Count; k++)
                {
                    var p = list[k]; if (p is null) continue; Blaze? b = null; for (int i = 0; i < count; i++) if (ReferenceEquals(blazes[i].Of, p)) { b = blazes[i]; break; }
                    if (b != null) { b.Seen = true; continue; } if (count == Most || p.Transform == null || p.FireSystem == null) continue;
                    b = blazes[count++]; b.Of = p; b.Craft = p.Transform; b.System = p.FireSystem; b.Drawn = p.FireSystem.GetComponentsInChildren<Renderer>(true); b.Number = ++numbers; b.Next = 0f; b.Speed = default; b.Ours = b.Told = false; b.Seen = true;
                }
            }
            finally { Monitor.Exit(held); }
            Drop(true);
        }

        // Those that the game has done with. Our flames then go out by themselves, because nobody speaks of them any more.
        private void Drop(bool unseen)
        {
            for (int i = count - 1; i >= 0; i--) { var b = blazes[i]; if ((b.Seen || !unseen) && b.Craft != null && b.System != null) continue; Take(b, false); Forget(b); (blazes[i], blazes[count - 1]) = (blazes[count - 1], b); count--; }
        }

        private static void Forget(Blaze b) { b.Of = null!; b.Craft = null; b.System = null; b.Drawn = Array.Empty<Renderer>(); }

        // While it is not drawn Unity could also stop moving it, and then its particles would never end.
        private static void Take(Blaze b, bool ours)
        {
            if (b.Ours == ours) return; b.Ours = ours; b.Told = false; foreach (var r in b.Drawn) if (r != null) r.forceRenderingOff = ours; if (b.System == null) return;
            var main = b.System.main; if (ours) { b.Culling = main.cullingMode; main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate; } else main.cullingMode = b.Culling;
        }

        /// <summary>The burning blocks in the axes of the craft. Those with no free side only glow through, and the others burn on the side that is free.</summary>
        private int Read(Blaze b)
        {
            var system = b.System!; int n = system.GetParticles(particles), all = 0; bool world = system.main.simulationSpace == ParticleSystemSimulationSpace.World; var to = world ? b.Craft!.worldToLocalMatrix : b.Craft!.worldToLocalMatrix * system.transform.localToWorldMatrix; bool same = !world && to.isIdentity;
            AllConstruct? of = null; for (int i = 0; i < hulls.Count; i++) if (ReferenceEquals(hulls[i].Of.myTransform, b.Craft)) { of = hulls[i].Of; break; } if (!(of is null) && of.Destroyed) of = null; grid.Use(of);
            for (int i = 0; i < n; i++)
            {
                if (particles[i].remainingLifetime <= 0f) continue; var at = particles[i].position; if (!same) at = to.MultiplyPoint3x4(at); float w = Mathf.Clamp(particles[i].startSize * 0.33f, 0.4f, 1.2f);
                if (!(of is null))
                {
                    int x = Mathf.RoundToInt(at.x), y = Mathf.RoundToInt(at.y), z = Mathf.RoundToInt(at.z); var free = Vector3.zero; int open = 0; // the particle lies up to 0.8 m beside its block, which is near enough
                    for (int k = 0; k < 6; k++) { int a = k >> 1, s = (k & 1) * 2 - 1; if (grid.Cell(x + (a == 0 ? s : 0), y + (a == 1 ? s : 0), z + (a == 2 ? s : 0)) == Core.Cells.Whole) continue; open++; free[a] += s; }
                    if (open == 0) w *= Shut; else at += free.normalized * Outward;
                }
                cells[all++] = new F4(at.x, at.y, at.z, w);
            }
            grid.Use(null); return all;
        }

        /// <summary>The game moved its coordinates.</summary>
        public void Shift(Vector3 by) { for (int i = 0; i < count; i++) blazes[i].At += by; }

        /// <summary>The game draws its fires again.</summary>
        public void Release() { for (int i = 0; i < count; i++) { Take(blazes[i], false); Forget(blazes[i]); } count = Craft = 0; }
    }
}
