using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Portal {
    internal static class Program {
        internal static bool PersonalRunning() {
            foreach(string n in new[]{"Portal","PortalInput"}){
                foreach(Process process in Process.GetProcessesByName(n))using(process)
                    try{ if(process.SessionId==Process.GetCurrentProcess().SessionId)return true; }catch{return true;}
            }
            return false;
        }
        [STAThread] static void Main() {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using(var only=new Mutex(true,@"Local\PortalLink-Desktop-030",out first))try {
                if(!first){ MessageBox.Show("传送门 Link 已在运行。双击托盘图标打开面板。","传送门 Link");return; }
                using(var user=WindowsIdentity.GetCurrent())
                    if(!InteractiveDesktopState.IsOrdinaryUserProcess()||new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)){
                        MessageBox.Show("请退出后，从普通 Windows 登录桌面启动传送门 Link。","传送门 Link");return;
                    }
                if(PersonalRunning()){MessageBox.Show("发现另一套传送门正在运行。为避免抢占键鼠，本次不启动 Link。现有程序将保持运行。","传送门 Link");return;}
                string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PortalLink");
                Settings profile;
                try{profile=Settings.Load(folder);}
                catch{
                    if(MessageBox.Show("无法读取本机 Link 配对。要保留失效记录并重新配对吗？","传送门 Link",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    Settings.Retire(folder);profile=null;
                }
                do{
                    if(profile==null)using(var wizard=new PairWizard(folder)){
                        if(wizard.ShowDialog()!=DialogResult.OK)return;
                        profile=wizard.Result;
                    }
                    if(profile==null || PersonalRunning())return;
                    using(var main=new PortalForm(folder,profile)){
                        Application.Run(main);
                        if(!main.Repair)break;
                    }
                    profile=null;
                }while(true);
            }catch(Exception ex){
                MessageBox.Show("未能启动传送门 Link。请检查当前用户的应用目录及网络权限。\r\n"+ex.GetType().Name,"传送门 Link");
            }
        }
    }

    internal sealed class Settings {
        public string PairCode{get;set;}
        // Left also identifies the listening peer (the upper PC for stacked screens).
        public bool Left{get;set;}
        public bool Vertical{get;set;}
        public Guid InterfaceId{get;set;}
        public string Local{get;set;}
        public string Remote{get;set;}
        public bool Input{get;set;}
        public bool Clipboard{get;set;}
        public bool ReceiveFiles{get;set;}
        public bool LockTogether{get;set;}
        public bool Paused{get;set;}
        public int Speed{get;set;}
        public bool Desktop{get;set;}
        internal string PeerSide {get{return Vertical?(Left?"bottom":"top"):(Left?"right":"left");}}
        internal string Inbox {
            get {
                string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if(!Path.IsPathRooted(desktop)||desktop.StartsWith(@"\\"))throw new IOException("需要本地桌面目录");
                return Desktop?desktop:Path.Combine(desktop,"传送门收件箱");
            }
        }
        internal Settings Copy(){return (Settings)MemberwiseClone();}
        internal LinkNic Network(){
            LinkNic first=null;
            foreach(LinkNic n in LinkNic.List())if(n.Id==InterfaceId){
                if(n.Address.ToString()==Local)return n;
                if(first==null)first=n;
            }
            return first;
        }
        static string FileName(string folder){
            if(!Path.IsPathRooted(folder)||folder.StartsWith(@"\\"))throw new IOException();
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,"settings.bin");
            if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0||
                (File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0))throw new IOException();
            return file;
        }
        internal static void Retire(string folder){
            string file=FileName(folder);
            File.Move(file,file+"."+Guid.NewGuid().ToString("N")+".bak");
        }
        internal static void Forget(string folder){File.Delete(FileName(folder));}
        internal static void Validate(Settings s) {
            IPAddress ip;
            if(s==null || s.InterfaceId==Guid.Empty || s.Speed<25 || s.Speed>300 ||
                !IPAddress.TryParse(s.Remote,out ip)||!IPAddress.TryParse(s.Local,out ip)||
                s.PairCode==null||s.PairCode.Length!=46)throw new InvalidDataException();
            byte[] bytes=PortalTransport.ParsePairCode(s.PairCode);Array.Clear(bytes,0,bytes.Length);
        }
        static byte[] Purpose{get{return Encoding.ASCII.GetBytes("PortalLink-profile-1");}}
        internal static Settings Load(string folder) {
            string file=FileName(folder);
            if(!File.Exists(file))return null;
            if(new FileInfo(file).Length>32768)throw new InvalidDataException();
            var raw=ProtectedData.Unprotect(File.ReadAllBytes(file),Purpose,DataProtectionScope.CurrentUser);
            try{var s=new JavaScriptSerializer().Deserialize<Settings>(Encoding.UTF8.GetString(raw));Validate(s);return s;}
            finally{Array.Clear(raw,0,raw.Length);}
        }
        internal void Save(string folder) {
            Validate(this);
            string file=FileName(folder),tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            var raw=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
            bool made=false;
            try{
                byte[] blob=ProtectedData.Protect(raw,Purpose,DataProtectionScope.CurrentUser);
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    made=true; f.Write(blob,0,blob.Length);f.Flush(true);
                }
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
                made=false;
            }finally{Array.Clear(raw,0,raw.Length);if(made)try{File.Delete(tmp);}catch{}}
        }
    }
}
