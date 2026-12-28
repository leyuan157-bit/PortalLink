using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Compiled into both the bootstrapper and the client. Only the visible
// windows derive from this class. The six-pixel edge has its own lifetime.
internal class LinkWindow : Form {
    const int Caption=2;
    const int HitTest=0x84, NonClientDoubleClick=0xA3, MinMaxInfo=0x24;
    static readonly Color Ink=Color.FromArgb(23,37,65), Blue=Color.FromArgb(73,86,208);
    readonly ToolTip hints=new ToolTip{InitialDelay=500,ReshowDelay=100};
    readonly CaptionButton[] buttons=new CaptionButton[3];
    float factor;
    Icon mark;
    string tag;
    Size design;
    bool arranging,wasZoomed;
    protected Point BodyOrigin { get;private set; }
    int Px(float n){return (int)Math.Round(n*factor);}
    protected LinkWindow(){
        FormBorderStyle=FormBorderStyle.None;
        MinimizeBox=true;MaximizeBox=true;
        DoubleBuffered=true;ResizeRedraw=true;
    }
    protected override CreateParams CreateParams {
        get {
            var cp=base.CreateParams;
            // System menu and taskbar commands are available without a native caption.
            cp.Style=(cp.Style & ~0x00c40000)|0x000b0000;
            cp.ClassStyle|=0x0008;
            return cp;
        }
    }
    protected void SetFrame(float scale,Icon icon,string version){
        design=ClientSize;
        mark=icon;tag="v"+version;factor=scale;
        string[] names={"Minimize","Maximize","Close"};
        string[] labels={"最小化","最大化","关闭"};
        for(int i=0;i<3;i++){
            var b=buttons[i]=new CaptionButton(i);
            b.Name="Caption"+names[i];b.AccessibleName=labels[i];
            hints.SetToolTip(b,labels[i]);Controls.Add(b);
        }
        buttons[0].Click+=delegate {WindowState=FormWindowState.Minimized;};
        buttons[1].Click+=delegate {ToggleSize();};
        buttons[2].Click+=delegate {Close();};
        ArrangeFrame();
    }
    void ToggleSize(){
        WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
    }
    protected override void OnClientSizeChanged(EventArgs e){
        base.OnClientSizeChanged(e);
        if(buttons!=null && buttons[2]!=null)ArrangeFrame();
    }
    void ArrangeFrame(){
        if(arranging||IsDisposed||Disposing||WindowState==FormWindowState.Minimized||ClientSize.Width<1)return;
        arranging=true;
        SuspendLayout();
        try{
            int w=ClientSize.Width,h=ClientSize.Height;
            Point origin=new Point(Math.Max(0,(w-design.Width)/2),Math.Max(0,(h-design.Height)/2));
            int dx=origin.X-BodyOrigin.X,dy=origin.Y-BodyOrigin.Y;
            BodyOrigin=origin;
            if(dx!=0||dy!=0){
                foreach(Control c in Controls)
                    if(!(c is CaptionButton))c.Location=new Point(c.Left+dx,c.Top+dy);
            }
            for(int i=0;i<3;i++)
                buttons[i].Bounds=new Rectangle(w-Px(20+(2-i)*42+36),Px(14),Px(36),Px(34));
            bool zoomed=WindowState==FormWindowState.Maximized;
            if(zoomed!=wasZoomed){
                wasZoomed=zoomed;
                buttons[1].Zoomed=zoomed;buttons[1].Invalidate();
                buttons[1].AccessibleName=zoomed?"还原":"最大化";
                hints.SetToolTip(buttons[1],buttons[1].AccessibleName);
            }
        }finally{ResumeLayout(false);arranging=false;}
        Invalidate(true);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {internal Point Reserved,MaxSize,MaxPosition,MinTrack,MaxTrack;}
    [DllImport("dwmapi.dll",ExactSpelling=true)]
    static extern int DwmSetWindowAttribute(IntPtr h,int attribute,ref int value,int bytes);
    protected override void OnHandleCreated(EventArgs e){
        base.OnHandleCreated(e);
        // Windows 11 rounds the real window without a bitmap transparency key.
        try {
            int round=2;
            DwmSetWindowAttribute(Handle,33,ref round,4);
        }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
    }
    protected override void WndProc(ref Message m){
        if(factor>0 && m.Msg==HitTest){
            base.WndProc(ref m);
            if(m.Result.ToInt32()==1){
                long raw=m.LParam.ToInt64();
                var p=PointToClient(new Point(unchecked((short)raw),unchecked((short)(raw>>16))));
                if(p.Y>=0 && p.Y<Px(62)){
                    foreach(var b in buttons)if(b!=null&&b.Bounds.Contains(p))return;
                    m.Result=(IntPtr)Caption;
                }
            }
            return;
        }
        if(m.Msg==NonClientDoubleClick && m.WParam==(IntPtr)Caption){
            ToggleSize();m.Result=IntPtr.Zero;return;
        }
        if(m.Msg==MinMaxInfo && m.LParam!=IntPtr.Zero && factor>0){
            base.WndProc(ref m);
            var a=(Limits)Marshal.PtrToStructure(m.LParam,typeof(Limits));
            var screen=Screen.FromHandle(m.HWnd);
            Rectangle work=screen.WorkingArea;
            a.MaxPosition=new Point(work.Left-screen.Bounds.Left,work.Top-screen.Bounds.Top);
            a.MaxSize=new Point(work.Width,work.Height);
            a.MaxTrack=a.MaxSize;
            Marshal.StructureToPtr(a,m.LParam,false);
            m.Result=IntPtr.Zero;return;
        }
        base.WndProc(ref m);
    }
    static GraphicsPath Rect(float x,float y,float w,float h,float rad) {
        float d=Math.Min(rad*2,Math.Min(w,h));GraphicsPath p=new GraphicsPath();
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();
        return p;
    }
    protected override void OnPaintBackground(PaintEventArgs e){
        base.OnPaintBackground(e);
        if(factor<=0||ClientSize.Width<=0)return;
        var g=e.Graphics;var saved=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int w=ClientSize.Width,h=Px(62);
        if(BodyOrigin.X>0||BodyOrigin.Y>0){
            using(var fill=new LinearGradientBrush(ClientRectangle,Color.FromArgb(228,234,249),Color.FromArgb(226,246,244),24f))
                g.FillRectangle(fill,ClientRectangle);
            var body=new Rectangle(BodyOrigin.X,BodyOrigin.Y+h,design.Width,design.Height-h);
            using(var bg=new SolidBrush(BackColor))
            using(var path=Rect(body.X,body.Y,body.Width,body.Height,Px(19)))g.FillPath(bg,path);
        }
        using(var brush=new LinearGradientBrush(new Rectangle(0,0,w,h),Color.White,Color.FromArgb(247,249,255),0f))
            g.FillRectangle(brush,0,0,w,h);
        using(var divider=new Pen(Color.FromArgb(218,226,244)))g.DrawLine(divider,0,h-1,w,h-1);
        if(mark!=null)g.DrawIcon(mark,new Rectangle(Px(24),Px(13),Px(36),Px(36)));
        const TextFormatFlags flags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
        using(var nameFont=new Font("Microsoft YaHei UI",18f*factor,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var small=new Font("Microsoft YaHei UI",12f*factor,FontStyle.Bold,GraphicsUnit.Pixel)){
            const string name="传送门 Link";
            int labelWidth=TextRenderer.MeasureText(g,name,nameFont,new Size(4096,h),flags).Width;
            TextRenderer.DrawText(g,name,nameFont,new Rectangle(Px(67),0,labelWidth+Px(3),h),Ink,flags);
            int x=Px(79)+labelWidth;
            int badgeWidth=TextRenderer.MeasureText(g,tag,small,new Size(4096,h),flags).Width+Px(21);
            if(x+badgeWidth<w-Px(148)){
                var badge=new Rectangle(x,Px(19),badgeWidth,Px(24));
                using(var pill=Rect(badge.X,badge.Y,badge.Width,badge.Height,badge.Height/2f))
                using(var tint=new SolidBrush(Color.FromArgb(234,237,255)))g.FillPath(tint,pill);
                TextRenderer.DrawText(g,tag,small,badge,Blue,flags|TextFormatFlags.HorizontalCenter);
            }
        }
        g.Restore(saved);
    }
    protected override void Dispose(bool disposing){
        if(disposing)hints.Dispose();
        base.Dispose(disposing);
    }
    sealed class CaptionButton:Button {
        readonly int symbol;
        internal bool Zoomed;
        bool over,held;
        internal CaptionButton(int index){
            symbol=index;TabStop=false;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            SetStyle(ControlStyles.Selectable,false);
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            AccessibleRole=AccessibleRole.PushButton;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);held=over=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);held=e.Button==MouseButtons.Left;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);held=false;Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);held=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(248,250,255));
            float u=Height/34f;
            bool red=symbol==2;
            Color fg=red?Color.FromArgb(191,65,86):Color.FromArgb(72,88,127);
            Color bg=red?Color.FromArgb(255,235,239):Color.FromArgb(232,237,248);
            if(over||held){
                fg=Color.White;
                bg=red?(held?Color.FromArgb(188,39,62):Color.FromArgb(224,69,91)):
                    (held?Color.FromArgb(55,66,173):Blue);
            }
            using(var shape=Rect(.6f*u,.6f*u,Width-1.2f*u,Height-1.2f*u,10*u))
            using(var b=new SolidBrush(bg))g.FillPath(b,shape);
            g.TranslateTransform(Width*.5f,Height*.5f+(held?u:0));
            g.ScaleTransform(u,u);
            using(var p=new Pen(fg,1.65f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
                if(symbol==0)g.DrawLine(p,-5.5f,2,5.5f,2);
                else if(symbol==1){
                    if(Zoomed)g.DrawLines(p,new[]{new PointF(-3,-4),new PointF(-3,-6),new PointF(6,-6),new PointF(6,3),new PointF(4,3)});
                    using(var outline=Zoomed?Rect(-6,-3,9,9,1.8f):Rect(-5.4f,-5.4f,10.8f,10.8f,2))g.DrawPath(p,outline);
                }else{g.DrawLine(p,-5,-5,5,5);g.DrawLine(p,5,-5,-5,5);}
            }
        }
    }
}