using System;
using System.Threading;

namespace FtdExplosionRealism.Core
{
    /// <summary>
    /// A few threads that share one job of the main thread, which works too and waits until all of it is done. So nothing of the game changes
    /// meanwhile. Makes no memory after the constructor. A helper that wakes up late finds nothing left to do, and nobody waits for it.
    /// </summary>
    public sealed class Crew : IDisposable
    {
        private readonly Thread[] threads; private readonly SemaphoreSlim call = new SemaphoreSlim(0);
        private Action<int>? job; private int parts, done; private long ticket; // number of the job in the upper half, its next part in the lower
        private Exception? fault; private volatile bool end; private const long Closed = int.MaxValue;

        public Crew(int helpers)
        {
            threads = new Thread[Math.Max(helpers, 0)]; ticket = Closed;
            for (int i = 0; i < threads.Length; i++) { threads[i] = new Thread(Wait) { IsBackground = true, Name = "ftd-explosion-realism " + (i + 1) }; threads[i].Start(); }
        }

        /// <summary>As many helpers as leave room for the game, which has threads of its own.</summary>
        public static int Helpers => Math.Min(Math.Max(Environment.ProcessorCount / 2 - 1, 0), 3);

        /// <summary>Calls job with 0 to parts - 1, in any order and at the same time. One caller at a time.</summary>
        public void Run(Action<int> job, int parts)
        {
            if (threads.Length == 0 || parts < 2 || end) { for (int i = 0; i < parts; i++) job(i); return; }
            long number = (Interlocked.Read(ref ticket) >> 32) + 1 & 0x3fffffff; // the last job is closed, so nobody holds a part of it
            this.job = job; this.parts = parts; fault = null; Volatile.Write(ref done, 0); Interlocked.Exchange(ref ticket, number << 32);
            int idle = Math.Min(threads.Length, parts - 1) - call.CurrentCount; if (idle > 0) call.Release(idle);
            Work(); for (int i = 0; Volatile.Read(ref done) < parts; i++) if (i < 200) Thread.SpinWait(20); else Thread.Yield(); // SpinWait.SpinOnce would go to sleep for a whole millisecond or more
            Interlocked.Exchange(ref ticket, number << 32 | Closed); this.job = null; if (fault != null) throw new InvalidOperationException("a part of the work failed", fault);
        }

        private void Work()
        {
            while (true)
            {
                long t = Interlocked.Read(ref ticket); int part = (int)(t & 0x7fffffff); if (part == Closed) return; var what = job; int all = parts; if (part >= all) return;
                if (Interlocked.CompareExchange(ref ticket, t + 1, t) != t) continue; // someone else took it, or it is another job by now
                try { what!(part); } catch (Exception e) { Interlocked.CompareExchange(ref fault, e, null); }
                Interlocked.Increment(ref done);
            }
        }

        private void Wait() { while (true) { call.Wait(); if (end) return; Work(); } }

        public void Dispose() { if (end) return; end = true; if (threads.Length > 0) call.Release(threads.Length); }
    }
}
