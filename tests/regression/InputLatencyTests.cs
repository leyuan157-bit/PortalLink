using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Portal;

// Hidden STA handle, simulated input/positions and a memory-only sender.
internal static class InputLatencyTests
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static int checks;
    static void Check(bool value, string label)
    { if (!value) throw new Exception(label); ++checks; Console.WriteLine("PASS " + label); }
    sealed class Parking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Park(Point point) { IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { IsParked = false; }
    }
    sealed class Fixture : IDisposable
    {
        internal readonly List<byte[]> Sent = new List<byte[]>();
        internal readonly Control Ui = new Control();
        internal readonly InputBridge Bridge;
        internal bool Fail;
        internal Fixture(bool guarded = false)
        {
            Action<byte[]> send = delegate(byte[] packet) { if (Fail) throw new Exception("synthetic"); Sent.Add(packet); };
            Bridge = guarded ? new InputBridge(Ui, send, new Parking(), delegate { return 96; }, delegate { return true; }) : new InputBridge(Ui, send, new Parking());
            Bridge.KeyboardMouseEnabled = true; Bridge.PeerReady = true;
        }
        internal object Get(string name) { return typeof(InputBridge).GetField(name, Private).GetValue(Bridge); }
        internal void Set(string name, object value) { typeof(InputBridge).GetField(name, Private).SetValue(Bridge, value); }
        internal void Call(string name, params object[] args) { typeof(InputBridge).GetMethod(name, Private).Invoke(Bridge, args); }
        internal void Arm()
        {
            Set("_testPosition", new Point(1919, 376)); Set("_edgeArmed", true); Call("PostEdgeCheck");
        }
        internal void Start()
        {
            Set("_cooldown", false); Set("_testPosition", new Point(1919,376)); Call("StartOutgoing", new Point(1919,376));
            Guid session = (Guid)Get("_session");
            var accept = new byte[18]; accept[0] = 32; accept[1] = 2;
            Buffer.BlockCopy(session.ToByteArray(), 0, accept, 2, 16); Bridge.Receive(accept);
        }
        internal void Move(int x, int y)
        { Point a = (Point)Get("_anchor"); Call("CaptureMovement", new Point(a.X + x, a.Y + y)); }
        internal int Count(byte op) { return Sent.FindAll(delegate(byte[] p) { return p[1] == op; }).Count; }
        internal int Sum(int offset)
        { int total = 0; foreach(byte[] packet in Sent) if (packet[1] == 4) total += BitConverter.ToInt32(packet, offset); return total; }
        internal void Hold() { Set("_lastMoveSent", Stopwatch.GetTimestamp() + Stopwatch.Frequency); }
        internal void Expire() { Set("_lastMoveSent", Stopwatch.GetTimestamp() - Stopwatch.Frequency); }
        internal void Tail() { Call("MotionTailTick", null, EventArgs.Empty); }
        internal bool TimerOn { get { return ((Timer)Get("_motionTail")).Enabled; } }
        public void Dispose() { Bridge.Dispose(); Ui.Dispose(); }
    }
    static void Movement()
    {
        using (Fixture f = new Fixture())
        {
            f.Start(); f.Move(2, 1);
            Check(f.Count(4) == 1 && f.Sum(18) == 2 && !f.TimerOn, "first move does not wait for the 20ms watchdog");
            f.Hold();
            for (int i = 0; i < 30; ++i) f.Move(i % 2 == 0 ? 1 : -2, 3);
            Check(f.Count(4) == 1 && f.TimerOn, "high rate movement coalesces while the cap is active");
            f.Tail(); Check(f.Count(4) == 1 && f.TimerOn, "early tail cannot exceed motion cadence");
            f.Expire(); f.Move(4, -7);
            Check(f.Count(4) == 2 && f.Sum(18) == -9 && f.Sum(22) == 84, "next physical sample flushes the accumulated 2D distance");
            f.Tail(); Check(f.Count(4) == 2 && !f.TimerOn, "empty tail sleeps without duplicate delivery");
            f.Hold(); f.Move(1, 0); f.Expire(); f.Tail();
            Check(f.Count(4) == 3 && f.Sum(18) == -8 && !f.TimerOn, "a final short movement flushes without another sample");
            f.Hold(); f.Move(3, 4); f.Move(-3,-4); f.Tail();
            Check(f.Count(4) == 3 && !f.TimerOn, "zero net remainder cannot create an extra move");
            f.Hold(); f.Move(12, 1); f.Call("FlushMove"); f.Tail();
            Check(f.Count(4) == 4 && f.Sum(18) == 4 && !f.TimerOn, "forced ordering barrier overrides cap and consumes tail exactly once");
        }
        using (Fixture f = new Fixture(true))
        {
            f.Start(); f.Move(3, 1);
            Check(f.Get("_motionTail") == null && f.Count(4) == 0, "guarded worker keeps original cadence");
            f.Call("Tick", null, EventArgs.Empty); Check(f.Count(4) == 1, "guarded worker flushes via original tick");
        }
        using (Fixture f = new Fixture())
        {
            f.Start(); f.Set("_anchorCommitted", false); f.Move(2, 0);
            Check(f.Count(4) == 0 && !f.TimerOn, "uncommitted anchor never publishes movement");
            f.Set("_anchorCommitted", true); f.Move(5, 0);
            Check(f.Count(4) == 1 && f.Sum(18) == 7, "first committed sample preserves preceding accepted motion");
            f.Fail = true; f.Expire(); f.Move(5, 1);
            Check(!(bool)f.Get("_outgoing") && !f.TimerOn && f.Bridge.LastHandoffExit.StartsWith("TransportSendFailed"), "enqueue failure still restores control");
        }
    }
    static void Edge()
    {
        using (Fixture f = new Fixture())
        {
            f.Arm(); f.Arm(); f.Arm();
            Check(f.Count(1) == 0 && (bool)f.Get("_edgeCheckPosted"), "edge does not warp or send Begin from hook");
            Application.DoEvents();
            Check(f.Count(1) == 1 && (bool)f.Get("_pending"), "queued edge check begins only once on UI thread");
        }
        for (int path = 0; path < 8; path++) using (Fixture f = new Fixture())
        {
            f.Arm();
            switch(path)
            {
                case 0: f.Set("_testPosition", new Point(75,152)); break;
                case 1: f.Call("NoteLocalButtonActivity", 0x201, Environment.TickCount); break;
                case 2: f.Bridge.PeerReady = false; break;
                case 3: f.Bridge.KeyboardMouseEnabled = false; break;
                case 4: f.Bridge.ReleaseControl(); f.Set("_edgeArmed",true); f.Set("_cooldown",true); f.Set("_cooldownStarted",Environment.TickCount); break;
                case 5: f.Set("_lastTimerTick", unchecked(Environment.TickCount - 1100)); break;
                case 6: ((HashSet<int>)f.Get("_physicalKeys")).Add(65); break;
                case 7: f.Bridge.Dispose(); break;
            }
            Application.DoEvents();
            Check(f.Count(1) == 0 && !(bool)f.Get("_pending"), "queued edge revalidates movement, drag, ownership or lifetime " + path);
        }
        using(Fixture f = new Fixture())
        {
            f.Arm(); f.Bridge.PeerReady = false; f.Bridge.PeerReady = true; f.Arm(); Application.DoEvents();
            Check(f.Count(1) == 1 && !(bool)f.Get("_edgeCheckPosted"), "old edge callback cannot consume new connection edge");
        }
    }
    static void Teardown()
    {
        for(int path=0;path<6;path++) using(Fixture f = new Fixture())
        {
            f.Start(); f.Hold(); f.Move(4,2);
            Check(f.TimerOn, "tail armed before cancellation " + path);
            if (path == 0) f.Bridge.ReleaseControl(InputExitReason.Emergency);
            if (path == 1) f.Bridge.PeerReady=false;
            if (path == 2) f.Bridge.KeyboardMouseEnabled=false;
            if (path == 3) f.Bridge.PeerSide="left";
            if (path == 4) { f.Set("_lastContact", unchecked(Environment.TickCount - 2200)); f.Expire(); f.Tail(); f.Call("Tick",null,EventArgs.Empty); }
            if (path == 5) { f.Set("_lastTimerTick", unchecked(Environment.TickCount - 1100)); f.Expire(); f.Tail(); f.Call("Tick",null,EventArgs.Empty); }
            f.Tail();
            Check(!f.TimerOn && f.Count(4)==0 && (Guid)f.Get("_session") == Guid.Empty, "no stale move after release, disconnect or timeout " + path);
            if(path==0)
            {
                f.Start(); f.Move(1,0); f.Tail();
                Check(f.Count(4)==1 && f.Sum(18)==1, "re-entered session sends first move immediately with no old remainder");
            }
        }
    }
    [STAThread] static int Main()
    {
        try { Movement(); Edge(); Teardown(); Console.WriteLine("InputLatencyTests: " + checks + " PASS. No keyboard/mouse hooks, real input or network."); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
