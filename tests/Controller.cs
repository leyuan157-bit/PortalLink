using Portal;
using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Reflection;

internal sealed class FakePark:ICursorParking {
 public bool IsParked{get;private set;}
 public bool Park(Point p){IsParked=true;return true;}
 public void Restore(){IsParked=false;}
 public void Dispose(){Restore();}
}
internal static class Controllers {
 const BindingFlags NonPublic=BindingFlags.NonPublic|BindingFlags.Instance;
 static int checks;
 static object Field(object c,string name){return c.GetType().GetField(name,NonPublic).GetValue(c);}
 static void Invoke(object c,string name,params object[] args){c.GetType().GetMethod(name,NonPublic).Invoke(c,args);}
 static void Assert(bool test,string msg){if(!test)throw new Exception(msg);Console.WriteLine("PASS "+msg);checks++;}
 static void WaitFor(Func<bool> predicate,string msg){
    Stopwatch watch=Stopwatch.StartNew();
    while(!predicate() && watch.ElapsedMilliseconds<10000){Application.DoEvents();Thread.Sleep(10);}
    Assert(predicate(),msg);
 }
 static Settings New(bool left,string code){
    return new Settings{Left=left,InterfaceId=Guid.NewGuid(),Local=left?"127.0.0.1":"127.0.0.2",Remote=left?"127.0.0.2":"127.0.0.1",
        PairCode=code,Input=true,Speed=100,Clipboard=false,ReceiveFiles=true};
 }
 [STAThread] static int Main(string[] args){try{
    string root=Path.GetFullPath(args[0]);
    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
    string key="P1."+Crypto.Base64Url(Crypto.Random(32));
    var setA=New(true,key);var setB=New(false,key);
    using(var a=new PortalForm(Path.Combine(root,"A"),setA))
    using(var b=new PortalForm(Path.Combine(root,"B"),setB)){
      IntPtr ha=a.Handle,hb=b.Handle;
      SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());Invoke(a,"Connect");Invoke(b,"Connect");
      WaitFor(()=>a.Online&&b.Online,"hidden controller pair");
      WaitFor(()=>a.Rtt(0)!="—"&&b.Rtt(1)!="—","live app latency on both lanes");
      var input=(InputBridge)Field(a,"input");
      Assert(input.KeyboardMouseEnabled && (bool)Field(input,"_testHooksActive") && !(bool)Field(input,"_listenerInstalled"),"simulated handoff enabled, clipboard off");
      Assert(!a.Visible&&!b.Visible&&!((NotifyIcon)Field(a,"tray")).Visible&&!((NotifyIcon)Field(b,"tray")).Visible,"no real trays/edges");
      Assert(input.PeerSide=="right"&&((InputBridge)Field(b,"input")).PeerSide=="left","mirrored edge assignment");
      var bridge=(FileBridge)Field(a,"files");
      string name=Path.Combine(root,"fixture.txt");
      File.WriteAllText(name,"link-session-callback");
      var sent=bridge.SendPathsAsync(new[]{name});
      WaitFor(()=>sent.IsCompleted,"file response via UI controller");
      sent.GetAwaiter().GetResult();
      Assert(File.ReadAllText(Path.Combine(root,"B","Inbox","fixture.txt"))=="link-session-callback","received file identical");
      b.Edit(s=>s.ReceiveFiles=false,false);
      Assert(!((FileBridge)Field(b,"files")).AcceptFiles,"receive disabled immediately");
      a.Edit(s=>s.Input=false,false);
      Assert(!(bool)Field(input,"_testHooksActive"),"disable listener");
      a.Pause();WaitFor(()=>!a.Online&&!b.Online,"pause ends both connections");
      WaitFor(()=>Field(b,"input")==null && Field(a,"input")==null,"both bridges released");
      a.Pause();SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());Invoke(a,"Connect");Invoke(b,"Connect");
      WaitFor(()=>a.Online&&b.Online,"resume pair");
      Assert(!((InputBridge)Field(a,"input")).KeyboardMouseEnabled&&!((FileBridge)Field(b,"files")).AcceptFiles,"disabled features remain off");
      a.Forget();WaitFor(()=>!a.Online&&!b.Online,"unpair disconnects");
      Assert(Settings.Load(Path.Combine(root,"A"))==null,"unpair removes local pairing");
      Invoke(b,"EndSession");
    }
    Console.WriteLine("TOTAL "+checks+" / hidden fixtures only");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
