using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Portal;

internal static class CursorOwnershipTests
{
    static int checks;
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    sealed class Parking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Disposed, Fail;
        public Point Position;
        public bool Park(Point point) { if (Fail) return false; Position = point; IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { IsParked = false; Disposed = true; }
    }
    sealed class Fixture : IDisposable
    {
        internal Control Ui = new Control();
        internal Parking Surface = new Parking();
        internal InputBridge Bridge;
        internal List<byte[]> Sent = new List<byte[]>();
        internal List<string> Notices = new List<string>();
        internal bool FailSend;
        internal int Attempts;
        internal Fixture(string side, int dpi)
        {
            Bridge = new InputBridge(Ui, delegate(byte[] packet) { Attempts++; if (FailSend) throw new IOException("synthetic"); Sent.Add(packet); }, Surface, delegate { return dpi; });
            Bridge.Status += delegate(string message) { Notices.Add(message); };
            Bridge.PeerSide = side;
        }
        internal void Enable() { Bridge.KeyboardMouseEnabled = true; Bridge.PeerReady = true; Tick(this); }
        public void Dispose() { Bridge.Dispose(); Ui.Dispose(); }
    }
    static object Get(Fixture f, string name) { return typeof(InputBridge).GetField(name, Private).GetValue(f.Bridge); }
    static void Set(Fixture f, string name, object value) { typeof(InputBridge).GetField(name, Private).SetValue(f.Bridge, value); }
    static object Call(Fixture f, string name, params object[] args)
    {
        foreach (MethodInfo method in typeof(InputBridge).GetMethods(Private)) if (method.Name == name && method.GetParameters().Length == args.Length) return method.Invoke(f.Bridge, args);
        throw new MissingMethodException(name);
    }
    static void Tick(Fixture f) { Call(f, "OwnershipTick", Environment.TickCount); }
    static void Check(bool okay, string name) { if (!okay) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static byte[] Frame(byte op, Guid id, Action<BinaryWriter> body)
    {
        using (MemoryStream memory = new MemoryStream()) using (BinaryWriter writer = new BinaryWriter(memory))
        { writer.Write((byte)0x20); writer.Write(op); writer.Write(id.ToByteArray()); if (body != null) body(writer); return memory.ToArray(); }
    }
    static byte[] Presence(bool owner) { return Frame(11, Guid.Empty, delegate(BinaryWriter writer) { writer.Write((byte)1); writer.Write(owner); }); }
    static byte[] Begin(Guid id, int? dpi)
    { return Frame(1, id, delegate(BinaryWriter writer) { writer.Write(1); writer.Write(5000); if (dpi.HasValue) writer.Write(dpi.Value); }); }
    static void Move(Fixture f, Guid id, int x, int y)
    { f.Bridge.Receive(Frame(4, id, delegate(BinaryWriter writer) { writer.Write(x); writer.Write(y); })); }
    static byte[] Last(Fixture f, byte op)
    { for (int i = f.Sent.Count - 1; i >= 0; i--) if (f.Sent[i][1] == op) return f.Sent[i]; return null; }
    static int Count(Fixture f, byte op)
    { int count = 0; foreach(byte[] packet in f.Sent) if(packet[1] == op) count++; return count; }

    static void Ownership()
    {
        using (Fixture f = new Fixture("left", 96))
        {
            f.Bridge.PeerReady = true; f.Bridge.Receive(Presence(true)); Tick(f);
            Check(!f.Surface.IsParked && f.Sent.Count == 0, "disabled sharing ignores presence and never parks");
            Check((IntPtr)Get(f,"_mouseHook") == IntPtr.Zero && (IntPtr)Get(f,"_keyboardHook") == IntPtr.Zero, "test seam installs no native hooks");
            f.Bridge.KeyboardMouseEnabled = true; Tick(f);
            Check(!f.Surface.IsParked && Last(f,11) != null && Last(f,11).Length == 20, "advertisement alone never hides cursor with old peer");
            f.Bridge.Receive(Presence(true));
            Check(f.Surface.IsParked && !(bool)Get(f,"_localOwner"), "new B peer defaults to hidden standby after mutual support");
            Check(f.Surface.Position == (Point)Get(f,"_testPosition"), "idle parking preserves current cursor position");
            Call(f,"LocalPhysicalActivity",Environment.TickCount,"local test");
            Check(!f.Surface.IsParked && (bool)Get(f,"_localOwner") && Last(f,11)[19] == 1, "physical input restores cursor and advertises local ownership");
            f.Bridge.Receive(Presence(true));
            Check(!f.Surface.IsParked, "queued ownership pulse cannot immediately undo local reclaim");
            Set(f,"_localClaimActive",false); f.Bridge.Receive(Presence(true));
            Set(f,"_lastOwnershipReceived",unchecked(Environment.TickCount - 2100)); Tick(f);
            Check(!f.Surface.IsParked && (bool)Get(f,"_localOwner"), "ownership lease expiry restores local cursor within two seconds");
        }
        using (Fixture f = new Fixture("right", 96))
        {
            f.Enable(); f.Bridge.Receive(Presence(false));
            Check(!f.Surface.IsParked && (bool)Get(f,"_localOwner"), "A remains initial owner when B advertises standby");
            Set(f,"_localOwner",false); Set(f,"_localClaimActive",false); f.Bridge.Receive(Presence(false));
            Check((bool)Get(f,"_localOwner") && !f.Surface.IsParked, "both-idle standby deterministically returns ownership to A");
        }
        using (Fixture f = new Fixture("left",96))
        {
            f.Enable();
            foreach(byte[] bad in new byte[][] {
                Frame(11,Guid.NewGuid(),delegate(BinaryWriter w){w.Write((byte)1);w.Write(true);}),
                Frame(11,Guid.Empty,delegate(BinaryWriter w){w.Write((byte)2);w.Write(true);}),
                Frame(11,Guid.Empty,delegate(BinaryWriter w){w.Write((byte)1);w.Write((byte)2);}),
                Frame(11,Guid.Empty,delegate(BinaryWriter w){w.Write((byte)1);w.Write(true);w.Write((byte)0);})
            }) f.Bridge.Receive(bad);
            Check(!(bool)Get(f,"_peerOwnershipSupported") && !f.Surface.IsParked, "malformed presence cannot negotiate cursor hiding");
            Set(f,"_testHooksActive",false); f.Bridge.Receive(Presence(true)); Tick(f);
            Check(!f.Surface.IsParked && !(bool)Get(f,"_peerOwnershipSupported"), "failed hook availability prevents ownership hiding");
        }
    }

    static void SessionsAndSafety()
    {
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable(); Call(f,"StartOutgoing",new Point(1919,540)); Guid id=(Guid)Get(f,"_session");
            Check(Last(f,1).Length==26,"old peer receives legacy Begin without DPI extension");
            f.Bridge.Receive(Frame(2,id,null));
            Check((bool)Get(f,"_outgoing") && f.Surface.IsParked && f.Surface.Position==(Point)Get(f,"_anchor"),"outgoing source parks at its existing capture anchor");
            Call(f,"LocalPhysicalActivity",Environment.TickCount,"ignored source physical activity");
            f.Bridge.Receive(Presence(false));
            Check((bool)Get(f,"_outgoing") && f.Surface.IsParked,"source hardware and stale presence do not reclaim active outgoing session");
            f.Bridge.MouseSpeedMultiplier=.25; Set(f,"_moveX",10);Set(f,"_moveY",-5);Call(f,"FlushMove");
            byte[] move=Last(f,4);Check(BitConverter.ToInt32(move,18)==10&&BitConverter.ToInt32(move,22)==-5,"source forwards original physical deltas without applying acceleration or receiver scale");
            f.Bridge.ReleaseControl();
            Check(!f.Surface.IsParked && !(bool)Get(f,"_outgoing") && (bool)Get(f,"_localOwner"),"emergency release restores source and clears control session");
        }
        using(Fixture f=new Fixture("left",96))
        {
            f.Enable();f.Bridge.Receive(Presence(true));Guid id=Guid.NewGuid();f.Bridge.Receive(Begin(id,null));
            Check((bool)Get(f,"_incoming")&&!f.Surface.IsParked,"incoming destination cursor is visible before injected position");
            f.Bridge.Receive(Presence(true));Check(!f.Surface.IsParked&&(bool)Get(f,"_incoming"),"incoming control ignores stale ownership claims");
            Move(f,id,-10,0);
            Check(!(bool)Get(f,"_incoming")&&f.Surface.IsParked&&Last(f,3)!=null&&Last(f,11)[19]==0,"normal return edge sends End and parks receiver in standby");
            f.Bridge.ReleaseControl();Check(!f.Surface.IsParked,"emergency also restores an idle standby cursor");
            Set(f,"_localClaimActive",false);f.Bridge.Receive(Presence(true));f.Bridge.KeyboardMouseEnabled=false;
            Check(!f.Surface.IsParked,"disabling sharing always restores cursor");
            f.Bridge.KeyboardMouseEnabled=true;Tick(f);f.Bridge.Receive(Presence(true));f.Bridge.PeerReady=false;
            Check(!f.Surface.IsParked,"transport disconnect always restores cursor");
        }
        using(Fixture f=new Fixture("left",96))
        {
            f.Enable();f.Bridge.Receive(Presence(true));Guid id=Guid.NewGuid();f.Bridge.Receive(Begin(id,null));
            Call(f,"LocalPhysicalActivity",Environment.TickCount,"local keyboard");
            Check(!(bool)Get(f,"_incoming")&&!f.Surface.IsParked&&Last(f,3)!=null&&Last(f,11)[19]==1,"receiver hardware ends remote session and claims locally");
        }
        using(Fixture f=new Fixture("left",96))
        {
            f.Enable();f.Bridge.Receive(Presence(true));f.FailSend=true;int attempts=f.Attempts;f.Bridge.ReleaseControl();
            Check(!f.Surface.IsParked&&f.Attempts-attempts==1,"send failure restores cursor without recursive Stop/presence sends");
        }
        Fixture disposed=new Fixture("left",96);disposed.Enable();disposed.Bridge.Receive(Presence(true));disposed.Dispose();
        Check(disposed.Surface.Disposed&&!disposed.Surface.IsParked,"dispose restores and disposes cursor parking surface");
        using(Fixture f=new Fixture("left",96))
        {
            f.Enable();f.Surface.Fail=true;f.Bridge.Receive(Presence(true));
            Check(!f.Surface.IsParked&&(bool)Get(f,"_localOwner"),"parking failure falls back to visible local ownership");
        }
    }

