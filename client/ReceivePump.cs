using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    // One pump per authenticated connection. The UI callback still selects the
    // live desktop and checks its connection epoch before delivering each frame.
    internal sealed class ReceivePump : IDisposable
    {
        const int MaxFrames = 256, MaxBytes = 2 * 1024 * 1024, MaxBurst = 24;
        static readonly long Budget = (Stopwatch.Frequency * 6 + 999) / 1000;
        sealed class Frame
        {
            internal byte[] Bytes;
            internal long Arrived;
            internal int Samples = 1;
        }

        readonly object gate = new object();
        readonly Queue<Frame> pending = new Queue<Frame>();
        readonly Action<Action> post;
        readonly Action<byte[]> deliver;
        readonly Action failClosed, drain;
        Frame tailMove;
        int queuedBytes, peakWaitMs;
        long mergedMoves;
        bool active, closed;

        internal ReceivePump(Action<Action> post, Action<byte[]> deliver, Action failClosed)
        {
            if (post == null || deliver == null || failClosed == null) throw new ArgumentNullException();
            this.post = post; this.deliver = deliver; this.failClosed = failClosed;
            drain = Drain;
        }
        internal long MergedMoves { get { lock (gate) return mergedMoves; } }
        internal int PendingCount { get { lock (gate) return pending.Count; } }
        internal int PeakWaitMs { get { lock (gate) return peakWaitMs; } }

        // Use the oldest constituent's original arrival time. After a long UI
        // stall, Windows can dispatch posted callbacks before the watchdog timer.
        bool Stale()
        {
            if (pending.Count == 0) return false;
            long age = Stopwatch.GetTimestamp() - pending.Peek().Arrived;
            int ms = (int)Math.Min(Int32.MaxValue, age * 1000d / Stopwatch.Frequency);
            if (ms > peakWaitMs) peakWaitMs = ms;
            return age >= Stopwatch.Frequency;
        }

        internal void Enqueue(byte[] packet)
        {
            bool schedule = false, failed = false;
            lock (gate)
            {
                if (closed) return;
                if (packet == null || packet.Length == 0 || Stale()) failed = CloseLocked();
                else
                {
                    bool move = SendQueue.IsSmallMove(packet);
                    if (move && tailMove != null && SendQueue.TryMergeMove(tailMove.Bytes, ref tailMove.Samples, packet))
                    { ++mergedMoves; return; }
                    if (pending.Count >= MaxFrames || packet.Length > MaxBytes - queuedBytes) failed = CloseLocked();
                    else
                    {
                        Frame frame = new Frame { Arrived = Stopwatch.GetTimestamp(), Bytes = (byte[])packet.Clone() };
                        pending.Enqueue(frame);
                        queuedBytes += packet.Length;
                        tailMove = move ? frame : null;
                        if (!active) { active = true; schedule = true; }
                    }
                }
            }
            // Fail the entire session rather than losing a release or replaying
            // old input. The owner's existing disconnect path releases ownership.
            if (failed) failClosed();
            else if (schedule) Schedule();
        }
        void Schedule()
        {
            lock (gate) { if (closed) return; }
            try { post(drain); }
            catch (Exception) { Fail(); }
        }
        void Drain()
        {
            long started = Stopwatch.GetTimestamp();
            for (int n = 0; ; ++n)
            {
                Frame next = null;
                bool failed = false;
                lock (gate)
                {
                    if (closed) return;
                    if (pending.Count == 0) { active = false; return; }
                    if (Stale()) failed = CloseLocked();
                    else if (n < MaxBurst && (n == 0 || Stopwatch.GetTimestamp() - started < Budget))
                    {
                        next = pending.Dequeue();
                        queuedBytes -= next.Bytes.Length;
                        if (next == tailMove) tailMove = null;
                    }
                }
                if (failed) { failClosed(); return; }
                if (next == null)
                {
                    // BeginInvoke from a BeginInvoke callback can rejoin the
                    // same WinForms drain. Yield outside that drain only when
                    // backlogged. There is still exactly one outstanding wakeup.
                    Task.Delay(1).ContinueWith(delegate(Task _) { Schedule(); },
                        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                    return;
                }
                try { deliver(next.Bytes); }
                catch (Exception) { Fail(); return; }
            }
        }
        bool CloseLocked()
        {
            if (closed) return false;
            closed = true; pending.Clear(); queuedBytes = 0; tailMove = null;
            return true;
        }
        void Fail()
        {
            bool failed;
            lock (gate) failed = CloseLocked();
            if (failed) failClosed();
        }
        public void Dispose() { lock (gate) CloseLocked(); }
    }
}
