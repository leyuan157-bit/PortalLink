using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;
using System.Text;
using Portal;
using System.Net;

class UiSmoke {
 static int tests=0;
 static void Check(bool ok,string title){if(!ok)throw new Exception(title);tests++;Console.WriteLine("PASS "+title);}
 static object Field(object o,string s){return o.GetType().GetField(s,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(o);}
 static void Run(object o,string name,params object[] args){o.GetType().GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(o,args);}
 static void Render(Form w,string folder,string file){
   IntPtr handle=w.Handle;typeof(Control).GetMethod("CreateControl",BindingFlags.Instance | BindingFlags.NonPublic,null,new[]{typeof(bool)},null).Invoke(w,new object[]{true});
   using(var bitmap=new Bitmap(w.Width,w.Height)){
     w.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
     bitmap.Save(Path.Combine(folder,file+".png"));
   }
 }
 [STAThread] public static int Main(string[] args){try{
    Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
    string dir=args[0],test=Path.Combine(dir,Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(test);
    var s=new Settings{InterfaceId=Guid.NewGuid(),Local="192.168.1.16",Remote="192.168.1.18",Left=true,PairCode="P1."+Crypto.Base64Url(Crypto.Random(32)),Speed=100,Input=true};
    Check(!Surface.SupportEnabled,"no donation entry without resource");
    Check(Settings.Load(test)==null,"virgin profile");
    s.Save(test);
    var stored=File.ReadAllBytes(Path.Combine(test,"settings.bin"));
    Check(!Encoding.ASCII.GetString(stored).Contains(s.PairCode),"key not present in plaintext");
    var restored=Settings.Load(test);
    Check(restored.PairCode==s.PairCode && restored.PeerSide=="right" && !restored.Clipboard && !restored.ReceiveFiles && !restored.LockTogether &&!restored.Desktop,"encrypted profile and opt in");
    var json=new System.Web.Script.Serialization.JavaScriptSerializer();
    var legacy=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(json.Serialize(s));
    Check(legacy.Remove("Vertical"),"fixture omits new axis setting");
    var oldBytes=Encoding.UTF8.GetBytes(json.Serialize(legacy));
    try{
        var blob=System.Security.Cryptography.ProtectedData.Protect(oldBytes,Encoding.ASCII.GetBytes("PortalLink-profile-1"),System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(test,"settings.bin"),blob);
        var prior=Settings.Load(test);
        Check(!prior.Vertical && prior.PeerSide=="right" && prior.PairCode==s.PairCode,"existing horizontal pairing stays valid");
    }finally{Array.Clear(oldBytes,0,oldBytes.Length);}
    var next=s.Copy();next.Left=false;next.Save(test);Check(Settings.Load(test).PeerSide=="left","second save and reversed direction");
    next.Vertical=true;next.Save(test);Check(Settings.Load(test).PeerSide=="top","lower PC persists upper peer");
    next.Left=true;next.Save(test);Check(Settings.Load(test).PeerSide=="bottom","upper PC persists lower peer");
    stored[stored.Length-3]^=1;File.WriteAllBytes(Path.Combine(test,"settings.bin"),stored);
    bool invalid=false;try{Settings.Load(test);}catch{invalid=true;}
    Check(invalid,"damaged profile rejected");s.Save(test);
    using(var wizard=new PairWizard(test)){
       var net=(Picker)Field(wizard,"networks");net.Items.Add("有线  ·  以太网  ·  192.168.1.16");net.SelectedIndex=0;
       Run(wizard,"SelectPosition",true);
       Render(wizard,dir,"horizontal");
       Check(((PositionButton)Field(wizard,"left")).Selected&&!((PositionButton)Field(wizard,"right")).Selected,"exclusive left position");
       Run(wizard,"SelectPosition",false);
       Check(!((PositionButton)Field(wizard,"left")).Selected&&((PositionButton)Field(wizard,"right")).Selected,"exclusive right position");
       Run(wizard,"ChoosePosition",false,true);
       Check(((PositionButton)Field(wizard,"bottom")).Selected&&!((PositionButton)Field(wizard,"right")).Selected,"lower position");
       Run(wizard,"ChoosePosition",true,true);
       Check(((PositionButton)Field(wizard,"top")).Selected && !((PositionButton)Field(wizard,"left")).Selected && !((PositionButton)Field(wizard,"bottom")).Selected,"upper position");
       Check(((Label)Field(wizard,"result")).Text.Contains("下方"),"show opposite role");
       Render(wizard,dir,"position");
       Run(wizard,"DisplayCode","23567891");
       Render(wizard,dir,"confirm");
       Check(!((CheckBox)Field(wizard,"clip")).Checked&&!((CheckBox)Field(wizard,"files")).Checked,"pair clipboard and auto receive off by default");
    }
    using(var popup=new ProgressPopup()){
       popup.UpdateProgress(new TransferProgress{Direction="send",FileName="旅行相册.zip",TotalBytes=100L*1048576,CompletedBytes=68L*1048576,BytesPerSecond=42L*1048576},"");
       Render(popup,dir,"progress");
    }
    using(var main=new PortalForm(test,s)){
       main.NetworkLabel="有线  ·  以太网  ·  192.168.1.16";
       using(var dashboard=new Dashboard(main)){
         main.settings.Vertical=true;dashboard.Sync();Render(dashboard,dir,"control");
         Check(((Label)Field(dashboard,"position")).Text.Contains("对方在下"),"panel shows top and bottom");main.settings.Vertical=false;dashboard.Sync();
         Check(main.settings.Input&&!main.settings.Paused,"options loaded");
         main.Pause();Check(main.settings.Paused && Settings.Load(test).Paused,"pause survives restart");
         main.Pause();Check(!Settings.Load(test).Paused,"resume");
         Check(!main.Online&&Field(main,"input")==null&&Field(main,"files")==null&&Field(main,"session")==null,"offline without bridges");
         Check(!((NotifyIcon)Field(main,"tray")).Visible,"tray remains invisible");
       }
       main.Forget();
       Check(main.Repair&&Settings.Load(test)==null,"forget retires profile");
    }
    Console.WriteLine("PASS "+tests+" checks without showing UI, sending packets, touching clipboard or hooking input.");return 0;
 }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}


