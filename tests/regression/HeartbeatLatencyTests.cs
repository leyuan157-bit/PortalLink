using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Portal;

// Hidden STA control and fake parking. No hooks, sockets, clipboard or real input.
internal static class HeartbeatLatencyTests
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    static int checks;
    static void Check(bool test, string label)
    {
        if (!test) throw new Exception(label);
        ++checks; Console.WriteLine("PASS " + label);
    }
    static byte[] Frame(Guid session, byte op, int size = 18)
    {
        byte[] b = new byte[size]; b[0] = 0x20; b[1] = op;
        Buffer.BlockCopy(session.ToByteArray(),0,b,2,16);
        return b;
    }
    sealed class Parking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Park(Point point) { IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { }
    }
    sealed class Fixture : IDisposable
    {
        internal readonly Control Ui = new Control();
        internal readonly InputBridge Bridge;
        internal readonly List<byte[]> Pings = new List<byte[]>();
        internal bool FailSend, Immediate;
        internal Fixture(bool guarded = false)
        {
            Action<byte[]> send = delegate(byte[] b) {
                if (b[1] != 8) return;
                if (FailSend) throw new InvalidOperationException();
                Pings.Add(b);
                if (Immediate) Reply();
            };
            Bridge = guarded ? new InputBridge(Ui,send,new Parking(),delegate { return 96; },delegate { return true; })
                : new InputBridge(Ui,send,new Parking());
            Bridge.KeyboardMouseEnabled = true;
            Bridge.PeerReady = true;
        }
        internal object Get(string name) { return typeof(InputBridge).GetField(name,Hidden).GetValue(Bridge); }
        internal void Set(string name,object value) { typeof(InputBridge).GetField(name,Hidden).SetValue(Bridge,value); }
        internal void Call(string name,params object[] args) { typeof(InputBridge).GetMethod(name,Hidden).Invoke(Bridge,args); }
        internal Guid Session { get { return (Guid)Get("_session"); } }
        internal Queue<long> Times { get { return (Queue<long>)Get("_pingTimes"); } }
        internal void Start()
        {
            Set("_cooldown",false);
            Point point = new Point(1919,240); Set("_testPosition",point);
            Call("StartOutgoing",point);
            Bridge.Receive(Frame(Session,2));
            if (!(bool)Get("_outgoing")) throw new Exception("fixture did not start");
        }
        internal void Tick(bool due)
        {
            int now = Environment.TickCount;
            Set("_lastPing",unchecked(now - (due ? 410 : 0)));
            Set("_lastTimerTick",now); Set("_lastContact",now);
            Call("Tick",null,EventArgs.Empty);
        }
        internal void Reply() { Bridge.Receive(Frame(Session,9)); }
        public void Dispose() { Bridge.Dispose(); Ui.Dispose(); }
    }
    static void Normal()
    {
        using (Fixture f = new Fixture())
        {
            Check(f.Bridge.LatencyLabel == "" && f.Pings.Count == 0, "idle has no sample or probe");
            f.Start(); f.Tick(false);
            Check(f.Pings.Count == 0 && f.Bridge.LatencyLabel == "", "first handoff leaves ping cadence unchanged");
            f.Reply();
            Check(f.Bridge.LatencyLabel == "", "unsolicited pong cannot create a value");
            f.Tick(true); f.Tick(false);
            Check(f.Pings.Count == 1 && Convert.ToBase64String(f.Pings[0]) == Convert.ToBase64String(Frame(f.Session,8)), "original 18-byte ping, no extra traffic");
            f.Bridge.Receive(Frame(Guid.NewGuid(),9)); f.Bridge.Receive(Frame(f.Session,9,19));
            Check(f.Times.Count == 1 && f.Bridge.LatencyLabel == "", "foreign and malformed replies consume no timestamp");
            f.Tick(true);
            Check(f.Times.Count == 2 && f.Pings.Count == 2, "multiple outstanding heartbeats retained");
            long now = Stopwatch.GetTimestamp();
            f.Times.Clear(); f.Times.Enqueue(now - Stopwatch.Frequency); f.Times.Enqueue(now - Stopwatch.Frequency / 10);
            f.Reply();
            int first = (int)f.Get("_latencyMs");
            Check(first >= 1000 && f.Times.Count == 1 && f.Bridge.LatencyLabel.StartsWith("往返 "), "first reply matches oldest ping");
            f.Reply();
            int second = (int)f.Get("_latencyMs");
            Check(second >= 100 && second < first && f.Times.Count == 0 && f.Bridge.LatencyStatus.Contains(f.Bridge.LatencyLabel), "second reply matches next ping");
            string previous = f.Bridge.LatencyLabel;
            f.Reply();
            Check(previous == f.Bridge.LatencyLabel && f.Pings.Count == 2, "duplicate reply never updates or emits a probe");
            Guid old = f.Session;
            f.Tick(true); f.Bridge.Receive(Frame(old,3,22));
            Check(f.Session == Guid.Empty && f.Times.Count == 0 && f.Bridge.LatencyLabel == "上次" + previous, "handback retains marked sample but clears pending pings");
            f.Bridge.Receive(Frame(old,9));
            Check(f.Bridge.LatencyLabel == "上次" + previous, "late reply after handback ignored");
            f.Set("_latencyAt",Stopwatch.GetTimestamp() - 31 * Stopwatch.Frequency);
            Check(f.Bridge.LatencyLabel == "", "previous sample expires");
            f.Start(); f.Tick(true); f.Bridge.Receive(Frame(old,9));
            Check(old != f.Session && f.Bridge.LatencyLabel == "" && f.Times.Count == 1, "new session isolates old replies");
            f.Reply(); f.Bridge.PeerReady = false; f.Bridge.PeerReady = true;
            Check(f.Bridge.LatencyLabel == "" && f.Times.Count == 0, "re-pairing clears all observations");
        }
    }
    static void Failures()
    {
        using (var f = new Fixture())
        {
            f.Start(); f.Tick(true);
            f.Times.Clear(); f.Times.Enqueue(Stopwatch.GetTimestamp() - 3 * Stopwatch.Frequency);
            f.Reply(); f.Tick(true); f.Reply();
            Check(f.Times.Count == 0 && f.Pings.Count == 2 && f.Bridge.LatencyLabel == "", "expired reply disables ambiguous sampling without changing protocol");
            f.Bridge.ReleaseControl(); f.Start(); f.Immediate = true; f.Tick(true);
            Check(f.Times.Count == 0 && f.Bridge.LatencyLabel.StartsWith("往返 "), "fresh session accepts a synchronous response");
            f.Bridge.ReleaseControl(InputExitReason.SessionTransition);
            Check(f.Bridge.LatencyLabel == "", "desktop transition clears timing");
        }
        using (var f = new Fixture())
        {
            f.Start(); f.FailSend = true; f.Tick(true);
            Check(f.Session == Guid.Empty && f.Times.Count == 0 && f.Bridge.LatencyLabel == "", "send failure leaves no stale timestamp");
        }
        using (var f = new Fixture())
        {
            f.Start();
            for (int i=0; i<7; ++i) f.Tick(true);
            f.Reply();
            Check(f.Pings.Count == 7 && f.Times.Count == 0 && f.Bridge.LatencyLabel == "", "timestamps are bounded when valid responses are missing");
        }
        using (var f = new Fixture(true))
        {
            f.Start(); f.Tick(true); f.Reply();
            Check(f.Times == null && f.Pings.Count == 1 && f.Bridge.LatencyLabel == "", "guarded worker never records timing");
        }
    }
    [STAThread] static int Main()
    {
        try { Normal(); Failures(); Console.WriteLine("TOTAL PASS "+checks+"; simulated heartbeats only."); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
