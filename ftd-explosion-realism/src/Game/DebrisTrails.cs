using BrilliantSkies.Core.Pooling;
using BrilliantSkies.Ftd.Game.Pools;
using FtdExplosionRealism.Core;
using FtdExplosionRealism.Gpu;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>
    /// The game throws real pieces of a hull about. Those that start near one of our blasts leave smoke behind. The pieces are
    /// only looked at, never touched, and only while a blast on a craft is fresh or pieces are being followed.
    /// </summary>
    internal sealed class DebrisTrails
    {
        private struct Piece { public int Slot; public Vector3 At, Speed; public float Age, Still; }
        private const int Most = 32, Slots = 400, Chunks = 200; private const float Lasts = 4f, Slowest = 4f; // slots of both pools: single blocks, then chunks from number 200
        private readonly Piece[] pieces = new Piece[Most]; private readonly bool[] seen = new bool[Slots]; private int count; private bool watching; private float nextPool;
        private SingleBlockDamagePool? blocks; private DebrisPool? chunks;

        public void Step(Stage stage, BlastTracker blasts, Surroundings around, float seconds)
        {
            bool recent = blasts.AnyRecent; if (!recent && count == 0) { watching = false; return; }
            if (seconds <= 0f) return;
            if (Time.unscaledTime >= nextPool) { nextPool = Time.unscaledTime + 0.5f; if (blocks == null) Pooler.GetPoolOnlyIfExists<SingleBlockDamagePool>(out blocks!); if (chunks == null) Pooler.GetPoolOnlyIfExists<DebrisPool>(out chunks!); } // made by the game with the first damage; never ask it to make one
            if (recent)
            {
                if (!watching) System.Array.Clear(seen, 0, Slots); watching = true;
                for (int i = 0; i < Slots; i++) { bool on = Find(i, out var at); if (on && !seen[i] && count < Most && !Followed(i) && blasts.Recent(at)) pieces[count++] = new Piece { Slot = i, At = at }; seen[i] = on; }
            }
            for (int i = count - 1; i >= 0; i--)
            {
                ref var p = ref pieces[i]; bool on = Find(p.Slot, out var at); var moved = at - p.At; p.Age += seconds;
                // A full pool takes back its oldest piece and starts it again somewhere else, without ever switching it off.
                if (!on || p.Age > Lasts || moved.magnitude > 5f + p.Speed.magnitude * seconds * 3f || around.OverSea(at) < 0f) { seen[p.Slot] &= on && p.Age > Lasts; pieces[i] = pieces[--count]; continue; }
                p.At = at; p.Speed = Vector3.Lerp(p.Speed, moved / seconds, p.Age <= seconds * 2f ? 1f : 0.3f); // it moves in physics steps, so single frames jump
                p.Still = p.Speed.sqrMagnitude < Slowest * Slowest ? p.Still + seconds : 0f; if (p.Still > 0.3f) { pieces[i] = pieces[--count]; continue; } // lies on a deck
                if (p.Age > seconds) stage.Trail(BlastTracker.V(at), BlastTracker.V(p.Speed), p.Slot < Chunks ? 1f : 2.5f, Mathf.Exp(-p.Age * 0.9f));
            }
        }

        private bool Followed(int slot) { for (int i = 0; i < count; i++) if (pieces[i].Slot == slot) return true; return false; }

        private bool Find(int slot, out Vector3 at)
        {
            at = default;
            if (slot < Chunks) { var all = blocks == null ? null : blocks.PoolArray; if (all == null || slot >= all.Length) return false; var o = all[slot]; if (o is null || !o.IsActive || o.myTransform == null) return false; at = o.myTransform.position; return true; }
            else { var all = chunks == null ? null : chunks.PoolArray; slot -= Chunks; if (all == null || slot >= all.Length) return false; var o = all[slot]; if (o is null || !o.IsActive || o.myTransform == null) return false; at = o.myTransform.position; return true; }
        }

        public void Shift(Vector3 by) { for (int i = 0; i < count; i++) pieces[i].At += by; }
        public void Clear() { count = 0; watching = false; }
    }
}
