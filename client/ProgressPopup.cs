using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
namespace Portal {
    internal sealed class ProgressPopup:Form {
        TransferProgress snapshot;string state;
        readonly float scale;
        public ProgressPopup(){
            FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;DoubleBuffered=true;
            AutoScaleMode=AutoScaleMode.None;
            using(Graphics g=Graphics.FromHwnd(IntPtr.Zero))scale=g.DpiX/96f;
            ClientSize=new Size((int)(322*scale),(int)(135*scale));
            BackColor=Color.White;
            using(var path=Ink.Box(0,0,Width,Height,15*scale))Region=new Region(path);
        }
        protected override bool ShowWithoutActivation{get{return true;}}
        protected override CreateParams CreateParams{get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x00000080;return p;}}
        public void UpdateProgress(TransferProgress value,string status){
            if(Object.ReferenceEquals(snapshot,value)&&state==status)return;
            snapshot=value;state=status;Invalidate();
        }
        static void Draw(Graphics g,string text,Rectangle rect,int px,Color color,bool bold,bool right){
            using(var f=new Font("Microsoft YaHei UI",px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(color))
            using(var fmt=new StringFormat {Alignment=right?StringAlignment.Far:StringAlignment.Near,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                g.DrawString(text,f,b,rect,fmt);
        }
        protected override void OnPaint(PaintEventArgs e){
            Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(scale,scale);
            Ink.Fill(g,new RectangleF(1,1,320,133),14,Color.White,Ink.Line,1);
            string heading=snapshot==null?"传送门  Link":snapshot.Complete?"已送达":snapshot.Direction=="send"?"正在发送":"正在接收";
            Draw(g,heading,new Rectangle(16,13,202,29),16,Ink.Title,true,false);
            Draw(g,snapshot==null?state:snapshot.FileName,new Rectangle(16,44,289,25),14,Ink.Muted,false,false);
            if(snapshot==null){
                Ink.Blend(g,new RectangleF(18,79,285,3),1.5f,Ink.Blue,Color.FromArgb(59,197,185));
                Draw(g,"松开文件，发送到对方的收件夹",new Rectangle(16,94,289,26),13,Ink.Blue,false,false);return;
            }
            double progress=snapshot.Complete?1:snapshot.TotalBytes>0?(double)snapshot.CompletedBytes/snapshot.TotalBytes:0;
            progress=Math.Min(1,Math.Max(0,progress));
            Draw(g,(progress*100).ToString("0")+"%",new Rectangle(196,13,109,30),16,Ink.Blue,true,true);
            Ink.Fill(g,new RectangleF(18,75,285,8),4,Ink.Pale,Ink.Pale,0);
            if(progress>0)Ink.Blend(g,new RectangleF(18,75,Math.Max(3,285*(float)progress),8),4,Ink.Blue,Color.FromArgb(57,183,188));
            Draw(g,Format(snapshot.CompletedBytes)+"  /  "+Format(snapshot.TotalBytes),new Rectangle(16,95,185,24),12,Ink.Muted,false,false);
            if(!snapshot.Complete)Draw(g,Format((long)snapshot.BytesPerSecond)+"/秒",new Rectangle(200,95,105,24),12,Ink.Aqua,true,true);
        }
        static string Format(long n){
            if(n>=1073741824L)return (n/1073741824d).ToString("0.00")+" GiB";
            if(n>=1048576)return (n/1048576d).ToString("0.0")+" MiB";
            if(n>=1024)return (n/1024d).ToString("0.0")+" KiB";
            return n+" B";
        }
        protected override void Dispose(bool disposing){
            if(disposing&&Region!=null){var old=Region;Region=null;old.Dispose();}
            base.Dispose(disposing);
        }
    }
}