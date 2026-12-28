using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Portal;

// Exercise the real UI queue without constructing any UI, transport, hooks or clipboard.
// Build with /main:QueueTests alongside the application sources.
internal static class QueueTests
{
    static int checks;
    static void Check(bool okay, string name)
    { if (!okay) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static TaskCompletionSource<bool> Signal()
    { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
    static async Task Bounded(Task task)
    {
        if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException("Queue test stalled");
        await task;
    }
    static byte[] Packet(byte id) { return new byte[] { id }; }
    static byte[] Move(Guid session, int dx, int dy)
    {
        byte[] bytes = new byte[26]; bytes[0] = 0x20; bytes[1] = 4;
        Buffer.BlockCopy(session.ToByteArray(), 0, bytes, 2, 16);
        Buffer.BlockCopy(BitConverter.GetBytes(dx), 0, bytes, 18, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(dy), 0, bytes, 22, 4);
        return bytes;
    }
    static bool Same(byte[] left, byte[] right)
    {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; ++i) if (left[i] != right[i]) return false;
        return true;
    }
    sealed class Stalled : IDisposable
    {
        internal readonly TaskCompletionSource<bool> Entered = Signal(), Resume = Signal();
        internal readonly List<byte[]> Sent = new List<byte[]>();
        internal readonly SendQueue Queue;
        internal Task Active;
        internal bool FailSecond;
        internal Stalled()
        {
            Queue = new SendQueue(async delegate(byte[] bytes) {
                Sent.Add(bytes);
                if (Sent.Count == 1) { Entered.TrySetResult(true); await Resume.Task; }
                else if (Sent.Count == 2 && FailSecond) throw new InvalidOperationException("synthetic send failure");
            });
        }
        internal async Task Start(byte[] packet)
        { Active = Queue.Enqueue(packet, true); await Bounded(Entered.Task); }
        internal async Task Finish(IEnumerable<Task> tasks)
        { Resume.TrySetResult(true); await Bounded(Active); await Bounded(Task.WhenAll(tasks)); }
        public void Dispose() { Queue.Dispose(); Resume.TrySetResult(true); }
    }

    static async Task SlowTransportPreservesMotion()
    {
        var id = Guid.NewGuid();
        using (var stalled = new Stalled())
        {
            await stalled.Start(Move(id, 7, 9));
            var tasks = new List<Task>(); byte[] first = Move(id, 2, 3);
            tasks.Add(stalled.Queue.Enqueue(first, true));
            for (int i = 1; i < 167; ++i) tasks.Add(stalled.Queue.Enqueue(Move(id, 2, 3), true));
            Check(!tasks[0].IsCompleted && !tasks[166].IsCompleted, "queued moves wait for the actual transport");
            Check(Same(first, Move(id, 2, 3)) && Same(stalled.Sent[0], Move(id, 7, 9)),
                "caller and in-flight buffers remain immutable throughout a stall");
            await stalled.Finish(tasks);
            int dx = 0, dy = 0;
            for (int i = 1; i < stalled.Sent.Count; ++i)
            {
                int x = BitConverter.ToInt32(stalled.Sent[i], 18), y = BitConverter.ToInt32(stalled.Sent[i], 22);
                if (x > 16 || y > 24 || !Same(stalled.Sent[i], Move(id, x, y))) throw new Exception("unexpected merged data");
                dx += x; dy += y;
            }
            Check(stalled.Sent.Count == 22 && dx == 334 && dy == 501,
                "167 stalled move samples become 21 bounded frames with all displacement preserved");
        }
    }

    static async Task OrderingAndValidation()
    {
        var id = Guid.NewGuid(); var other = Guid.NewGuid();
        using (var stalled = new Stalled())
        {
            await stalled.Start(Packet(0));
            var tasks = new List<Task>(); var expected = new List<byte[]>();
            Action<byte[]> enqueue = delegate(byte[] p) { tasks.Add(stalled.Queue.Enqueue(p, true)); expected.Add((byte[])p.Clone()); };
            enqueue(Move(id, 1, 1)); enqueue(Move(id, -1, 2)); enqueue(Move(id, -1, -3));
            enqueue(Move(other, -2, -3)); enqueue(Move(id, -1, -2));
            foreach (byte op in new byte[] { 5, 6, 7, 3, 8, 11 })
            {
                byte[] barrier = Move(id, 1, 1); barrier[1] = op;
                enqueue(barrier); enqueue(Move(id, 1, 1));
            }
            foreach (byte[] frame in new[] { Move(Guid.Empty, 2, 2), Move(id, 100001, 1), Move(id, Int32.MinValue, 1),
                                            Move(id, 90000, 90000), Move(id, 12499, 12499), new byte[] { 0x20, 4 } })
            { enqueue(frame); enqueue(Move(id, 1, 1)); }
            byte[] otherType = Move(id, 2, 2); otherType[0] = 0x21;
            enqueue(otherType); enqueue(Move(id, 1, 1));
            byte[] low = Move(id, 5, 4);
            tasks.Add(stalled.Queue.Enqueue(low, false));
            enqueue(Move(id, 2, 3));
            tasks.Add(stalled.Queue.Enqueue(low, false));
            expected.Add(low); expected.Add(low);
            await stalled.Finish(tasks);
            Check(stalled.Sent.Count == expected.Count + 1,
                "reversal, session, malformed frame, range, normal-priority and non-move boundaries prevent merging");
            for (int i = 0; i < expected.Count; ++i)
                if (!Same(stalled.Sent[i + 1], expected[i])) throw new Exception("incorrect queue order or bytes at " + i);
            Check(true, "key, button, wheel and other packets preserve exact FIFO bytes and urgent priority");
        }
    }

    static async Task MovementCompletionAndCapacity()
    {
        var id = Guid.NewGuid();
        using (var stalled = new Stalled())
        {
            stalled.FailSecond = true; await stalled.Start(Packet(0));
            Task a = stalled.Queue.Enqueue(Move(id, 0, 3), true);
            Task b = stalled.Queue.Enqueue(Move(id, 2, 0), true);
            Task after = stalled.Queue.Enqueue(Packet(9), true);
            await stalled.Finish(new[] { after });
            Check(a.IsFaulted && b.IsFaulted && a.Exception.InnerException is InvalidOperationException &&
                b.Exception.InnerException is InvalidOperationException && stalled.Sent.Count == 3 &&
                Same(stalled.Sent[1], Move(id, 2, 3)), "coalesced callers share the actual fault and later packets still progress");
        }
        using (var stalled = new Stalled())
        {
            await stalled.Start(Packet(0));
            var queued = new List<Task>();
            for (int i = 0; i < 1023; ++i) queued.Add(stalled.Queue.Enqueue(Packet(8), false));
            Task a = stalled.Queue.Enqueue(Move(id, 1, 0), true);
            Task b = stalled.Queue.Enqueue(Move(id, 2, 0), true);
            Task rejected = stalled.Queue.Enqueue(Packet(9), true);
            Check(!a.IsCompleted && !b.IsCompleted && rejected.IsFaulted && rejected.Exception != null,
                "an existing tail can merge at capacity but no additional queue entry is accepted");
            stalled.Queue.Dispose();
            Check(a.IsCanceled && b.IsCanceled && queued.TrueForAll(delegate(Task t) { return t.IsCanceled; }) &&
                !stalled.Active.IsCompleted, "dispose cancels the whole pending batch only");
            stalled.Resume.TrySetResult(true); await Bounded(stalled.Active);
            Check(stalled.Sent.Count == 1, "disposed movement never leaks into the old transport");
        }
    }

    static async Task DisposeDropsOldQueuedItems()
    {
        var entered = Signal(); var release = Signal(); var order = new List<byte>();
        using (var queue = new SendQueue(async delegate(byte[] bytes) {
            lock (order) order.Add(bytes[0]);
            if (bytes[0] == 1) { entered.TrySetResult(true); await release.Task; }
        }))
        {
            Task active = queue.Enqueue(Packet(1), false);
            await Bounded(entered.Task);
            Task oldNormal = queue.Enqueue(Packet(2), false);
            Task oldUrgent = queue.Enqueue(Packet(3), true);
            queue.Dispose();
            Check(oldNormal.IsCanceled && oldUrgent.IsCanceled, "dispose cancels queued normal and urgent messages");
            Check(!active.IsCompleted, "dispose does not falsely complete the active transport operation");
            release.TrySetResult(true);
            await Bounded(active);
            lock (order) Check(order.Count == 1 && order[0] == 1, "disposed queue never sends old pending messages");
            queue.Dispose();
            Check(true, "repeated disposal is safe");
        }
    }

    static async Task FreshConnectionQueueIsIsolated()
    {
        var entered = Signal(); var release = Signal(); int oldSends = 0, freshSends = 0;
        using (var queue = new SendQueue(async delegate(byte[] bytes) {
            oldSends++;
            if (bytes[0] == 1) { entered.TrySetResult(true); await release.Task; throw new InvalidOperationException("synthetic stale session"); }
        }))
        {
            Task oldActive = queue.Enqueue(Packet(1), false); await Bounded(entered.Task);
            Task stale = queue.Enqueue(Packet(2), false); queue.Dispose();
            using (var freshQueue = new SendQueue(delegate(byte[] bytes) { freshSends++; return Task.FromResult(true); }))
            {
                await Bounded(freshQueue.Enqueue(Packet(3), true));
                Check(!oldActive.IsCompleted && freshSends == 1, "fresh connection queue progresses independently of old in-flight operation");
                release.TrySetResult(true);
                bool rejected = false;
                try { await Bounded(oldActive); } catch (InvalidOperationException) { rejected = true; }
                await Bounded(freshQueue.Enqueue(Packet(4), false));
                Check(rejected && stale.IsCanceled && oldSends == 1 && freshSends == 2, "old session failure cannot send queued stale data or poison replacement queue");
            }
        }
    }

    static async Task DisposeClosesQueue()
    {
        var entered = Signal(); var release = Signal();
        var queue = new SendQueue(async delegate(byte[] bytes) { entered.TrySetResult(true); await release.Task; });
        Task active = queue.Enqueue(Packet(1), false); await Bounded(entered.Task);
        Task waiting = queue.Enqueue(Packet(2), true); queue.Dispose();
        Check(waiting.IsCanceled, "dispose cancels waiting message");
        Task rejected = queue.Enqueue(Packet(3), false);
        Check(rejected.IsFaulted, "disposed queue rejects new messages");
        // Observe the fault so the harness does not leave an unobserved exception.
        try { await rejected; } catch { }
        release.TrySetResult(true); await Bounded(active);
        queue.Dispose();
        Task stillRejected = queue.Enqueue(Packet(4), true);
        Check(stillRejected.IsFaulted, "repeated disposal keeps queue closed");
        try { await stillRejected; } catch { }
    }

    static async Task Run()
    {
        await DisposeDropsOldQueuedItems();
        await FreshConnectionQueueIsIsolated();
        await DisposeClosesQueue();
        await SlowTransportPreservesMotion();
        await OrderingAndValidation();
        await MovementCompletionAndCapacity();
        Console.WriteLine("Queue tests completed: " + checks + " checks. No UI, network, clipboard or input hooks used.");
    }
    static int Main()
    { try { Run().GetAwaiter().GetResult(); return 0; } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; } }
}
