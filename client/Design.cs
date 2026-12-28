using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace Portal {
    internal class Surface : LinkWindow {
        internal static readonly Color Night=Ink.Cloud, PanelColor=Color.White,
            TextColor=Ink.Title,Dim=Ink.Muted,Mint=Ink.Blue,Lilac=Ink.Blue,Amber=Color.FromArgb(161,87,20);
        protected override void OnPaintBackground(PaintEventArgs e){
            base.OnPaintBackground(e);
            Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
            if(scale<=0)return;
            g.TranslateTransform(BodyOrigin.X,BodyOrigin.Y);
        }
        internal float scale;
        internal int U(int n){return (int)Math.Round(n*scale);}
        internal Rectangle R(int x,int y,int w,int h){return new Rectangle(U(x),U(y),U(w),U(h));}
        internal Font Face(float n,bool bold){return new Font("Microsoft YaHei UI",n*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
        internal Surface(string title,int width,int height){
            Text=title+"  ·  传送门 Link";Icon=PortalIcons.Window;StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.None;AutoScaleMode=AutoScaleMode.None;
            Rectangle screen=Screen.PrimaryScreen.WorkingArea;
            using(Graphics g=Graphics.FromHwnd(IntPtr.Zero))scale=Math.Min(g.DpiX/96f,Math.Min((screen.Width-24f)/width,(screen.Height-56f)/height));
            scale=Math.Max(.76f,scale);
            ClientSize=new Size(U(width),U(height));BackColor=Night;ForeColor=TextColor;Font=Face(14,false);DoubleBuffered=true;
            SetFrame(scale,PortalIcons.Large,"0.3.2");
        }
        internal Label L(string t,int x,int y,int w,int h,int size,Color color,bool bold){
            var c=new Label{BackColor=Color.Transparent,Text=t,Bounds=R(x,y,w,h),Font=Face(size,bold),ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
            Controls.Add(c);return c;
        }
        internal Button B(string t,int x,int y,int w,int h,bool primary,EventHandler click){
            var c=new LinkButton{Primary=primary,Text=t,Bounds=R(x,y,w,h),Font=Face(15,primary),FlatStyle=FlatStyle.Flat,BackColor=primary?Mint:PanelColor,
                ForeColor=primary?Night:TextColor,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
            c.FlatAppearance.BorderSize=0;c.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(146,246,224):Color.FromArgb(45,59,87);
            if(click!=null)c.Click+=click;
            Controls.Add(c);return c;
        }
        internal CheckBox Check(string t,int x,int y,int w,bool value){
            var c=new SwitchLine{BackColor=Color.Transparent,Text=t,Bounds=R(x,y,w,31),Font=Face(14,false),ForeColor=TextColor,Checked=value,Cursor=Cursors.Hand};
            Controls.Add(c);return c;
        }
        internal Picker Choices(int x,int y,int w){
            var c=new Picker{Bounds=R(x,y-3,w,34),Font=Face(15,false),Padding=new Padding(U(7),0,U(25),0)};
            Controls.Add(c);return c;
        }
        internal void Notice(string s){MessageBox.Show(this,s,"传送门 Link",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        internal bool Yes(string s){return MessageBox.Show(this,s,"传送门 Link",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;}
        internal static void Help(IWin32Window owner){
            MessageBox.Show(owner,"打开两台电脑上的 Link，按摆放位置选一左一右或一上一下，使用同一可互访的局域网，或用独立网线连接两端的空闲网口。插线后可等待 Windows 自动分配地址，再刷新列表。\r\n\r\n只在信任且获准的网络上使用。若 Windows 询问联网权限，请按所在网络的规定处理。设备隔离或策略可能阻止发现或连接。发现失败时，可在右边或下方电脑输入左边或上方电脑所选网卡的 IPv4。无需关闭防火墙。\r\n\r\n两边必须核对相同的 8 位数字。配对后对方可使用你允许的功能。若有陌生请求或数字不同请取消。数字无需告知任何人。托盘可暂停，双击打开面板可解除配对，紧急收回键鼠按 Ctrl + Alt + Esc。","连接帮助",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        internal static void Privacy(IWin32Window owner) {
            MessageBox.Show(owner,"Link 只通过选中的本地网络发现设备并与已确认的电脑通信。不接入云中转或统计服务。设备地址、配对密钥和偏好由 Windows 当前账户加密保存在本机。解除配对可移除当前配置，收到的文件会保留。\r\n\r\n开启键鼠共享后，程序监听键鼠以判断跨屏，跨屏时会把输入发送给对方。仅适用于普通解锁桌面，请勿在不可信电脑上使用。\r\n\r\n剪贴板同步涵盖新复制的文本和小图片。已标记私密的内容会跳过，未标记的密码也可能同步。开启文件接收后，对方可直接发送文件，无需逐个确认。程序不会自动打开收到的文件。\r\n\r\n关闭面板后依然在托盘运行。右击托盘图标可暂停、查看状态或退出。\r\n\r\n传送门 Link · GNU GPL v3.0（仅此版本）。本程序不提供担保。许可全文和对应源代码见发行包。","隐私与权限",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        // Optional, local-only, build-time resource. A missing image never
        // creates a button, link or request. Nothing is read from user folders.
        internal static bool SupportEnabled{ get{return typeof(Surface).Assembly.GetManifestResourceInfo("PortalLink.Support")!=null;} }
        internal static void Support(IWin32Window owner){
            if(!SupportEnabled)return;
            using(Stream stream=typeof(Surface).Assembly.GetManifestResourceStream("PortalLink.Support"))
            using(Image qr=Image.FromStream(stream))
            using(var f=new Surface("支持作者",424,518)){
                f.L("请作者喝杯咖啡",32,82,364,40,22,TextColor,true);
                f.L("完全自愿。所有功能均免费开放。",32,123,364,33,14,Dim,false);
                f.Controls.Add(new PictureBox{Bounds=f.R(75,171,274,274),BackColor=Color.White,Image=qr,SizeMode=PictureBoxSizeMode.Zoom});
                f.B("关闭",32,461,360,39,false,delegate{f.Close();});f.ShowDialog(owner);
            }
        }
    }
}


