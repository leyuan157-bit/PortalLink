using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
namespace Portal{
    internal sealed class Dashboard:Surface{
        readonly PortalForm device;
        readonly Label state,network,keys,files,status,position;
        readonly CheckBox input,clipboard,receive,together,desktop;
        readonly Picker speed;
        readonly Button pause;
        readonly Timer refresh=new Timer{Interval=350};
        bool busy;
        internal Dashboard(PortalForm owner):base("连接面板",616,653){
            device=owner;
            state=L("",28,83,350,44,25,Mint,true);
            position=L("",370,84,218,40,15,Lilac,true);position.TextAlign=ContentAlignment.MiddleRight;
            network=L("",29,126,558,35,14,Dim,false);
            keys=L("",59,173,234,59,16,Mint,true);
            files=L("",348,173,231,59,16,Ink.Aqua,true);
            foreach(var v in new[]{keys,files}){v.BackColor=Color.Transparent;v.TextAlign=ContentAlignment.MiddleCenter;}
            status=L("",29,237,560,40,14,Dim,false);
            input=Check("共享键盘和鼠标",44,286,235,false);
            L("本机指针速度",315,285,145,31,14,Dim,false);
            speed=Choices(452,287,117);
            foreach(int value in new[]{50,65,80,90,100,110,125,150,200})speed.Items.Add(value+"%");
            clipboard=Check("同步剪贴板",44,329,235,false);
            together=Check("同步锁屏",315,329,255,false);
            receive=Check("接收配对电脑的文件",44,372,254,false);
            desktop=Check("直接放到桌面",315,372,254,false);
            L("剪贴板仅同步新复制的文本和小图片。未标记的密码也可能同步。\r\n只在普通解锁桌面共享。按 Ctrl + Alt + Esc 可立即收回键鼠。",44,409,534,57,13,Dim,false);
            pause=B("暂停共享",28,479,177,45,true,delegate{device.Pause();});
            B("打开收件夹",218,479,177,45,false,delegate{device.OpenInbox();});
            B("更换网络",408,479,180,45,false,delegate{ChangeNetwork();});
            B("重新连接",28,537,127,38,false,delegate{device.Reconnect();});
            B("解除配对",166,537,127,38,false,delegate{
                if(Yes("解除这台电脑的配对并停止共享？重新连接时，两台电脑都需要重新确认。已收到的文件会保留。"))device.Forget();
            });
            B("隐私与权限",304,537,140,38,false,delegate{Privacy(this);});
            B("退出程序",455,537,133,38,false,delegate{device.Close();});
            L("关掉面板后，程序继续在托盘运行。",29,594,377,35,13,Dim,false);
            B("连接帮助",461,593,127,35,false,delegate{Help(this);});
            if(SupportEnabled)B("支持作者",341,593,112,35,false,delegate{Support(this);});
            input.CheckedChanged+=delegate{if(!busy)device.Edit(s=>{s.Input=input.Checked;if(!s.Input)s.LockTogether=false;},false);};
            clipboard.CheckedChanged+=delegate{if(!busy)device.Edit(s=>s.Clipboard=clipboard.Checked,false);};
            receive.CheckedChanged+=delegate{if(!busy)device.Edit(s=>s.ReceiveFiles=receive.Checked,false);};
            together.CheckedChanged+=delegate{if(!busy)device.Edit(s=>s.LockTogether=together.Checked,false);};
            desktop.CheckedChanged+=delegate{
                if(busy)return;
                if(device.Transferring){Notice("请等待文件传完再更改收件位置。");Sync();return;}
                device.Edit(s=>s.Desktop=desktop.Checked,true);
            };
            speed.SelectedIndexChanged+=delegate{
                if(!busy&&speed.SelectedIndex>=0)device.Edit(s=>s.Speed=Int32.Parse(speed.Text.TrimEnd('%')),false);
            };
            refresh.Tick+=delegate{UpdateLive();};
            VisibleChanged+=delegate{refresh.Enabled=Visible;};Disposed+=delegate{refresh.Dispose();};
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            base.OnPaintBackground(e);
            if(scale<=0)return;
            Graphics g=e.Graphics;
            Ink.Fill(g,R(28,173,271,59),U(13),Ink.Pale,Ink.Line,0);
            Ink.Fill(g,R(316,173,272,59),U(13),Color.FromArgb(218,244,241),Ink.Line,0);
            Ink.Fill(g,R(28,274,560,194),U(15),Color.White,Ink.Line,1);
            using(var p=new Pen(Ink.Line,scale))g.DrawLine(p,U(44),U(408),U(568),U(408));
            using(var p=new Pen(Ink.Blue,2*scale)){
                g.DrawLines(p,new Point[]{new Point(U(51),U(204)),new Point(U(58),U(204)),new Point(U(62),U(194)),new Point(U(69),U(212)),new Point(U(73),U(202)),new Point(U(79),U(202))});
            }
            using(var p=new Pen(Ink.Aqua,2*scale)){
                g.DrawPolygon(p,new Point[]{new Point(U(342),U(194)),new Point(U(351),U(194)),new Point(U(354),U(197)),new Point(U(364),U(197)),new Point(U(364),U(212)),new Point(U(342),U(212))});
                g.DrawLine(p,U(342),U(202),U(364),U(202));
            }
        }
        internal void Sync(){
            busy=true;
            var s=device.settings;
            position.Text=s.Vertical?(s.Left?"本机在上  ↓  对方在下":"本机在下  ↑  对方在上"):(s.Left?"本机在左  →  对方在右":"本机在右  ←  对方在左");
            input.Checked=s.Input;clipboard.Checked=s.Clipboard;receive.Checked=s.ReceiveFiles;
            together.Checked=s.LockTogether;together.Enabled=s.Input;desktop.Checked=s.Desktop;speed.SelectedItem=s.Speed+"%";
            pause.Text=s.Paused?"恢复共享":"暂停共享";
            UpdateLive();busy=false;
        }
        void UpdateLive(){
            state.Text=device.StateText;state.ForeColor=device.Online?Ink.Aqua:Mint;
            network.Text=device.NetworkLabel+(device.Online?"   ↔   "+device.settings.Remote:"");
            keys.Text="键鼠往返     "+device.Rtt(0);files.Text="文件往返     "+device.Rtt(1);
            status.Text=device.settings.Paused?"已停止连接和全部共享，恢复后将重新验证对方。":device.StatusText;
        }
        void ChangeNetwork(){
            if(device.Transferring){Notice("请等文件传完再切换网络。");return;}
            using(var pick=new Surface("切换网络",546,368)){
                pick.L("选择本机网卡",26,84,474,45,22,TextColor,true);
                pick.L("另一台也要选择对应的网络。当前配对会保留。",26,130,486,36,14,Dim,false);
                var list=pick.Choices(27,182,492);
                try{foreach(var c in LinkNic.List())list.Items.Add(c);}catch{}
                if(list.Items.Count>0)list.SelectedIndex=0;
                foreach(LinkNic card in list.Items)if(card.Id==device.settings.InterfaceId&&card.Address.ToString()==device.settings.Local)list.SelectedItem=card;
                pick.L("切换前请将鼠标移回本机。调整屏幕位置需重新配对。",25,220,501,49,13,Dim,false);
                pick.B("取消",27,288,136,46,false,delegate{pick.Close();});
                pick.B("使用这个网络",174,288,345,46,true,delegate{
                    var card=list.SelectedItem as LinkNic;if(card==null){pick.Notice("没有可用网卡，请连接网络后重新打开。");return;}
                    if(device.Transferring){pick.Notice("请等文件传完再切换网络。");return;}
                    device.TakeBack();if(device.Edit(s=>{s.InterfaceId=card.Id;s.Local=card.Address.ToString();},true))pick.Close();
                });
                pick.ShowDialog(this);
            }
        }
    }
}

