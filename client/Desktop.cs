using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
namespace Portal {
    internal sealed partial class PortalForm:Form {
        readonly string folder;
        internal Settings settings;
        readonly NotifyIcon tray=new NotifyIcon();
        readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer();
        readonly Stopwatch time=Stopwatch.StartNew();
        readonly ProgressPopup progressPopup=new ProgressPopup();
        TransferProgress latestProgress;
        bool hover,closing,dropBusy,sessionLocked,ordinary,connecting;
        double progress=-1;
        string message=""; DateTime until,next;int desktopAt,checkAt,epoch,attempts;
        LinkSession session;
        InputBridge input;
        ReceivePump pump;
        FileBridge files;
        PairedLock pairedLock;
        Dashboard panel;
        ToolStripMenuItem pause;
        CancellationTokenSource connectingTo;
        internal bool Repair;
        internal bool Online{get{return session!=null&&session.Alive;}}
        internal string StateText {
            get {
                if(settings.Paused)return "共享已暂停";
                if(Online)return ordinary?"已连接":"已连接 · 键鼠暂歇";
                return connecting?"正在连接对方":"等待对方上线";
            }
        }
        internal string StatusText{get{return DateTime.UtcNow<until?message:(Online?"拖动文件到屏幕彩条即可发送":"检查两边是否已打开 Link");}}
        internal string NetworkLabel="本地直连";
        internal string Rtt(int lane){int v=Online?session.Latency(lane):-1;return v<0?"—":v+" ms";}
        internal bool Transferring { get{return dropBusy || (files!=null && files.TransferActive);} }
        internal PortalForm(string dir,Settings s) {
            folder=dir;settings=s;
            Text="传送门 Link";FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;Icon=PortalIcons.Window;
            BackColor=Color.FromArgb(1,2,3);TransparencyKey=BackColor;DoubleBuffered=true;AllowDrop=true;
            StartPosition=FormStartPosition.Manual;PlaceEdge();
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开传送门 Link",null,delegate{ShowPanel();});
            menu.Items.Add("打开收件夹",null,delegate{OpenInbox();});
            menu.Items.Add(new ToolStripSeparator());
            pause=(ToolStripMenuItem)menu.Items.Add("暂停共享",null,delegate{Pause();});
            menu.Items.Add("立即收回键鼠    Ctrl + Alt + Esc",null,delegate{TakeBack();});
            menu.Items.Add("重新连接",null,delegate{Reconnect();});
            if(Surface.SupportEnabled)menu.Items.Add("支持作者",null,delegate{Surface.Support(this);});
            menu.Items.Add("隐私与权限",null,delegate{Surface.Privacy(this);});
            menu.Items.Add("退出传送门 Link",null,delegate{Close();});
            menu.Opening+=delegate{pause.Text=settings.Paused?"恢复共享":"暂停共享";};
            ContextMenuStrip=tray.ContextMenuStrip=menu;tray.Icon=PortalIcons.Small;
            tray.MouseDoubleClick+=delegate(object sender,MouseEventArgs e){if(e.Button==MouseButtons.Left)ShowPanel();};
            MouseEnter+=delegate{BeginHover(false);};MouseLeave+=delegate{if(!dragHover)EndHover();};
            DragEnter+=delegate(object o,DragEventArgs e){
                e.Effect=e.Data.GetDataPresent(DataFormats.FileDrop)&&Online&&ordinary&&!dropBusy?DragDropEffects.Copy:DragDropEffects.None;
                BeginHover(true);
            };
            DragLeave+=delegate{EndHover();};
            DragDrop+=Drop;
            tick.Interval=33;tick.Tick+=delegate{RefreshState();};
            Shown+=delegate{
                StartEdgeDock();SystemEvents.SessionSwitch+=SessionSwitch;tray.Visible=true;next=DateTime.MinValue;
                tick.Start();RefreshState();ShowPanel();
            };
        }
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);EdgePainter.Draw(e.Graphics,Width,Height,time.Elapsed.TotalSeconds,hover,progress,Online,settings.Vertical,settings.PeerSide=="top"||settings.PeerSide=="left");
        }
        void UpdateProgressPopup(){
            if(closing||!hover||yieldingEdge||sessionLocked){progressPopup.Hide();return;}
            if(!PopupReady(dragHover,unchecked(Environment.TickCount-hoverAt)))return;
            if(!dragHover&&!Bounds.Contains(Cursor.Position)){EndHover();return;}
            progressPopup.UpdateProgress(dragHover?null:latestProgress,Online?StatusText:StateText);
            Rectangle a=Screen.FromControl(this).WorkingArea;
            Point mouse=Cursor.Position;
            int x=settings.Vertical ? mouse.X-progressPopup.Width/2 :
                (settings.PeerSide=="left"?Right+10:Left-progressPopup.Width-10);
            int y=settings.Vertical ? (settings.PeerSide=="top"?Bottom+10:Top-progressPopup.Height-10) : mouse.Y-35;
            progressPopup.Location=new Point(Math.Max(a.Left,Math.Min(x,a.Right-progressPopup.Width)),
                Math.Max(a.Top,Math.Min(y,a.Bottom-progressPopup.Height)));
            if(!progressPopup.Visible)progressPopup.Show(this);
        }
        async void Drop(object sender,DragEventArgs e){
            EndHover();
            if(dropBusy||!Online||!ordinary||files==null)return;
            var current=files;
            dropBusy=true;
            try{
                var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(paths!=null)await current.SendPathsAsync(paths);
            }catch(Exception ex){if(current==files)Status("发送失败 · "+ex.Message,true);}
            finally{if(current==files){dropBusy=false;progress=-1;}}
        }
        void ShowPanel(){
            if(closing||sessionLocked)return;
            if(panel==null||panel.IsDisposed)panel=new Dashboard(this);
            panel.Sync();if(!panel.Visible)panel.Show();panel.Activate();
        }
        internal void OpenInbox(){
            try{
                Directory.CreateDirectory(settings.Inbox);
                Process.Start(new ProcessStartInfo("explorer.exe","\""+settings.Inbox+"\""){UseShellExecute=true});
            }catch{Status("请检查收件夹权限",true);}
        }
        void Post(Action action){
            if(closing||IsDisposed)return;
            try{BeginInvoke((Action)delegate{if(!closing&&!IsDisposed)action();});}catch(InvalidOperationException){}
        }
        void Status(string text,bool alert=false){
            message=text;until=DateTime.UtcNow.AddSeconds(6);
            if(alert&&tray.Visible&&!sessionLocked)tray.ShowBalloonTip(3000,"传送门 Link",text,ToolTipIcon.Info);
        }
        void SessionSwitch(object o,SessionSwitchEventArgs e){
            if(e.Reason!=SessionSwitchReason.SessionLock && e.Reason!=SessionSwitchReason.SessionUnlock)return;
            bool locked=e.Reason==SessionSwitchReason.SessionLock;
            Post(delegate{
                sessionLocked=locked;RefreshDesktop(true);Options();EndHover();
                if(pairedLock!=null)pairedLock.SessionChanged(locked);
            });
        }
        void RefreshDesktop(bool force){
            int now=Environment.TickCount;
            if(!force && unchecked(now-desktopAt)<70)return;desktopAt=now;
            bool available=!sessionLocked&&InteractiveDesktopState.Read()==InteractiveDesktopKind.CurrentUserDefault;
            if(ordinary!=available){ordinary=available;Options();}
        }
        void RefreshState(){
            if(closing)return;
            TickEdge();RefreshDesktop(false);
            int now=Environment.TickCount;
            if(checkAt==0||unchecked(now-checkAt)>2500){
                checkAt=now;
                if(Program.PersonalRunning()){Close();return;}
            }
            if(!settings.Paused&&!connecting&&!Online&&DateTime.UtcNow>=next)Connect();
            string t="传送门 Link · "+StateText+(Online?"\n键鼠 "+Rtt(0)+"   文件 "+Rtt(1):"");
            if(tray.Text!=t)tray.Text=t;
        }
        void Options(){
            bool allow=Online&&ordinary&&!settings.Paused;
            if(input!=null){
                input.PeerSide=settings.PeerSide;
                input.LockTogetherEnabled=settings.Input&&settings.LockTogether;
                input.MouseSpeedMultiplier=settings.Speed/100d;
                input.KeyboardMouseEnabled=allow&&settings.Input;
                input.ClipboardEnabled=allow&&settings.Clipboard;
            }
            if(files!=null)files.AcceptFiles=allow&&settings.ReceiveFiles;
        }
        async void Connect(){
            EndSession();
            int id=epoch;
            connecting=true;
            var stop=connectingTo=new CancellationTokenSource();
            var snapshot=settings.Copy();
            try{
                var card=await Task.Run(()=>snapshot.Network());
                if(id!=epoch||closing)return;
                if(card==null){attempts=0;NetworkLabel="所选网卡不可用，请插线或切换网络";return;}
                bool rediscover=(attempts++%2)==1;NetworkLabel=card.Label;
                IPAddress peer;IPAddress.TryParse(snapshot.Remote,out peer);
                var ready=await Task.Run(()=>LinkSession.Open(card,snapshot.Left,snapshot.PairCode,rediscover?null:peer,stop.Token));
                if(id!=epoch||closing||settings.Paused){ready.Dispose();return;}
                session=ready;
                if(settings.Remote!=ready.Peer.ToString()||settings.Local!=card.Address.ToString()){
                    settings.Remote=ready.Peer.ToString();settings.Local=card.Address.ToString();
                    try {settings.Save(folder);}catch{Status("新地址未保存，下次启动会重新发现");}
                }
                Attach(ready,id);attempts=0;
                Status("已验证对方 · "+NetworkLabel);
            }catch(Exception ex){
                if(id==epoch&&!closing){
                    if(session!=null)EndSession();
                    Status(ex is UnauthorizedAccessException?"无法访问本地收件夹":"等待另一台电脑，稍后自动重试");
                }
            }finally{
                if(connectingTo==stop)connectingTo=null;
                stop.Dispose();
                if(id==epoch){connecting=false;next=DateTime.UtcNow.AddSeconds(1);}
            }
        }
        async void Send(LinkSession s,byte[] data){
            try{await s.SendInput(data).ConfigureAwait(false);}catch{s.Fail();}
        }
        [DllImport("user32.dll",SetLastError=true)]static extern bool LockWorkStation();
        void Attach(LinkSession s,int id){
            var f=files=new FileBridge(s.SendFile,settings.Inbox,true){AcceptFiles=false};
            f.PeerReady=()=>s.Alive;
            f.Status+=text=>Post(delegate{if(id==epoch)Status(text);});
            f.Progress+=value=>Post(delegate{if(id==epoch)progress=value;});
            f.DetailedProgress+=p=>Post(delegate{if(id==epoch)latestProgress=p;});
            f.FileReceived+=path=>Post(delegate{if(id==epoch){progress=-1;Status("已收到文件 · "+Path.GetFileName(path),true);}});
            var keyboard=input=new InputBridge(this,b=>Send(s,b));
            var locks=pairedLock=new PairedLock(()=>id==epoch&&s.Alive&&settings.Input&&settings.LockTogether,
                b=>Send(s,b),delegate{if(id==epoch&&!sessionLocked){TakeBack();LockWorkStation();}});
            locks.InitializeSession(sessionLocked);
            keyboard.LockTogetherRequested+=delegate{Post(delegate{if(id==epoch&&!sessionLocked)locks.LocalShortcut();});};
            keyboard.Status+=text=>Post(delegate{if(id==epoch)Status(text);});
            s.Lost+=delegate{Post(delegate{if(epoch==id){EndSession();Status("连接中断，已收回键鼠");}});};
            var receive=pump=new ReceivePump(a=>Post(a),delegate(byte[] b){
                if(id!=epoch||!s.Alive||closing||settings.Paused)return;
                RefreshDesktop(false);
                if(!ordinary)return;
                if(b[0]==0x23){if(settings.LockTogether&&settings.Input)locks.Receive(b);return;}
                keyboard.Receive(b);
            },s.Fail);
            RefreshDesktop(true);Options();keyboard.PeerReady=true;
            s.Start(receive.Enqueue,f.ReceiveAsync);
        }
        void EndSession(){
            epoch++;connecting=false;next=DateTime.UtcNow.AddMilliseconds(700);
            if(connectingTo!=null){connectingTo.Cancel();connectingTo=null;}
            if(pump!=null){pump.Dispose();pump=null;}
            if(input!=null){
                input.PeerReady=false;input.Dispose();input=null;
            }
            if(files!=null){files.AcceptFiles=false;files.Dispose();files=null;}
            if(session!=null){session.Dispose();session=null;}
            pairedLock=null;progress=-1;latestProgress=null;dropBusy=false;
        }
        internal void TakeBack(){if(input!=null)input.ReleaseControl();}
        internal bool Edit(Action<Settings> update,bool restart){
            var copy=settings.Copy();update(copy);
            try{copy.Save(folder);}
            catch{if(panel!=null&&!panel.IsDisposed)panel.Sync();Status("无法保存设置，请检查用户目录",true);return false;}
            settings=copy;
            if(restart){EndSession();PlaceEdge();attempts=0;next=DateTime.MinValue;}
            else Options();
            if(panel!=null&&!panel.IsDisposed)panel.Sync();
            return true;
        }
        internal void Pause(){
            if(Transferring&&MessageBox.Show("暂停会中断文件传输，继续吗？","传送门 Link",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            if(!Edit(s=>s.Paused=!s.Paused,true)){EndSession();settings.Paused=true;}
            Status(settings.Paused?"已暂停所有共享":"正在恢复连接");
        }
        internal void Reconnect(){
            if(Transferring){Status("请等文件传输结束后再切换网络",true);return;}
            Edit(s=>s.Paused=false,true);
        }
        internal void Forget(){
            EndSession();settings.Paused=true;
            try {Settings.Forget(folder);}
            catch{Status("无法移除配对记录，请检查本机权限",true);return;}
            Repair=true;Close();
        }
        protected override void OnFormClosing(FormClosingEventArgs e){
            closing=true;SystemEvents.SessionSwitch-=SessionSwitch;tick.Stop();StopEdgeDock();EndSession();
            if(panel!=null&&!panel.IsDisposed)panel.Dispose();
            tray.Visible=false;tray.Dispose();progressPopup.Dispose();tick.Dispose();base.OnFormClosing(e);
        }
    }
}