    static void DpiAndSpeed()
    {
        using(Fixture f=new Fixture("right",160))
        {
            f.Enable();f.Bridge.Receive(Presence(false));Call(f,"StartOutgoing",new Point(1919,540));
            byte[] begin=Last(f,1);Check(begin.Length==30&&BitConverter.ToInt32(begin,26)==160,"new capable peer receives optional sender DPI");
        }
        using(Fixture f=new Fixture("left",96))
        {
            f.Enable();f.Bridge.MouseSpeedMultiplier=.8;Guid id=Guid.NewGuid();f.Bridge.Receive(Begin(id,160));
            Point start=(Point)Get(f,"_testPosition");Move(f,id,20,0);Point first=(Point)Get(f,"_testPosition");Move(f,id,1,0);Point second=(Point)Get(f,"_testPosition");
            Check(first.X-start.X==9&&second.X-start.X==10,"receiver applies96/160 DPI ratio times0.8 and retains fractional movement");
            f.Bridge.ReleaseControl();id=Guid.NewGuid();f.Bridge.Receive(Begin(id,null));start=(Point)Get(f,"_testPosition");Move(f,id,10,0);
            Check(((Point)Get(f,"_testPosition")).X-start.X==8,"legacy Begin uses DPI ratio one");
            f.Bridge.ReleaseControl();id=Guid.NewGuid();f.Bridge.MouseSpeedMultiplier=.5;f.Bridge.Receive(Begin(id,null));start=(Point)Get(f,"_testPosition");Move(f,id,1,0);
            f.Bridge.MouseSpeedMultiplier=1;f.Bridge.MouseSpeedMultiplier=.5;Move(f,id,1,0);
            Check(((Point)Get(f,"_testPosition")).X==start.X,"speed change resets subpixel residuals");
            f.Bridge.ReleaseControl();id=Guid.NewGuid();f.Bridge.Receive(Begin(id,null));start=(Point)Get(f,"_testPosition");Move(f,id,1,0);
            Check(((Point)Get(f,"_testPosition")).X==start.X,"new session resets subpixel residuals");
            f.Bridge.MouseSpeedMultiplier=.5;Move(f,id,1,0);
            Check(((Point)Get(f,"_testPosition")).X==start.X+1,"reassigning same speed preserves subpixel residuals");
            start=(Point)Get(f,"_testPosition");
            Move(f,id,100001,0);Check(((Point)Get(f,"_testPosition")).X==start.X,"oversized raw input is rejected before scaling");
            f.Bridge.MouseSpeedMultiplier=0;Check(f.Bridge.MouseSpeedMultiplier==.25,"speed lower bound");
            f.Bridge.MouseSpeedMultiplier=10;Check(f.Bridge.MouseSpeedMultiplier==3,"speed upper bound");
            f.Bridge.MouseSpeedMultiplier=Double.NaN;Check(f.Bridge.MouseSpeedMultiplier==1,"invalid speed falls back to one");
        }
        foreach(int dpi in new int[]{0,47,769}) using(Fixture f=new Fixture("left",96))
        { f.Enable();f.Bridge.Receive(Begin(Guid.NewGuid(),dpi));Check(!(bool)Get(f,"_incoming"),"invalid optional sender DPI rejected: "+dpi); }
    }

