using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Portal;

internal static class InputHandoffTests
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    static int checks;
    sealed class Parking : ICursorParking
    {
        public bool IsParked{get;private set;}
        internal int Calls;
        public bool Park(Point point){Calls++;IsParked=true;return true;}
        public void Restore(){IsParked=false;}
        public void Dispose(){IsParked=false;}
    }
    sealed class Fixture : IDisposable
    {
        internal Control Ui=new Control();internal Parking Surface=new Parking();
        internal List<byte[]> Sent=new List<byte[]>();internal InputBridge Bridge;
        internal readonly Point Edge=new Point(1919,540),Centre=new Point(960,540);
        internal Fixture()
        {
            Bridge=new InputBridge(Ui,delegate(byte[] packet){Sent.Add(packet);},Surface);
            Bridge.KeyboardMouseEnabled=true;Bridge.PeerReady=true;
            Set("_testDelayAnchorWarp",true);Set("_testPosition",Edge);
        }
        internal object Get(string field){return typeof(InputBridge).GetField(field,Private).GetValue(Bridge);}
        internal void Set(string field,object value){typeof(InputBridge).GetField(field,Private).SetValue(Bridge,value);}
        internal object Call(string name,params object[] args)
        {foreach(MethodInfo m in typeof(InputBridge).GetMethods(Private))if(m.Name==name&&m.GetParameters().Length==args.Length)return m.Invoke(Bridge,args);throw new Exception(name);}
        internal void Start(){Call("StartOutgoing",Edge);}
        internal Guid Session{get{return (Guid)Get("_session");}}
        internal UIntPtr Tag{get{return (UIntPtr)Get("_anchorWarpTag");}}
        internal bool Observe(UIntPtr tag){return (bool)Call("ObserveAnchorWarp",Centre,tag);}
        internal void Commit(){Set("_testPosition",Centre);Call("ApplyOwnershipCursor",Environment.TickCount);}
        internal void Move(Point point){Call("CaptureMovement",point);}
        internal byte[] Last(byte op){for(int i=Sent.Count-1;i>=0;i--)if(Sent[i][1]==op)return Sent[i];return null;}
        public void Dispose(){Bridge.Dispose();Ui.Dispose();}
    }
    static void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static byte[] Frame(byte op,Guid id){using(MemoryStream m=new MemoryStream())using(BinaryWriter w=new BinaryWriter(m)){w.Write((byte)0x20);w.Write(op);w.Write(id.ToByteArray());return m.ToArray();}}
    static void OrderedBoundary()
    {
        using(Fixture f=new Fixture())
        {
            f.Start();Guid id=f.Session;
            Check((bool)f.Get("_pending")&&(Point)f.Get("_anchor")==f.Edge&&!f.Surface.IsParked,"pending keeps edge origin until its tagged warp is observed");
            f.Move(new Point(1919,547));
            Check((int)f.Get("_moveX")==0&&(int)f.Get("_moveY")==7,"queued old edge sample cannot become the former 959-pixel jump");
            Check(f.Observe(f.Tag)&&(Point)f.Get("_anchor")==f.Centre,"own marker advances coordinate origin exactly once");
            Check(f.Surface.Calls==0,"warp callback never parks before Windows commits position");
            f.Call("ApplyOwnershipCursor",Environment.TickCount);
            Check(f.Surface.Calls==0&&!(bool)f.Get("_parkingFailed"),"early parking attempt waits while cursor position is still old");
            f.Commit();Check(f.Surface.IsParked&&f.Surface.Calls==1,"later position-confirmed UI tick parks the source");
            f.Move(new Point(975,544));f.Bridge.Receive(Frame(2,id));byte[] move=f.Last(4);
            Check(move!=null&&BitConverter.ToInt32(move,18)==15&&BitConverter.ToInt32(move,22)==11,"pre-warp real motion and post-warp deltas replay without coordinate jump");
            f.Move(new Point(1919,540));f.Call("FlushMove");move=f.Last(4);
            Check(BitConverter.ToInt32(move,18)==959,"genuine fast 959-pixel movement after warp is retained");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();Guid id=f.Session;f.Bridge.Receive(Frame(2,id));f.Move(new Point(1919,543));
            f.Observe(f.Tag);f.Commit();f.Move(new Point(970,542));f.Call("FlushMove");byte[] move=f.Last(4);
            Check((bool)f.Get("_outgoing")&&BitConverter.ToInt32(move,18)==10&&BitConverter.ToInt32(move,22)==5,"Accept before warp acknowledgment preserves the same ordered origins");
        }
    }
    static void Cancellation()
    {
        foreach(int path in new[]{0,1,2})using(Fixture f=new Fixture())
        {
            f.Start();UIntPtr tag=f.Tag;Guid id=f.Session;
            if(path==0)f.Bridge.ReleaseControl();else if(path==1)f.Bridge.Receive(Frame(10,id));else f.Bridge.KeyboardMouseEnabled=false;
            Point restored=(Point)f.Get("_testPosition");bool allow=f.Observe(tag);
            Check(!allow&&!(bool)f.Get("_pending")&&(Point)f.Get("_testPosition")==restored,"cancelled warp marker is suppressed instead of moving to centre: "+path);
        }
        using(Fixture f=new Fixture())
        {
            f.Start();UIntPtr old=f.Tag;f.Bridge.ReleaseControl();f.Set("_cooldown",false);f.Set("_testPosition",f.Edge);f.Start();UIntPtr current=f.Tag;
            Check(old!=current&&!f.Observe(old)&&(Point)f.Get("_anchor")==f.Edge,"old session marker cannot acknowledge a new capture generation");
            Check(f.Observe(current)&&!f.Observe(current),"current marker is accepted once and duplicate is suppressed");
        }
        using(Fixture f=new Fixture())
        {
            f.Set("_testFailAnchorWarp",true);f.Start();
            Check(!(bool)f.Get("_pending")&&f.Last(1)==null&&!f.Surface.IsParked&&(Point)f.Get("_testPosition")== (Point)f.Get("_restorePoint"),"SendInput preparation failure restores locally without sending Begin");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Set("_anchorWarpStarted",unchecked(Environment.TickCount-501));f.Call("Tick",null,EventArgs.Empty);
            Check(!(bool)f.Get("_pending")&&!f.Surface.IsParked&&f.Last(3)!=null,"missing warp acknowledgment ends capture within bounded wait");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Observe(f.Tag);f.Move(new Point(1919,541));
            f.Bridge.Receive(Frame(2,f.Session));f.Call("FlushMove");
            Check(f.Last(4)==null,"uncommitted warp cannot forward a false screen-sized movement");
            f.Set("_anchorWarpStarted",unchecked(Environment.TickCount-501));f.Call("Tick",null,EventArgs.Empty);
            Check(!(bool)f.Get("_pending")&&!(bool)f.Get("_outgoing")&&f.Last(4)==null,"blocked warp times out without sending a false delta");
        }
    }
    static void AsynchronousPositionSnapshot()
    {
        using(Fixture f=new Fixture())
        {
            f.Start();f.Observe(f.Tag);f.Commit();f.Bridge.Receive(Frame(2,f.Session));
            // A cursor query is not the ordered sample supplied to this hook.
            // Model a newer asynchronously observed position during a real move.
            f.Set("_testPosition",new Point(975,544));f.Move(new Point(975,544));f.Call("FlushMove");
            byte[] move=f.Last(4);
            Check((bool)f.Get("_outgoing")&&move!=null&&BitConverter.ToInt32(move,18)==15&&BitConverter.ToInt32(move,22)==4,
                "a differing cursor snapshot cannot immediately cancel a committed physical move");
            f.Set("_anchorWarpStarted",unchecked(Environment.TickCount-501));f.Call("Tick",null,EventArgs.Empty);
            Check((bool)f.Get("_outgoing")&&f.Last(3)==null,"committed capture no longer expires on exact-position comparison");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Observe(f.Tag);Guid id=f.Session;f.Bridge.Receive(Frame(2,id));f.Move(new Point(977,543));f.Call("FlushMove");
            Check(f.Last(4)==null&&(bool)f.Get("_outgoing"),"Accept before OS commit holds real movement for confirmation");
            f.Commit();f.Call("FlushMove");byte[] move=f.Last(4);
            Check(move!=null&&BitConverter.ToInt32(move,18)==17&&BitConverter.ToInt32(move,22)==3,
                "confirmed warp flushes buffered real movement once");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Set("_testPosition",f.Centre);f.Call("ApplyOwnershipCursor",Environment.TickCount);
            Check(!(bool)f.Get("_anchorCommitted"),"position equality alone cannot replace the current tagged boundary");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Observe(f.Tag);f.Bridge.Receive(Frame(2,f.Session));f.Move(new Point(975,540));
            bool down=(bool)f.Call("ConsumePendingButton",0x201,(uint)0,Environment.TickCount);
            bool up=(bool)f.Call("ConsumePendingButton",0x202,(uint)0,Environment.TickCount);
            Check(down&&up&&!(bool)f.Get("_outgoing")&&f.Last(4)==null&&f.Last(5)==null,
                "click before committed handoff cancels as a complete pair without motion-click reordering");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();f.Observe(f.Tag);f.Bridge.Receive(Frame(2,f.Session));
            Check((bool)f.Call("ConsumePendingWheel",0x20A)&&!(bool)f.Get("_outgoing")&&f.Last(6)==null,
                "wheel before committed handoff cancels instead of targeting temporary position");
        }
        using(Fixture f=new Fixture())
        {
            Check(f.Bridge.DiagnosticSummary.StartsWith("HooksActive=True Pending=False Outgoing=False Incoming=False WarpObserved=False WarpCommitted=False ParkingFailed=False",StringComparison.Ordinal),
                "read-only diagnostic exposes only seven fixed boolean state fields");
            f.Start();f.Observe(f.Tag);f.Commit();f.Bridge.Receive(Frame(2,f.Session));
            Check(f.Bridge.DiagnosticSummary.StartsWith("HooksActive=True Pending=False Outgoing=True Incoming=False WarpObserved=True WarpCommitted=True ParkingFailed=False",StringComparison.Ordinal),
                "diagnostic reflects committed capture without coordinates or input contents");
        }
    }
    static bool Recognized(UIntPtr tag)
    {return (bool)typeof(InputBridge).GetMethod("IsAnchorWarpTag",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{tag});}
    // Models the extraInfo delivered by a callback path that retains the low
    // 32 bits. This calls only the fake state-machine seam, never a native hook.
    static bool LowWordCallback(Fixture f,UIntPtr requested)
    {
        UIntPtr callback=new UIntPtr(unchecked((uint)requested.ToUInt64()));
        f.Call("ObserveInjectedMarker",callback);
        return Recognized(callback)&&f.Observe(callback);
    }
    static void Complete32BitMarker()
    {
        if(UIntPtr.Size==8)using(Fixture f=new Fixture())
        {
            f.Start();UIntPtr legacy=new UIntPtr(0x5052414E00000001UL);f.Set("_anchorWarpTag",legacy);
            Check(!Recognized(legacy),"legacy full 64-bit namespace is not treated as a current 32-bit warp");
            Check(!LowWordCallback(f,legacy)&&!(bool)f.Get("_anchorReady"),"legacy high-word marker retained as low32 cannot acknowledge its warp");
            f.Set("_testPosition",f.Centre);f.Move(new Point(965,540));
            Check(f.Bridge.LastHandoffExit.StartsWith("ReverseBeforeWarp ")&&f.Bridge.LastHandoffExit.Contains("InjectedMarker=Low32Match"),
                "legacy callback truncation reproduces the two-PC Low32Match then ReverseBeforeWarp trace");
        }
        using(Fixture f=new Fixture())
        {
            f.Start();UIntPtr tag=f.Tag;
            Check(tag.ToUInt64()<=UInt32.MaxValue&&Recognized(tag),"new anchor marker is a complete recognized 32-bit value on this architecture");
            Check(LowWordCallback(f,tag)&&(bool)f.Get("_anchorReady")&&f.Bridge.DiagnosticSummary.Contains("InjectedMarker=Exact"),
                "retaining low32 preserves the complete new marker and produces Exact then WarpObserved");
            f.Commit();f.Bridge.Receive(Frame(2,f.Session));f.Move(new Point(977,544));f.Call("FlushMove");byte[] movement=f.Last(4);
            Check((bool)f.Get("_anchorCommitted")&&(bool)f.Get("_outgoing")&&movement!=null&&BitConverter.ToInt32(movement,18)==17&&BitConverter.ToInt32(movement,22)==4,
                "exact callback commits and accepts the handoff with continuous real movement");
            UIntPtr old=tag;f.Bridge.ReleaseControl();f.Set("_cooldown",false);f.Set("_testPosition",f.Edge);f.Start();
            Check(Recognized(old)&&old!=f.Tag&&!f.Observe(old)&&!(bool)f.Get("_anchorReady"),"recognized old generation cannot acknowledge a new pending capture");
        }
        Check(!Recognized(new UIntPtr(0x5052544C)),"ordinary Portal injection marker is outside the anchor namespace");
        if(UIntPtr.Size==8)Check(!Recognized(new UIntPtr(0x1000050510001UL)),"nonzero high bits are not accepted by low-word fallback matching");
        FieldInfo counter=typeof(InputBridge).GetField("_nextAnchorWarp",BindingFlags.Static|BindingFlags.NonPublic);int saved=(int)counter.GetValue(null);
        try
        {
            counter.SetValue(null,65534);
            using(Fixture f=new Fixture())
            {
                f.Start();UIntPtr before=f.Tag;f.Bridge.ReleaseControl();f.Set("_cooldown",false);f.Set("_testPosition",f.Edge);f.Start();
                Check(before.ToUInt64()==0x5051FFFFUL&&f.Tag.ToUInt64()==0x50510000UL&&before!=f.Tag&&!f.Observe(before),
                    "adjacent generations remain distinct when the bounded low16 counter wraps");
            }
        }
        finally {counter.SetValue(null,saved);}
    }
    [STAThread]static int Main()
    {try{OrderedBoundary();Cancellation();AsynchronousPositionSnapshot();Complete32BitMarker();Console.WriteLine("Input handoff checks passed: "+checks+". Fake injection/parking only; no hooks, shown windows or real cursor changes.");return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}}
}
