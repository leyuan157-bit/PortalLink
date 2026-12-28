using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using Portal;

// In-memory frames and a deliberately stalled fake UI. No hooks, windows,
// desktop changes, network, clipboard access or actual input.
internal static class ReceivePumpTests
{
    static int checks;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        ++checks; Console.WriteLine("PASS " + name);
    }
    static byte[] Move(Guid id, int x, int y)
    {
        byte[] data = new byte[26]; data[0] = 0x20; data[1] = 4;
        Buffer.BlockCopy(id.ToByteArray(),0,data,2,16);
        Buffer.BlockCopy(BitConverter.GetBytes(x),0,data,18,4);
        Buffer.BlockCopy(BitConverter.GetBytes(y),0,data,22,4);
        return data;
    }
    static bool HoldsGate(ReceivePump pump)
    {
        object gate = typeof(ReceivePump).GetField("gate",BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pump);
        return Monitor.IsEntered(gate);
    }
    sealed class Fixture : IDisposable
    {
        internal int Posts, Failures;
        internal bool Locked;
        internal readonly ConcurrentQueue<Action> Callbacks = new ConcurrentQueue<Action>();
        internal readonly List<byte[]> Frames = new List<byte[]>();
        internal readonly ReceivePump Pump;
        internal Fixture()
        {
            Pump = new ReceivePump(delegate(Action action) {
                Locked |= HoldsGate(Pump); Interlocked.Increment(ref Posts); Callbacks.Enqueue(action);
            }, delegate(byte[] frame) {
                Locked |= HoldsGate(Pump); Frames.Add(frame);
            }, delegate {
                Locked |= HoldsGate(Pump); Interlocked.Increment(ref Failures);
            });
        }
        internal void Step()
        {
            Stopwatch timer = Stopwatch.StartNew();
            Action action;
            while (!Callbacks.TryDequeue(out action))
            {
                if (timer.ElapsedMilliseconds > 2000) throw new TimeoutException("No pending UI action");
                Thread.Sleep(1);
            }
            action();
        }
        internal void Flush()
        {
            do { Step(); } while (Pump.PendingCount != 0);
        }
        public void Dispose() { Pump.Dispose(); }
    }
    static void FirstAndBacklog()
    {
        Guid id = Guid.NewGuid();
        using (Fixture f = new Fixture())
        {
            byte[] first = Move(id,1,2);
            f.Pump.Enqueue(first);
            Check(f.Posts == 1 && f.Callbacks.Count == 1, "first frame posts immediately");
            f.Step();
            Check(f.Pump.PendingCount == 0 && f.Frames.Count == 1, "idle UI delivers immediately");
            for (int i=0; i<167; ++i) f.Pump.Enqueue(first);
            Check(f.Pump.PendingCount == 21 && f.Pump.MergedMoves == 146 && f.Callbacks.Count == 1, "stalled UI coalesces 167 moves with a single scheduled callback");
            Check(BitConverter.ToInt32(first,18) == 1, "source buffer remains immutable");
            first[0] = 0;
            f.Flush();
            int x = 0, y = 0;
            foreach (byte[] packet in f.Frames)
            {
                if (packet[0] != 0x20 || BitConverter.ToInt32(packet,18) > 8) throw new Exception("frame corrupted");
                x += BitConverter.ToInt32(packet,18); y += BitConverter.ToInt32(packet,22);
            }
            Check(f.Frames.Count == 22 && x == 168 && y == 336, "all displacement retained, independent of caller reuse");
            Check(!f.Locked && f.Failures == 0, "callbacks always run outside the monitor");
        }
    }
    static void Boundaries()
    {
        Guid id = Guid.NewGuid(), other = Guid.NewGuid();
        using (Fixture f = new Fixture())
        {
            List<string> expected = new List<string>();
            Action<byte[]> add = delegate(byte[] b) { expected.Add(Convert.ToBase64String(b)); f.Pump.Enqueue(b); };
            add(Move(id,1,2)); add(Move(id,-1,2)); add(Move(id,-1,-2)); add(Move(other,-1,-2));
            add(Move(Guid.Empty,1,2)); add(Move(id,12499,1)); add(Move(id,1,1));
            add(Move(id,Int32.MinValue,1)); add(Move(id,90000,1)); add(new byte[]{0x20,4});
            foreach (int code in new[]{1,2,3,5,6,7,8,9,10,11})
            {
                byte[] barrier = Move(id,1,2);
                barrier[1] = (byte)code; add(barrier); add(Move(id,1,2));
            }
            foreach (int code in new[]{0x21,0x22,0x23})
            {
                add(new byte[]{(byte)code,4}); add(Move(id,1,2));
            }
            Check(f.Pump.MergedMoves == 0 && f.Callbacks.Count == 1, "session, reversal, range, invalid and every non-move type are barriers");
            f.Step();
            Check(f.Pump.PendingCount > 0 && f.Frames.Count <= 24, "bursts yield to the UI even with an always-ready consumer");
            f.Flush();
            Check(f.Failures == 0 && f.Frames.Count == expected.Count, "yielded pump drains remaining input");
            for (int i=0; i<expected.Count; ++i)
                if (expected[i] != Convert.ToBase64String(f.Frames[i])) throw new Exception("wrong order or data");
            Check(true,"keys, buttons, wheel, clipboard, lock and control events retain exact FIFO bytes");
        }
    }
    static void Failures()
    {
        using (Fixture f = new Fixture())
        {
            for (int i=0; i<256; ++i) f.Pump.Enqueue(new byte[]{0x20,7});
            Check(f.Pump.PendingCount == 256 && f.Failures == 0, "bounded frame capacity");
            f.Pump.Enqueue(new byte[]{0x20,7}); f.Pump.Enqueue(new byte[]{0x20,5});
            f.Step();
            Check(f.Failures == 1 && f.Pump.PendingCount == 0 && f.Frames.Count == 0 && !f.Locked,"overflow invalidates entire queue once, never replays partial input");
        }
        using (Fixture f = new Fixture())
        {
            byte[] blob = new byte[512*1024+1]; blob[0] = 0x22;
            for (int i=0; i<4; ++i) f.Pump.Enqueue(blob);
            Check(f.Failures == 1 && f.Pump.PendingCount == 0, "queued bytes are bounded independently of frame count");
        }
        using (Fixture f = new Fixture())
        {
            f.Pump.Enqueue(Move(Guid.NewGuid(),1,2)); f.Pump.Dispose();
            f.Step(); f.Pump.Enqueue(new byte[]{0x20,5});
            Check(f.Failures == 0 && f.Posts == 1 && f.Frames.Count == 0, "dispose drops old callbacks and prevents rearming");
        }
        int failed = 0;
        using (var p = new ReceivePump(delegate { throw new Exception("post"); },delegate {}, delegate { ++failed; }))
        { p.Enqueue(new byte[]{0x20,1}); p.Enqueue(new byte[]{0x20,7}); }
        Check(failed == 1, "failed UI dispatch invalidates connection once");
        using (var p = new ReceivePump(action=>action(),delegate { throw new Exception("deliver"); }, delegate { ++failed; }))
        { p.Enqueue(new byte[]{0x20,1}); p.Enqueue(new byte[]{0x20,7}); }
        Check(failed == 2, "failed delivery invalidates connection once");
    }
    static void Stale()
    {
        using (Fixture first = new Fixture())
        using (Fixture second = new Fixture())
        {
            Guid id = Guid.NewGuid();
            first.Pump.Enqueue(Move(id,1,1)); second.Pump.Enqueue(Move(id,1,1));
            Thread.Sleep(1050);
            first.Step();
            Check(first.Failures == 1 && first.Frames.Count == 0 && first.Pump.PeakWaitMs >= 1000, "expired callback fails closed before delivering stale input");
            second.Pump.Enqueue(Move(id,1,1)); second.Step();
            Check(second.Failures == 1 && second.Frames.Count == 0 && second.Pump.PeakWaitMs >= 1000, "a fresh movement cannot refresh stale pending input");
        }
    }
    static void Reentry()
    {
        Guid id = Guid.NewGuid();
        ReceivePump p = null;
        int depth = 0, max = 0, frames = 0, errors = 0;
        p = new ReceivePump(action=>action(),delegate(byte[] frame) {
            max = Math.Max(max,++depth); ++frames;
            if (frames == 1) p.Enqueue(Move(id,3,2));
            else p.Dispose();
            if (BitConverter.ToInt32(frame,18) != (frames == 1 ? 1 : 3)) ++errors;
            --depth;
        },delegate { ++errors; });
        using (p) p.Enqueue(Move(id,1,2));
        Check(max == 1 && frames == 2 && errors == 0, "reentrant enqueue and dispose do not recurse or mutate in-flight movement");
    }
    static int Main()
    {
        try
        {
            FirstAndBacklog(); Boundaries(); Failures(); Stale(); Reentry();
            Console.WriteLine("TOTAL PASS "+checks+"; simulated frames and UI only.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