    static void PendingHandoff()
    {
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Set(f,"_testPosition",new Point(1919,450));Set(f,"_edgeArmed",true);
            Call(f,"Tick",null,EventArgs.Empty);
            Check((bool)Get(f,"_pending")&&Last(f,1)!=null,"edge starts at next event-loop tick without fixed dwell");
            Guid id=(Guid)Get(f,"_session");Point anchor=(Point)Get(f,"_anchor");
            Check((Point)Get(f,"_testPosition")==anchor&&f.Surface.IsParked,"pending handshake uses hidden central anchor");
            Call(f,"CaptureMovement",new Point(anchor.X+15,anchor.Y+7));Call(f,"CaptureMovement",new Point(anchor.X+8,anchor.Y-2));
            Check(Last(f,4)==null&&(int)Get(f,"_moveX")==23&&(int)Get(f,"_moveY")==5,"pending movement accumulates without sending before accept");
            f.Bridge.Receive(Frame(2,id,null));byte[] movement=Last(f,4);
            Check(Count(f,4)==1&&BitConverter.ToInt32(movement,18)==23&&BitConverter.ToInt32(movement,22)==5,"accept replays buffered motion once in original session");
            f.Bridge.Receive(Frame(2,id,null));Check(Count(f,4)==1,"duplicate accept cannot replay pending motion");
        }
        foreach(byte op in new byte[]{10,3}) using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Call(f,"StartOutgoing",new Point(1919,450));Guid id=(Guid)Get(f,"_session");Point anchor=(Point)Get(f,"_anchor");
            Call(f,"CaptureMovement",new Point(anchor.X+20,anchor.Y));
            f.Bridge.Receive(Frame(op,id,op==3?(Action<BinaryWriter>)delegate(BinaryWriter w){w.Write(-1);}:null));
            Check(!(bool)Get(f,"_pending")&&!f.Surface.IsParked&&(Point)Get(f,"_testPosition")== (Point)Get(f,"_restorePoint")&&(int)Get(f,"_moveX")==0,"reject/end restores pending cursor and discards motion: "+op);
            f.Bridge.Receive(Frame(2,id,null));Check(!(bool)Get(f,"_outgoing")&&Last(f,4)==null,"stale accept after cancellation cannot capture or replay: "+op);
        }
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Call(f,"StartOutgoing",new Point(1919,450));Point anchor=(Point)Get(f,"_anchor");
            Call(f,"CaptureMovement",new Point(anchor.X-3,anchor.Y));Check((bool)Get(f,"_pending"),"small reverse jitter does not cancel pending handoff");
            Call(f,"CaptureMovement",new Point(anchor.X-1,anchor.Y));Check(!(bool)Get(f,"_pending")&&!f.Surface.IsParked,"four-pixel net reverse movement cancels immediately");
        }
        foreach(int[] messages in new int[][]{new[]{0x201,0x202,0},new[]{0x204,0x205,0},new[]{0x207,0x208,0},new[]{0x20B,0x20C,65536},new[]{0x20B,0x20C,131072}})
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Call(f,"StartOutgoing",new Point(1919,450));
            bool down=(bool)Call(f,"ConsumePendingButton",messages[0],(uint)messages[2],Environment.TickCount);
            bool up=(bool)Call(f,"ConsumePendingButton",messages[1],(uint)messages[2],Environment.TickCount);
            bool next=(bool)Call(f,"ConsumePendingButton",messages[0],(uint)messages[2],Environment.TickCount);
            Check(down&&up&&!next&&!(bool)Get(f,"_pending")&&!f.Surface.IsParked,"cancelling mouse click is consumed as a pair: "+messages[0]+"/"+messages[2]);
        }
        foreach(int path in new int[]{0,1,2,3}) using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Call(f,"StartOutgoing",new Point(1919,450));Point anchor=(Point)Get(f,"_anchor");
            Call(f,"CaptureMovement",new Point(anchor.X+20,anchor.Y));
            if(path==0){Set(f,"_lastContact",unchecked(Environment.TickCount-2100));Call(f,"Tick",null,EventArgs.Empty);}
            else if(path==1)f.Bridge.ReleaseControl();else if(path==2)f.Bridge.KeyboardMouseEnabled=false;else f.Bridge.PeerReady=false;
            Check(!(bool)Get(f,"_pending")&&!f.Surface.IsParked&&(int)Get(f,"_moveX")==0&&(Point)Get(f,"_testPosition")== (Point)Get(f,"_restorePoint"),"pending timeout/emergency/disable/disconnect restores and clears: "+path);
        }
        foreach(int message in new int[]{0x20A,0x20E}) using(Fixture f=new Fixture("right",96))
        {
            f.Enable();Call(f,"StartOutgoing",new Point(1919,450));
            bool swallowed=(bool)Call(f,"ConsumePendingWheel",message);
            Check(swallowed&&!(bool)Get(f,"_pending")&&!f.Surface.IsParked&&(Point)Get(f,"_testPosition")== (Point)Get(f,"_restorePoint")&&Last(f,6)==null,
                "pending wheel cancels and cannot scroll the anchor window: "+message);
        }
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();HashSet<int> keys=(HashSet<int>)Get(f,"_physicalKeys");keys.Add(0x57);
            Call(f,"StartOutgoing",new Point(1919,450));
            Check(!(bool)Get(f,"_pending")&&Last(f,1)==null&&keys.Contains(0x57),"ordinary held key keeps handoff local without swallowing its later key-up");
            keys.Clear();keys.Add(0xA2);Call(f,"StartOutgoing",new Point(1919,450));
            Check((bool)Get(f,"_pending"),"held modifier alone still permits handoff");
            Guid id=(Guid)Get(f,"_session");f.Surface.Restore();f.Surface.Fail=true;int notices=f.Notices.Count;
            f.Bridge.Receive(Frame(2,id,null));
            Check(!(bool)Get(f,"_outgoing")&&Last(f,7)==null&&f.Notices.Count==notices+1,"parking failure on Accept stops before modifier sync and success notice");
            Set(f,"_cooldown",false);int begins=Count(f,1);Call(f,"StartOutgoing",new Point(1919,450));
            Check(!(bool)Get(f,"_pending")&&Count(f,1)==begins,"failed parking does not immediately recapture on the next edge event");
        }
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();f.FailSend=true;Call(f,"StartOutgoing",new Point(1919,450));
            Check(!(bool)Get(f,"_pending")&&!f.Surface.IsParked&&(Point)Get(f,"_testPosition")== (Point)Get(f,"_restorePoint"),"Begin send failure restores pending anchor immediately");
        }
    }

    static void InactiveReject()
    {
        using(Fixture f=new Fixture("left",96))
        {
            f.Bridge.PeerReady=true;Guid id=Guid.NewGuid();f.Bridge.Receive(Begin(id,null));
            Check(Last(f,10)!=null&&Last(f,10).Length==18&&!(bool)Get(f,"_incoming"),"disabled or locked receiver immediately rejects valid legacy Begin");
            f.Bridge.Receive(Begin(Guid.NewGuid(),144));Check(Count(f,10)==2,"disabled receiver also rejects validated DPI Begin");
            int count=f.Sent.Count;
            foreach(byte[] bytes in new byte[][]{Begin(Guid.Empty,null),Begin(Guid.NewGuid(),0),Begin(Guid.NewGuid(),769),Frame(1,Guid.NewGuid(),delegate(BinaryWriter w){w.Write(3);w.Write(5000);}),Frame(1,Guid.NewGuid(),delegate(BinaryWriter w){w.Write(1);w.Write(10001);}),Frame(1,Guid.NewGuid(),null),Presence(true)}) f.Bridge.Receive(bytes);
            Check(f.Sent.Count==count&&!f.Surface.IsParked,"disabled malformed Begin and presence produce no response or hiding");
            f.Bridge.KeyboardMouseEnabled=true;Set(f,"_testHooksActive",false);f.Bridge.Receive(Begin(Guid.NewGuid(),null));
            Check(Count(f,10)==3,"failed hook installation also rejects valid Begin immediately");
            f.Bridge.PeerReady=false;f.Bridge.Receive(Begin(Guid.NewGuid(),null));Check(Count(f,10)==3,"unauthenticated or disconnected input receives no response");
        }
    }

    static void TimerRecovery()
    {
        using(Fixture f=new Fixture("right",96))
        {
            f.Enable();f.Bridge.Receive(Presence(false));Call(f,"StartOutgoing",new Point(1919,450));Guid id=(Guid)Get(f,"_session");
            f.Bridge.Receive(Frame(2,id,null));Set(f,"_swallowEscape",true);
            Set(f,"_lastTimerTick",unchecked(Environment.TickCount-1100));Call(f,"Tick",null,EventArgs.Empty);
            Check(!(bool)Get(f,"_outgoing")&&!f.Surface.IsParked&&(bool)Get(f,"_testHooksActive")&&(Guid)Get(f,"_session")==Guid.Empty,
                "one-second UI stall restores cursor, drops session and reinstalls fake hooks");
            Check(!(bool)Get(f,"_peerOwnershipSupported")&&!(bool)Get(f,"_presenceAdvertised")&&!(bool)Get(f,"_swallowEscape"),
                "hook recovery discards ownership lease and stale emergency escape state");
            f.Bridge.Receive(Frame(2,id,null));Check(!(bool)Get(f,"_outgoing"),"old session cannot resume after timer recovery");
        }
        using(Fixture f=new Fixture("left",96))
        {
            f.Bridge.PeerReady=true;Set(f,"_lastTimerTick",unchecked(Environment.TickCount-1100));Call(f,"Tick",null,EventArgs.Empty);
            Check(!(bool)Get(f,"_testHooksActive")&&!f.Surface.IsParked&&f.Sent.Count==0,"timer recovery never enables disabled sharing");
        }
    }

    [STAThread]
    static int Main()
    {
        try { Ownership();SessionsAndSafety();DpiAndSpeed();PendingHandoff();InactiveReject();TimerRecovery();Console.WriteLine("Cursor ownership/integration checks passed: "+checks+". Fake surfaces only; no native hooks, cursor movement, input injection, clipboard or network.");return 0; }
        catch(Exception error) { Console.Error.WriteLine(error);return 1; }
    }
}
