using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Portal;

// Two synthetic desktops, in-memory frames and the fake-input constructor only.
// No real cursor, low-level hook, network, persistent settings or clipboard.
internal static class VerticalInputTests
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static int checks;
    static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
        ++checks;
    }

    sealed class Parking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Park(Point point) { IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { Restore(); }
    }

    sealed class Device : IDisposable
    {
        readonly Control ui = new Control();
        internal readonly Parking Surface = new Parking();
        internal readonly List<byte[]> Sent = new List<byte[]>();
        internal readonly InputBridge Input;
        internal Device(string side, Rectangle screen)
        {
            Input = new InputBridge(ui, Sent.Add, Surface);
            Check((bool)Get("_testMode"), "must be using fake input");
            Set("_testDesktopBounds", screen);
            Input.PeerSide = side;
            Input.KeyboardMouseEnabled = true;
            Input.PeerReady = true;
            Check(Input.PeerSide == side && (IntPtr)Get("_keyboardHook") == IntPtr.Zero &&
                (IntPtr)Get("_mouseHook") == IntPtr.Zero && !Input.ClipboardEnabled, "isolated device");
        }
        internal object Get(string field) { return typeof(InputBridge).GetField(field, Hidden).GetValue(Input); }
        internal void Set(string field, object value) { typeof(InputBridge).GetField(field, Hidden).SetValue(Input, value); }
        internal object Call(string name, params object[] args)
        { return typeof(InputBridge).GetMethod(name, Hidden).Invoke(Input, args); }
        internal Point Position { get { return (Point)Get("_testPosition"); } }
        internal void Arm(Point point)
        {
            Set("_testPosition", point);
            Set("_edgeArmed", true);
            Call("TryBeginArmedEdge", false);
        }
        internal byte[] Last(int op)
        {
            byte[] frame = Sent.FindLast(delegate(byte[] data) { return data[1] == op; });
            if (frame == null) throw new Exception("Expected frame " + op);
            return frame;
        }
        internal void MoveTo(Device receiver, int dx, int dy)
        {
            Point anchor = (Point)Get("_anchor");
            Call("CaptureMovement", new Point(anchor.X + dx, anchor.Y + dy));
            Call("FlushMove");
            byte[] move = Last(4);
            Check(BitConverter.ToInt32(move, 18) == dx && BitConverter.ToInt32(move, 22) == dy, "unrotated movement");
            receiver.Input.Receive(move);
        }
        internal void ReceiveButton(bool down)
        {
            byte[] data = new byte[26];
            data[0] = 0x20; data[1] = 5;
            ((Guid)Get("_session")).ToByteArray().CopyTo(data, 2);
            BitConverter.GetBytes(down ? 0x201 : 0x202).CopyTo(data, 18);
            Input.Receive(data);
        }
        public void Dispose() { Input.Dispose(); ui.Dispose(); }
    }

    // Non-zero origins, different resolutions. Both dimensions have a 1/4 and
    // 3/4 point exactly representable in the existing 10,000-unit wire format.
    static readonly Rectangle Source = new Rectangle(-1000, -500, 2001, 1001);
    static readonly Rectangle Target = new Rectangle(-800, -600, 1601, 1201);
    static readonly string[] Sides = { "left", "right", "top", "bottom" };
    static readonly Point[] Seam = { new Point(-1000, -250), new Point(1000, -250), new Point(-500, -500), new Point(-500, 500) };
    static readonly Point[] Entry = { new Point(798, -300), new Point(-798, -300), new Point(-400, 598), new Point(-400, -598) };
    static readonly Point[] Cancel = { new Point(-976, -250), new Point(977, -250), new Point(-500, -476), new Point(-500, 477) };
    static readonly Point[] Return = { new Point(-976, 250), new Point(977, 250), new Point(500, -476), new Point(500, 477) };

    static void Cross(int side, Device a, Device b)
    {
        a.Call("OwnershipTick", Environment.TickCount);
        b.Input.Receive(a.Last(11));
        a.Input.Receive(b.Last(11));
        bool initialOwner = side == 1 || side == 3;
        Check(a.Surface.IsParked != initialOwner && b.Surface.IsParked == initialOwner, "left or upper PC starts visible");
        a.Call("LocalPhysicalActivity", Environment.TickCount, "test");
        for (int i = 0; i < 4; i++)
            Check((bool)a.Call("AtEdge", Seam[i]) == (i == side), "only the selected edge triggers");
        a.Arm(Seam[side]);
        byte[] begin = a.Last(1);
        Check(begin.Length == 30 && BitConverter.ToInt32(begin, 18) == side &&
              BitConverter.ToInt32(begin, 22) == 2500 && BitConverter.ToInt32(begin, 26) == 96, "wire edge, offset and DPI");
        b.Input.Receive(begin);
        a.Input.Receive(b.Last(2));
        Check((bool)a.Get("_outgoing") && (bool)b.Get("_incoming") && a.Surface.IsParked && !b.Surface.IsParked, "cursor ownership transfers");
        Check(b.Position == Entry[side], "entry on opposite edge at 25%: " + b.Position);
    }

    static void RoundTrip(int side, bool drag)
    {
        using (Device a = new Device(Sides[side], Source))
        using (Device b = new Device(Sides[side ^ 1], Target))
        {
            Cross(side, a, b);
            int sign = (side % 2 == 0) ? -1 : 1;
            bool vertical = side >= 2;
            int dx = vertical ? 10 : 12 * sign, dy = vertical ? 12 * sign : 10;
            a.MoveTo(b, dx, dy);
            Check(b.Position == Point.Add(Entry[side], new Size(dx, dy)), "both axes retain direction");
            int backX = vertical ? 790 : -100 * sign, backY = vertical ? -100 * sign : 590;
            if (drag)
            {
                b.ReceiveButton(true);
                b.Set("_incomingButtonAt", unchecked(Environment.TickCount - 501));
                a.MoveTo(b, backX, backY);
                Check(b.Input.CrossingActive && (bool)b.Call("AtEdge", b.Position), "drag stops on target edge");
                b.ReceiveButton(false);
                backX = vertical ? 0 : -sign; backY = vertical ? -sign : 0;
                a.MoveTo(b, backX, backY);
                Check(b.Input.CrossingActive, "OLE drop grace");
                b.Set("_incomingButtonAt", unchecked(Environment.TickCount - 501));
            }
            a.MoveTo(b, backX, backY);
            byte[] end = b.Last(3);
            Check(end.Length == 22 && BitConverter.ToInt32(end, 18) == 7500, "return uses new along-edge coordinate");
            a.Input.Receive(end);
            Check(a.Position == Return[side], "return to 75%: " + a.Position);
            Check(!a.Input.CrossingActive && !b.Input.CrossingActive && !a.Surface.IsParked && b.Surface.IsParked, "cursor returns to source");
        }
    }

    static void Recover(int side)
    {
        using (Device a = new Device(Sides[side], Source))
        using (Device b = new Device(Sides[side ^ 1], Target))
        {
            Cross(side, a, b);
            a.Input.ReleaseControl(InputExitReason.Emergency);
            b.Input.Receive(a.Last(3));
            Check(a.Position == Cancel[side] && !a.Surface.IsParked && !a.Input.CrossingActive &&
                !b.Input.CrossingActive && BitConverter.ToInt32(a.Last(3), 18) == -1, "emergency reclaim at original offset");
        }
        using (Device a = new Device(Sides[side], Source))
        {
            a.Arm(Seam[side]);
            Check(a.Last(1).Length == 26, "base frame length");
            Point anchor = (Point)a.Get("_anchor");
            bool vertical = side >= 2;
            int reverse = side % 2 == 0 ? 4 : -4;
            a.Call("CaptureMovement", new Point(anchor.X + (vertical ? reverse : 0), anchor.Y + (vertical ? 0 : reverse)));
            Check(a.Input.CrossingActive, "tangential movement cannot cancel a pending handoff");
            a.Call("CaptureMovement", new Point(anchor.X + (vertical ? 0 : reverse), anchor.Y + (vertical ? reverse : 0)));
            Check(!a.Input.CrossingActive && a.Position == Cancel[side], "reverse motion cancels only on crossing axis");
        }
        using (Device a = new Device(Sides[side], Source))
        {
            a.Call("NoteLocalButtonActivity", 0x201, Environment.TickCount);
            a.Arm(Seam[side]);
            Check(!a.Input.CrossingActive, "local drag cannot trigger handoff");
        }
    }

    static void ValidateFrames()
    {
        using (Device a = new Device("top", Source))
        using (Device b = new Device("bottom", Target))
        {
            a.Arm(Seam[2]);
            byte[] begin = (byte[])a.Last(1).Clone();
            foreach (int edge in new int[] { -1, 0, 1, 4, int.MaxValue })
            {
                BitConverter.GetBytes(edge).CopyTo(begin, 18); b.Input.Receive(begin);
                Check(!b.Input.CrossingActive, "unknown edge or stale axis rejected");
            }
            BitConverter.GetBytes(2).CopyTo(begin, 18);
            foreach (int offset in new int[] { -1, 10001, int.MaxValue })
            {
                BitConverter.GetBytes(offset).CopyTo(begin, 22); b.Input.Receive(begin);
                Check(!b.Input.CrossingActive, "malformed offset rejected");
            }
            b.Input.Receive(a.Last(1));
            Check(b.Position == Entry[2] && b.Input.CrossingActive, "26-byte begin accepted without DPI");
            a.Input.PeerSide = "right";
            Check(!a.Input.CrossingActive && a.Position == Cancel[2], "layout change restores previous edge");
        }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            for (int side = 0; side < 4; side++)
            {
                RoundTrip(side, false);
                RoundTrip(side, true);
                Recover(side);
            }
            ValidateFrames();
            Console.WriteLine("VerticalInputTests: " + checks + " PASS (simulated devices only)");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
