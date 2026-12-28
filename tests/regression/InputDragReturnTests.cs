using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Portal;

// Only the fake InputBridge constructor is used: no physical-state reads,
// installed hooks, cursor movement, clipboard access or native SendInput.
internal static class InputDragReturnTests
{
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static int checks;
    static readonly int[] Down = { 0x201, 0x204, 0x207, 0x20B, 0x20B };
    static readonly int[] Up = { 0x202, 0x205, 0x208, 0x20C, 0x20C };

    sealed class Parking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Park(Point point) { IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { IsParked = false; }
    }
    sealed class Fixture : IDisposable
    {
        internal readonly Control Ui = new Control();
        internal readonly List<byte[]> Sent = new List<byte[]>();
        internal readonly InputBridge Bridge;
        internal Fixture()
        {
            Bridge = new InputBridge(Ui, delegate(byte[] packet) { Sent.Add(packet); }, new Parking());
            Bridge.KeyboardMouseEnabled = true; Bridge.PeerReady = true;
        }
        internal object Get(string name) { return typeof(InputBridge).GetField(name, Private).GetValue(Bridge); }
        internal void Set(string name, object value) { typeof(InputBridge).GetField(name, Private).SetValue(Bridge, value); }
        internal void Tick()
        {
            Set("_lastTimerTick", Environment.TickCount);
            typeof(InputBridge).GetMethod("Tick", Private).Invoke(Bridge, new object[] { null, EventArgs.Empty });
        }
        internal Guid Session { get { return (Guid)Get("_session"); } }
        internal bool Incoming { get { return (bool)Get("_incoming"); } }
        internal HashSet<int> Buttons { get { return (HashSet<int>)Get("_injectedButtons"); } }
        internal Point Position { get { return (Point)Get("_testPosition"); } }
        internal int EndCount
        {
            get { int result = 0; foreach (byte[] p in Sent) if (p[0] == 0x20 && p[1] == 3) result++; return result; }
        }
        internal Guid Begin(int edge)
        {
            Guid id = Guid.NewGuid();
            Bridge.Receive(Frame(1, id, delegate(BinaryWriter w) { w.Write(edge); w.Write(5000); }));
            return id;
        }
        internal void Move(Guid id, int dx, int dy)
        { Bridge.Receive(Frame(4, id, delegate(BinaryWriter w) { w.Write(dx); w.Write(dy); })); }
        internal void Button(Guid id, int index, bool down)
        {
            Bridge.Receive(Frame(5, id, delegate(BinaryWriter w)
            { w.Write(down ? Down[index] : Up[index]); w.Write(index >= 3 ? (uint)(index - 2) << 16 : 0u); }));
        }
        internal void ExpireButtonGrace()
        { Set("_incomingButtonAt", unchecked(Environment.TickCount - 501)); }
        public void Dispose() { Bridge.Dispose(); Ui.Dispose(); }
    }

    static byte[] Frame(byte op, Guid id, Action<BinaryWriter> payload)
    {
        using (MemoryStream m = new MemoryStream()) using (BinaryWriter w = new BinaryWriter(m))
        { w.Write((byte)0x20); w.Write(op); w.Write(id.ToByteArray()); if (payload != null) payload(w); return m.ToArray(); }
    }
    static void Check(bool condition, string name)
    { if (!condition) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }

    static void HeldDragBothDirections()
    {
        for (int edge = 0; edge <= 1; edge++) for (int button = 0; button < 5; button++)
        using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(edge); int outward = edge == 1 ? -100000 : 100000;
            string name = "edge " + edge + " button " + (button + 1);
            Check(f.Incoming && f.Session == id, name + " starts receiver session");
            f.Button(id, button, true);
            for (int i = 0; i < 20; i++) f.Move(id, outward, i % 2 == 0 ? 3 : -3);
            Check(f.Incoming && f.Session == id && f.Buttons.Contains(button + 1) && f.EndCount == 0,
                name + " held drag preserves session and button across repeated edge moves");
            Check(f.Position.X == (edge == 1 ? 0 : 1919), name + " pointer clamps at receiver edge");
            f.ExpireButtonGrace(); f.Move(id, outward, 0);
            Check(f.Incoming && f.Buttons.Contains(button + 1) && f.EndCount == 0,
                name + " held button still blocks return after elapsed grace");
            f.Button(id, button, false);
            Check(f.Incoming && f.Buttons.Count == 0 && f.EndCount == 0, name + " release reaches receiver without ending session");
            f.Move(id, outward, 0);
            Check(f.Incoming && f.EndCount == 0, name + " immediate post-release movement allows drop to finish");
            f.ExpireButtonGrace(); f.Move(id, outward, 0);
            Check(!f.Incoming && f.Session == Guid.Empty && f.EndCount == 1,
                name + " fresh move returns after grace without leaving the edge");
        }
    }

    static void ImmediateBareReturn()
    {
        for (int edge = 0; edge <= 1; edge++) using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(edge);
            f.Move(id, edge == 1 ? -3 : 3, 0);
            Check(!f.Incoming && f.EndCount == 1, "no button activity returns immediately, edge " + edge);
        }
    }

    static void MultipleButtonsAndInteriorMovement()
    {
        using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(1); f.Button(id, 0, true); f.Button(id, 1, true);
            f.Move(id, -100, 0); f.Button(id, 0, false); f.ExpireButtonGrace(); f.Move(id, -100, 0);
            Check(f.Incoming && f.Buttons.SetEquals(new[] { 2 }) && f.EndCount == 0,
                "releasing one button cannot end a drag while another is held");
            f.Move(id, 80, 25);
            Check(f.Position.X == 80 && f.Incoming, "held drag still moves normally within receiver screen");
            f.Button(id, 1, false); f.Move(id, -100, 0); f.Move(id, 40, 0);
            Check(f.Incoming && f.Position.X == 40, "release grace only gates return, not ordinary movement");
            f.ExpireButtonGrace(); f.Move(id, -100, 0);
            Check(!f.Incoming && f.EndCount == 1, "last button release plus expired grace permits return");
        }
    }

    static void TeardownAlwaysReleases()
    {
        for (int mode = 0; mode < 6; mode++) using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(1); for (int button = 0; button < 5; button++) f.Button(id, button, true);
            f.Move(id, -100, 0);
            Check(f.Incoming && f.Buttons.Count == 5, "teardown fixture holds all five buttons, mode " + mode);
            if (mode == 0) f.Bridge.PeerReady = false;
            else if (mode == 1) f.Bridge.KeyboardMouseEnabled = false;
            else if (mode == 2) f.Bridge.ReleaseControl(InputExitReason.Emergency);
            else if (mode == 3) f.Bridge.Receive(Frame(3, id, delegate(BinaryWriter w) { w.Write(-1); }));
            else if (mode == 4) { f.Set("_lastContact", unchecked(Environment.TickCount - 2001)); f.Tick(); }
            else f.Bridge.Dispose();
            Check(!f.Incoming && f.Session == Guid.Empty && f.Buttons.Count == 0 && !(bool)f.Get("_incomingButtonCooldown"),
                "stop clears session, held buttons and grace, mode " + mode);
        }
    }

    static void SessionIsolation()
    {
        using (Fixture f = new Fixture())
        {
            Guid old = f.Begin(1); f.Button(old, 0, true); f.Button(old, 0, false);
            f.Bridge.ReleaseControl(); int ended = f.EndCount;
            Guid current = f.Begin(1); f.Button(old, 0, false); f.Move(current, -3, 0);
            Check(!f.Incoming && f.EndCount == ended + 1, "new session has no previous grace and ignores stale button release");
        }
        using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(1); f.Button(id, 0, true); f.Button(id, 0, false);
            f.Set("_incomingButtonAt", unchecked(Environment.TickCount - 501)); f.Tick();
            Check(f.Incoming && f.EndCount == 0, "grace expiry alone does not return without a fresh move");
            f.Move(id, -3, 0);
            Check(!f.Incoming && f.EndCount == 1, "fresh outward move returns after timer processed grace expiry");
        }
        using (Fixture f = new Fixture())
        {
            Guid id = f.Begin(1); f.Button(id, 0, true); f.Button(id, 0, false);
            MethodInfo canReturn = typeof(InputBridge).GetMethod("CanReturnToPeer", Private);
            f.Set("_incomingButtonAt", Int32.MaxValue - 100);
            Check(!(bool)canReturn.Invoke(f.Bridge, new object[] { unchecked(Int32.MinValue + 398) }) &&
                (bool)canReturn.Invoke(f.Bridge, new object[] { unchecked(Int32.MinValue + 399) }),
                "button grace uses wrap-safe elapsed time and exact 500 ms boundary");
        }
    }

    [STAThread] static int Main()
    {
        try
        {
            HeldDragBothDirections(); ImmediateBareReturn(); MultipleButtonsAndInteriorMovement();
            TeardownAlwaysReleases(); SessionIsolation();
            Console.WriteLine("InputDragReturnTests: " + checks + " PASS (fake input only)"); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL " + error.Message); return 1; }
    }
}
