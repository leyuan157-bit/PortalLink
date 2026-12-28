using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Portal;

internal static class InputDiagnosticTests
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    sealed class Parking:ICursorParking
    {
        public bool IsParked{get;private set;} internal bool Fail;
        public bool Park(Point point){IsParked=!Fail;return !Fail;}
        public void Restore(){IsParked=false;}
        public void Dispose(){IsParked=false;}
    }
    sealed class Fixture:IDisposable
    {
        internal Control Ui=new Control();internal Parking Surface=new Parking();internal InputBridge Bridge;
        internal List<byte[]> Sent=new List<byte[]>();internal List<string> Notices=new List<string>();
        internal Fixture(){Bridge=new InputBridge(Ui,delegate(byte[] p){Sent.Add(p);},Surface);Bridge.Status+=Notices.Add;Bridge.PeerReady=true;Bridge.KeyboardMouseEnabled=true;}
        internal void Set(string name,object value){typeof(InputBridge).GetField(name,Flags).SetValue(Bridge,value);}
        internal object Get(string name){return typeof(InputBridge).GetField(name,Flags).GetValue(Bridge);}
        internal object Call(string name,params object[] args){foreach(MethodInfo m in typeof(InputBridge).GetMethods(Flags))if(m.Name==name&&m.GetParameters().Length==args.Length)return m.Invoke(Bridge,args);throw new Exception(name);}
        internal Guid Id{get{return (Guid)Get("_session");}}
        internal void Start(bool delayed=false){Set("_cooldown",false);Set("_testDelayAnchorWarp",delayed);Set("_testPosition",new Point(1919,540));Call("StartOutgoing",new Point(1919,540));}
        internal void Incoming(){Bridge.Receive(Frame(1,Guid.NewGuid(),delegate(BinaryWriter w){w.Write(1);w.Write(5000);}));}
        public void Dispose(){Bridge.Dispose();Ui.Dispose();}
    }
    static void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static byte[] Frame(byte op,Guid id,Action<BinaryWriter> body=null){using(var m=new MemoryStream())using(var w=new BinaryWriter(m)){w.Write((byte)0x20);w.Write(op);w.Write(id.ToByteArray());if(body!=null)body(w);return m.ToArray();}}
    static void SilentReverse()
    {
        using(var f=new Fixture())
        {
            Check(!f.Bridge.HasHandoffHistory&&f.Bridge.LastHandoffExit=="None","idle instance has no handoff history");
            f.Start();f.Bridge.Receive(Frame(3,f.Id,delegate(BinaryWriter w){w.Write(-1);}));
            Check(f.Bridge.LastHandoffExit.StartsWith("PeerEndCancel ")&&f.Bridge.LastHandoffExit.Contains("phase=Pending"),"peer cancellation records state before teardown");
            int prior=f.Notices.Count;f.Start(true);f.Set("_testPosition",new Point(960,540));f.Call("CaptureMovement",new Point(965,540));
            string exited=f.Bridge.LastHandoffExit,summary=f.Bridge.DiagnosticSummary;
            Check(exited.StartsWith("ReverseBeforeWarp ")&&exited.Contains("phase=Pending")&&exited.Contains("WarpObserved=False")&&exited.Contains("WarpCommitted=False"),"previously silent reverse-before-tag has exact pre-exit cause and phase");
            Check(f.Notices.Count==prior&&!(bool)f.Get("_pending")&&f.Bridge.HasHandoffHistory,"diagnostics do not alter silent-cancel capture behavior or notifications");
            foreach(InputExitReason reason in new[]{InputExitReason.ManualMenu,InputExitReason.SettingsOpening,InputExitReason.SessionTransition,InputExitReason.Shutdown})f.Bridge.ReleaseControl(reason);
            Check(f.Bridge.LastHandoffExit==exited&&f.Bridge.DiagnosticSummary==summary,"idle cleanup cannot overwrite the real exit or its trace");
        }
        using(var f=new Fixture())
        {f.Start(true);f.Call("ObserveAnchorWarp",new Point(960,540),(UIntPtr)f.Get("_anchorWarpTag"));f.Call("CaptureMovement",new Point(954,540));Check(f.Bridge.LastHandoffExit.StartsWith("ReverseAfterWarp "),"post-marker reverse has a different fixed reason");}
    }
    static void ExitsAndBounds()
    {
        using(var f=new Fixture())
        {
            f.Start();f.Bridge.Receive(Frame(2,f.Id));f.Bridge.ReleaseControl(InputExitReason.ManualMenu);
            Check(f.Bridge.LastHandoffExit.StartsWith("ManualMenu ")&&f.Bridge.LastHandoffExit.Contains("phase=Outgoing")&&f.Bridge.LastHandoffExit.Contains("WarpCommitted=True"),"explicit caller reason snapshots committed outgoing state");
            Check(f.Bridge.DiagnosticSummary.Contains("BeginSent ")&&f.Bridge.DiagnosticSummary.Contains("AcceptReceived "),"source handshake milestones remain available");
            for(int i=0;i<20;i++){f.Start();f.Bridge.ReleaseControl(InputExitReason.ConnectionLost);}
            Check(((ICollection)f.Get("_handoffTrace")).Count==16,"history is bounded to sixteen entries");
            foreach(string line in (IEnumerable)f.Get("_handoffTrace"))
                Check(Regex.IsMatch(line,@"\A[A-Za-z]+(?::[A-Za-z]+)? attempt=\d+ ms=\d+ phase=(Pending|Outgoing|Incoming|Idle) WarpObserved=(True|False) WarpCommitted=(True|False) InjectedMarker=(None|Other|Low32Match|Exact)\z"),"trace contains only fixed categories and bounded diagnostic fields");
        }
        using(var f=new Fixture())
        {f.Incoming();f.Call("LocalPhysicalActivity",Environment.TickCount,"fixed test status");Check(f.Bridge.LastHandoffExit.StartsWith("LocalPhysicalTakeover ")&&f.Bridge.LastHandoffExit.Contains("phase=Incoming"),"receiver physical takeover is distinguished from source cancellation");Check(f.Bridge.DiagnosticSummary.Contains("BeginReceived ")&&f.Bridge.DiagnosticSummary.Contains("AcceptSent "),"receiver handshake milestones remain available");}
        using(var f=new Fixture())
        {f.Incoming();f.Bridge.Receive(Frame(4,f.Id,delegate(BinaryWriter w){w.Write(-10);w.Write(0);}));Check(f.Bridge.LastHandoffExit.StartsWith("ReceiverReturnEdge "),"receiver edge return has an explicit reason without coordinates");}
        using(var f=new Fixture())
        {f.Start();f.Bridge.Receive(Frame(3,f.Id,delegate(BinaryWriter w){w.Write(5000);}));Check(f.Bridge.LastHandoffExit.StartsWith("PeerEndReturn ")&&!f.Bridge.LastHandoffExit.Contains("5000"),"peer edge return is categorized without normalized Y");}
        using(var f=new Fixture())
        {f.Start(true);f.Set("_anchorWarpStarted",unchecked(Environment.TickCount-501));f.Call("Tick",null,EventArgs.Empty);Check(f.Bridge.LastHandoffExit.StartsWith("WarpTimeout "),"missing warp confirmation has a persistent timeout cause");}
        using(var f=new Fixture())
        {f.Surface.Fail=true;f.Start();Check(f.Bridge.LastHandoffExit.StartsWith("ParkingFailed "),"cursor parking failure retains the source attempt");}
    }
    static void MarkerObservationOnly()
    {
        using(var f=new Fixture())
        {
            f.Start(true);UIntPtr exact=(UIntPtr)f.Get("_anchorWarpTag");
            f.Call("ObserveInjectedMarker",new UIntPtr(0x12345678));
            Check(f.Bridge.DiagnosticSummary.Contains("InjectedMarker=Other")&&!(bool)f.Get("_anchorReady"),"unrelated injected movement is observed but never authorizes a warp");
            if(UIntPtr.Size==8){f.Call("ObserveInjectedMarker",new UIntPtr(exact.ToUInt64()|0x100000000UL));Check(f.Bridge.DiagnosticSummary.Contains("InjectedMarker=Low32Match")&&!(bool)f.Get("_anchorReady"),"different full marker sharing low32 is diagnostic and cannot acknowledge the warp");}
            f.Call("ObserveInjectedMarker",exact);int count=((ICollection)f.Get("_handoffTrace")).Count;
            f.Call("ObserveInjectedMarker",new UIntPtr(0x12345678));f.Call("ObserveInjectedMarker",exact);
            Check(f.Bridge.DiagnosticSummary.Contains("InjectedMarker=Exact")&&((ICollection)f.Get("_handoffTrace")).Count==count&&!(bool)f.Get("_anchorReady"),"exact marker category is sticky without authorizing or logging each event");
            f.Bridge.ReleaseControl();f.Start(true);Check(f.Bridge.DiagnosticSummary.Split(new[]{"\r\n"},StringSplitOptions.None)[0].Contains("InjectedMarker=None"),"next attempt resets marker category");
        }
    }
    [STAThread]static int Main(){try{SilentReverse();ExitsAndBounds();MarkerObservationOnly();Console.WriteLine("Input diagnostic checks passed: "+checks+". Fake input only; no hooks, native movement, clipboard or network.");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
