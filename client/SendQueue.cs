using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Portal
{
    internal sealed class SendQueue : IDisposable
    {
        // A stalled transport may collect several adjacent pointer samples. Bound
        // the number of callers sharing one completion and avoid introducing
        // saturation at the receiver's maximum 8x scale (100000 px per axis).
        const int MaxPending = 1024, MaxSamples = 8, MaxMergedAxis = 12499;
        sealed class Item
        {
            internal byte[] Bytes;
            internal int Samples = 1;
            internal readonly TaskCompletionSource<bool> Done =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        readonly Queue<Item> urgent = new Queue<Item>(), files = new Queue<Item>();
        readonly object gate = new object();
        readonly Func<byte[], Task> send;
        Item pendingMove;
        bool pumping, closed;

        public SendQueue(Func<byte[], Task> f) { send = f; }

        public Task Enqueue(byte[] b, bool high)
        {
            lock (gate)
            {
                bool move = !closed && high && IsSmallMove(b);
                if (move && pendingMove != null && TryMergeMove(pendingMove.Bytes, ref pendingMove.Samples, b))
                    return pendingMove.Done.Task;
                // Every other enqueue (even normal priority) breaks adjacency.
                pendingMove = null;
                Item item = new Item();
                if (closed || urgent.Count + files.Count >= MaxPending)
                {
                    item.Done.SetException(new IOException("连接已关闭或发送队列已满。"));
                    return item.Done.Task;
                }
                // Only our private, not-yet-dequeued copy may be updated.
                item.Bytes = move ? (byte[])b.Clone() : b;
                if (move) pendingMove = item;
                (high ? urgent : files).Enqueue(item);
                if (!pumping) { pumping = true; Task.Run((Func<Task>)Pump); }
                return item.Done.Task;
            }
        }

        internal static bool IsSmallMove(byte[] b)
        {
            if (b == null || b.Length != 26 || b[0] != 0x20 || b[1] != 4) return false;
            if (Math.Abs((long)BitConverter.ToInt32(b, 18)) > MaxMergedAxis ||
                Math.Abs((long)BitConverter.ToInt32(b, 22)) > MaxMergedAxis) return false;
            for (int i = 2; i < 18; ++i) if (b[i] != 0) return true;
            return false; // Empty session id.
        }
        // Both callers check IsSmallMove on each input before retaining or
        // appending. Only a private buffer still owned by the queue is mutable.
        internal static bool TryMergeMove(byte[] previous, ref int samples, byte[] next)
        {
            if (samples >= MaxSamples) return false;
            for (int i = 2; i < 18; ++i) if (previous[i] != next[i]) return false;
            int x = BitConverter.ToInt32(previous, 18), y = BitConverter.ToInt32(previous, 22);
            int dx = BitConverter.ToInt32(next, 18), dy = BitConverter.ToInt32(next, 22);
            if ((long)x * dx < 0 || (long)y * dy < 0) return false;
            if (Math.Abs(x + dx) > MaxMergedAxis || Math.Abs(y + dy) > MaxMergedAxis) return false;
            Buffer.BlockCopy(BitConverter.GetBytes(x + dx), 0, previous, 18, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(y + dy), 0, previous, 22, 4);
            ++samples;
            return true;
        }
        async Task Pump()
        {
            while (true)
            {
                Item item;
                lock (gate)
                {
                    if (urgent.Count == 0 && files.Count == 0) { pumping = false; return; }
                    item = urgent.Count > 0 ? urgent.Dequeue() : files.Dequeue();
                    if (item == pendingMove) pendingMove = null;
                }
                try { await send(item.Bytes).ConfigureAwait(false); item.Done.TrySetResult(true); }
                catch (Exception ex) { item.Done.TrySetException(ex); }
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                closed = true; pendingMove = null;
                while (urgent.Count > 0) urgent.Dequeue().Done.TrySetCanceled();
                while (files.Count > 0) files.Dequeue().Done.TrySetCanceled();
            }
        }
    }
}
