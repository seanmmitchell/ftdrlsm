using System;
using System.Collections.Generic;
using System.Reflection;
using BrilliantSkies.Core;
using BrilliantSkies.Core.Pooling;
using BrilliantSkies.Core.Timing;
using BrilliantSkies.Core.Widgets;
using BrilliantSkies.Ftd.Constructs.Modules.All.FireDamage.Effects;
using BrilliantSkies.Ftd.Game.Pools;
using BrilliantSkies.Modding.Types;
using FtdExplosionRealism.Core;
using UnityEngine;
using Pose = FtdExplosionRealism.Core.Pose;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// Finds blocks that have just died on the hulls of HullWatch, tells what killed them, and takes the game's own piece of such a block away
    /// once ours are there. Reads the game, and writes nothing but SingleBlockDamage.Deactivate, which the game itself calls after 10 to 15 s.
    /// Main thread only, no memory made after the constructor. While nothing dies it compares one number per hull.
    /// </summary>
    internal sealed class PieceWatch
    {
        /// <summary>One dead block that waits for its pieces. Slot: the game's piece for it, or -1. Stamp: when that was switched on. Worth: size as seen, cubed.</summary>
        internal struct Dead { public Block Block; public AllConstruct Of; public MainConstruct Main; public int Slot; public float Stamp, Since, Worth; public Fate Fate; public bool Known; }
        private struct Mark { public AllConstruct? Of; public int Count; public float Born; }
        private struct Loose { public int Slot; public ItemDefinition? Item; public Vector3 At; public float Stamp; }

        private const float Settling = 1f, GiveUp = 0.15f, Young = 0.6f, Burnt = 0.35f, Afterglow = 5f; private const int MostRead = 600; // of one hull in one frame
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        // Of a loose piece: whose it is, and when it was switched on. Of the flames a client sees: whose, and when each cell last burned.
        private static readonly FieldInfo? Item = typeof(SingleBlockDamage).GetField("item", Private), Started = typeof(SingleBlockDamage).GetField("_activationTime", Private);
        private static readonly FieldInfo? Parents = typeof(DistributedFireManager).GetField("_parents", Private), Times = typeof(FireParent).GetField("_timeDictionary", Private);

        private readonly HullWatch hulls; private readonly Mark[] marks = new Mark[256]; private readonly Loose[] loose = new Loose[256];
        // tick: the game's clock at the last look. seen: per slot, the start of the piece last looked at.
        private int met, looseCount; private float tick; private float[] seen = Array.Empty<float>(); private bool full; private SingleBlockDamagePool? pool; private DebrisPool? groups;

        /// <summary>Those found and not yet broken or given up. Fixed length.</summary>
        public readonly Dead[] Waiting = new Dead[128]; public int Count { get; private set; }

        public PieceWatch(HullWatch hulls)
        {
            this.hulls = hulls;
            if (Item == null) Log.Warn("the game's loose blocks cannot be told apart in this version, so only blocks that explode go to pieces");
            if (Parents == null || Times == null) Log.Warn("fire on other players' machines cannot be read in this version, so as a client burned blocks look as if they were shot");
        }

        // ---- who died ----

        /// <summary>New entries at the end of each list of dead blocks, near enough to be worth it.</summary>
        public void Look(Vector3 eye, float range)
        {
            float now = Time.time; bool listed = false;
            for (int i = 0; i < hulls.Count; i++)
            {
                var h = hulls[i]; ref var m = ref marks[i]; if (!ReferenceEquals(m.Of, h.Of)) Meet(i, h, now); if (h.Of.Destroyed) continue;
                int dead = h.All.Dead.Count, from = m.Count; if (dead == from) continue;
                m.Count = dead; if (dead < from || now - m.Born < Settling || h.Gone) continue; // repairs shorten the list, and a damaged blueprint fills it while it loads
                if (!listed) { listed = true; List(); }
                Read(h, from, dead, eye, range, now);
            }
            for (int i = hulls.Count; i < met; i++) marks[i] = default;
            met = hulls.Count; tick = GameTimer.Instance.TimeCache;
        }

        /// <summary>
        /// HullWatch puts its last hull where one has gone, and adds new ones behind all others. So a mark is found further back, or the hull is new
        /// and so are all that follow. Old damage is not played again.
        /// </summary>
        private void Meet(int i, HullWatch.Hull h, float now)
        {
            for (int k = i + 1; k < met; k++) if (ReferenceEquals(marks[k].Of, h.Of)) { (marks[i], marks[k]) = (marks[k], marks[i]); return; }
            marks[i] = new Mark { Of = h.Of, Count = h.All.Dead.Count, Born = now };
        }

        private void Read(HullWatch.Hull h, int from, int to, Vector3 eye, float range, float now)
        {
            var list = h.All.Dead.Blocks; h.Of.myTransform.GetPositionAndRotation(out var at, out var turn); bool client = Net.IsClient;
            float speed = h.Main.Destroyed ? 0f : h.Main.PartPhysicsRestricted.iVelocities.VelocityVector.magnitude;
            for (int k = from; k < to; k += 1 + (to - from) / MostRead)
            {
                var b = list[k]; if (b is null || b.IsAlive || b.item is null || b.MainConstruct is null) continue;
                var p = at + turn * (Vector3)b.LocalPosition; float d = (p - eye).magnitude; if (!(d < range)) continue;
                // A block with an explosion of its own gets no loose piece. Others without one were undone, refitted or left with a larger group, unless the pool ran dry.
                int slot = Match(b.item, p, speed, now, out float stamp); bool bursts = slot < 0 && (int)b.item.ExtraSettings.ExplosionOnDeath != 0;
                if (slot < 0 && !bursts && !full || !client && !bursts && b.CurrentHealth > 0f) continue; // with health left it was only cut off. A client is not told
                var s = b.item.SizeInfo.Dimensions; d = Mathf.Max(d, 1f); Keep(new Dead { Block = b, Of = h.Of, Main = h.Main, Slot = slot, Stamp = stamp, Since = now, Worth = s.x * s.y * s.z / (d * d * d) });
            }
        }

        private void Keep(in Dead d)
        {
            if (Count < Waiting.Length) { Waiting[Count++] = d; return; }
            int least = 0; for (int i = 1; i < Count; i++) if (Waiting[i].Worth < Waiting[least].Worth) least = i;
            if (Waiting[least].Worth < d.Worth) Waiting[least] = d;
        }

        // ---- the game's piece ----

        /// <summary>
        /// The game's pieces switched on since the last look. It does that in the same call in which it lists the block as dead. Their start is read from
        /// a clock that moves only with the physics, while blocks also die between two steps: so the same time as at the last look can be new as well.
        /// </summary>
        private void List()
        {
            looseCount = 0; full = false; if (Item == null) return;
            if (pool == null && !Pooler.GetPoolOnlyIfExists<SingleBlockDamagePool>(out pool!)) return; // made by the game with the first damage; never ask it to make one
            var all = pool.PoolArray; if (all == null) return; int on = 0;
            if (seen.Length != all.Length) seen = new float[all.Length]; // once: the pool never grows
            for (int s = 0; s < all.Length; s++)
            {
                var o = all[s]; if (o is null || !o.IsActive) continue; on++; float stamp = StampOf(o); if (Started != null && (stamp < tick || stamp == seen[s]) || Held(s, stamp)) continue;
                seen[s] = stamp; if (looseCount == loose.Length) continue;
                loose[looseCount++] = new Loose { Slot = s, Item = Item.GetValue(o) as ItemDefinition, At = o.myTransform.position, Stamp = stamp };
            }
            full = on > 0 && on == all.Length;
        }

        /// <summary>Without that field every piece may be new, and only kind and place decide.</summary>
        private static float StampOf(SingleBlockDamage o) => Started?.GetValue(o) is GameTime t ? t.Last : float.MaxValue;
        private bool Held(int slot, float stamp) { for (int i = 0; i < Count; i++) if (Waiting[i].Slot == slot && Waiting[i].Stamp == stamp) return true; return false; }

        /// <summary>The nearest one of the same kind. It starts at the block's own place, stays behind when the craft moves and may have been thrown. Two of a kind may be swapped, which nobody can see.</summary>
        private int Match(ItemDefinition item, Vector3 at, float speed, float now, out float stamp)
        {
            int best = -1; float near = float.MaxValue; stamp = 0f;
            for (int i = 0; i < looseCount; i++)
            {
                ref var l = ref loose[i]; if (!ReferenceEquals(l.Item, item)) continue;
                float reach = 1.5f + (speed + 60f) * Mathf.Clamp(now - l.Stamp + 0.025f, 0f, 0.1f), d = (l.At - at).sqrMagnitude; if (d < near && d < reach * reach) { near = d; best = i; }
            }
            if (best < 0) return -1;
            stamp = loose[best].Stamp; loose[best].Item = null; return loose[best].Slot;
        }

        /// <summary>Ours are there: the game's piece of this one goes back to its pool, if it is still the same.</summary>
        public void Take(int index)
        {
            ref var d = ref Waiting[index]; var all = d.Slot < 0 || pool == null ? null : pool.PoolArray; if (all == null || d.Slot >= all.Length) return;
            var o = all[d.Slot]; if (!(o is null) && o.IsActive && StampOf(o) == d.Stamp && ReferenceEquals(Item!.GetValue(o), d.Block.item)) { o.Deactivate(); seen[d.Slot] = -1f; } // the game may use the slot again at once
        }

        // ---- what killed it ----

        /// <summary>A blast wins over fire, fire over laser, and what is left was struck. Blocks that were repaired, or whose craft is gone, are dropped.</summary>
        public void Settle(Gusts gusts)
        {
            float now = Time.time; bool client = Net.IsClient;
            for (int i = Count - 1; i >= 0; i--)
            {
                ref var d = ref Waiting[i]; var b = d.Block; float age = now - d.Since;
                if (age > GiveUp || b.IsAlive || b.MainConstruct is null || d.Of.Destroyed || d.Of.myTransform == null) { Drop(i); continue; }
                if (d.Known) continue;
                bool blown = Reached(gusts, d), bursts = d.Slot < 0 && (int)b.item.ExtraSettings.ExplosionOnDeath != 0;
                if (bursts && !blown || client && age <= 0f) continue; // no blast: it was an undo. A client hears of a group that came loose just after its blocks
                if ((client || bursts) && InGroup(b)) { Drop(i); continue; }
                if (blown) d.Fate = Fate.Blown;
                else if (!client && b.FireDamageFraction >= Burnt) d.Fate = b.LastFireIteration != int.MinValue ? Fate.Burned : Fate.Cut; // lasers raise the same number
                else if (client && Aflame(d, now)) d.Fate = Fate.Burned;
                else if (age < (client ? 0.1f : 0.045f)) continue; // the blast may come after its dead
                else d.Fate = Fate.Struck;
                d.Known = true;
            }
        }

        private static bool Reached(Gusts gusts, in Dead d)
        {
            if (gusts.Count == 0) return false; var box = BoxOf(d.Block, d.Of, out var size, out _);
            for (int i = 0; i < gusts.Count; i++)
            {
                ref var g = ref gusts.List[i]; if (!(g.Age < Young)) continue; var l = box.Into(g.At - box.At); float r = g.Size + 1f;
                float x = Mathf.Max(Mathf.Abs(l.X) - size.X * 0.5f, 0f), y = Mathf.Max(Mathf.Abs(l.Y) - size.Y * 0.5f, 0f), z = Mathf.Max(Mathf.Abs(l.Z) - size.Z * 0.5f, 0f); if (x * x + y * y + z * z < r * r) return true;
            }
            return false;
        }

        /// <summary>It fell off with a larger group, which the game shows as Debris.</summary>
        private bool InGroup(Block b)
        {
            if (groups == null && !Pooler.GetPoolOnlyIfExists<DebrisPool>(out groups!)) return false;
            var all = groups.PoolArray; if (all == null) return false; var at = b.LocalPosition;
            foreach (var o in all)
            {
                if (o is null || !o.IsActive) continue; var parts = o.DamageObjects.Them; if (parts.Count == 0 || parts[0] is null || !(parts[0].ActivationTime.Since < 1f)) continue;
                for (int i = 0; i < parts.Count; i++) { var p = parts[i]; if (p is null || !ReferenceEquals(p.item, b.item)) continue; var q = p.BlockLocalPosition; if (q.x == at.x && q.y == at.y && q.z == at.z) return true; }
            }
            return false;
        }

        /// <summary>One of its cells had a flame a moment ago. For a client only, which knows nothing else of fire. On the host a worker thread writes these lists.</summary>
        private static bool Aflame(in Dead d, float now)
        {
            var all = DistributedFireManager.Instance; if (all is null || Times == null || !(Parents?.GetValue(all) is List<FireParent> list)) return false; var craft = d.Of.myTransform; var cells = d.Block.LocalPositions; if (cells == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is null || list[i].Transform != craft || !(Times.GetValue(list[i]) is Dictionary<int, float> times)) continue;
                for (int c = 0; c < cells.Length; c++) if (times.TryGetValue(cells[c].ToInt(), out float at) && now - at < Afterglow) return true;
            }
            return false;
        }

        // ---- for the director ----

        /// <summary>The largest on the screen of those whose fate is known, or -1.</summary>
        public int Next() { int best = -1; for (int i = 0; i < Count; i++) if (Waiting[i].Known && (best < 0 || Waiting[i].Worth > Waiting[best].Worth)) best = i; return best; }

        /// <summary>Done with, whether it was broken or not.</summary>
        public void Drop(int index) { Waiting[index] = Waiting[--Count]; Waiting[Count] = default; }

        /// <summary>Its box now, from the transform of its craft: a dead block keeps its place in the grid. inCraft: middle of the box in the axes of the craft.</summary>
        public static Pose BoxOf(Block b, AllConstruct of, out V3 size, out V3 inCraft)
        {
            var s = b.item.SizeInfo; var d = s.Dimensions; size = new V3(d.x, d.y, d.z); var middle = (Vector3)b.LocalPosition + b.LocalRotation * s.LocalCenter; inCraft = BlastTracker.V(middle);
            of.myTransform.GetPositionAndRotation(out var at, out var turn); return PoseOf(at + turn * middle, turn * b.LocalRotation);
        }

        public static Pose PoseOf(Vector3 at, Quaternion turn) => new Pose { At = BlastTracker.V(at), Right = BlastTracker.V(turn * Vector3.right), Up = BlastTracker.V(turn * Vector3.up), Ahead = BlastTracker.V(turn * Vector3.forward) };

        public void Clear() { Array.Clear(Waiting, 0, Count); Array.Clear(marks, 0, met); Array.Clear(loose, 0, loose.Length); Count = met = looseCount = 0; pool = null; groups = null; }
    }
}
