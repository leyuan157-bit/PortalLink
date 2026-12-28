using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class InstallerView : LinkWindow
{
    internal int Result=1602;
    readonly Options options;
    readonly bool oldActive;
    bool busy,complete;
    readonly Label title=new Label(),subtitle=new Label(),summary=new Label(),notice=new Label();
    readonly Button primary=new ActionKey(true),cancel=new ActionKey(false);
    readonly CheckBox start=new LaunchChoice();
    readonly ToolTip tips=new ToolTip();
    readonly float scale;
    static readonly Color Bg=Color.FromArgb(243,246,252),PanelBg=Color.White,
        Ink=Color.FromArgb(23,37,65),Soft=Color.FromArgb(91,105,133),Muted=Color.FromArgb(91,105,133),
        Accent=Color.FromArgb(75,92,219),Gold=Color.FromArgb(149,79,12);
    static Color Hex(int hex){return Color.FromArgb((hex>>16)&255,(hex>>8)&255,hex&255);}
    static GraphicsPath Round(float x,float y,float w,float h,float r)
    {
        float d=r*2;
        var p=new GraphicsPath();
        p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();return p;
    }
    static void Tile(Graphics g,Color fill,Color border,float x,float y,float w,float h,float radius)
    {
        using(var path=Round(x,y,w,h,radius))
        using(var brush=new SolidBrush(fill)){
            g.FillPath(brush,path);
            if(border.A>0)using(var edge=new Pen(border,1f))g.DrawPath(edge,path);
        }
    }
    static Pen Line(Color color,float weight)
    {
        return new Pen(color,weight){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    }
    sealed class ActionKey : Button
    {
        readonly bool main;
        bool over,held;
        internal ActionKey(bool important)
        {
            main=important;
            SetStyle(ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.OptimizedDoubleBuffer|
                ControlStyles.AllPaintingInWmPaint|ControlStyles.SupportsTransparentBackColor,true);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);over=held=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);held=e.Button==MouseButtons.Left;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);held=false;Invalidate();}
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            float s=Height/46f;
            using(var contour=Round(1.5f*s,1.5f*s,Width-3*s,Height-3*s,12*s)){
                Color a=main?Accent:Color.White,b=main?Hex(0x6756D9):Color.White,border=main?Color.Transparent:Hex(0xD8E0EE);
                if(over){a=main?Hex(0x3A4BCF):Hex(0xEDF1FD);b=main?Hex(0x5546C8):a;}
                if(held)a=b=main?Hex(0x383CB5):Hex(0xDFE6F8);
                if(!Enabled)a=b=main?Hex(0x8893D4):Hex(0xEDF1F8);
                using(var brush=new LinearGradientBrush(ClientRectangle,a,b,8f))g.FillPath(brush,contour);
                using(var pen=new Pen(border,s))g.DrawPath(pen,contour);
                if(Focused&&ShowFocusCues)using(var ring=new Pen(Hex(0x259FBA),2f*s))g.DrawPath(ring,contour);
            }
            bool arrow=main&&Text=="安装到此电脑";
            Rectangle textBox=ClientRectangle;
            if(arrow)textBox.Width-=(int)(21*s);
            TextRenderer.DrawText(g,Text,Font,textBox,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|
                TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
            if(arrow){
                float x=Width-34*s,y=Height/2f;
                using(var pen=Line(ForeColor,1.8f*s)){
                    g.DrawLine(pen,x-8*s,y,x+4*s,y);g.DrawLine(pen,x,y-4*s,x+4*s,y);g.DrawLine(pen,x,y+4*s,x+4*s,y);
                }
            }
        }
    }
    sealed class LaunchChoice : CheckBox
    {
        bool over;
        public LaunchChoice(){
            SetStyle(ControlStyles.UserPaint|ControlStyles.ResizeRedraw|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);over=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
            float s=Height/30f;
            var state=g.Save();g.ScaleTransform(s,s);
            Tile(g,Checked?Accent:Color.White,Checked||over?Accent:Hex(0xAAB8D1),1.5f,6.5f,17,17,5f);
            if(Checked)using(var pen=Line(Color.White,1.8f))g.DrawLines(pen,new[]{new Point(6,15),new Point(9,18),new Point(14,12)});
            g.Restore(state);
            var box=new Rectangle((int)(25*s),0,Width-(int)(25*s),Height);
            TextRenderer.DrawText(g,Text,Font,box,Enabled?Ink:Muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,box);
        }
    }
    int P(float value){return (int)Math.Round(value*scale);}
    Rectangle Box(int x,int y,int w,int h){return new Rectangle(P(x),P(y),P(w),P(h));}
    Font Face(float points,bool strong){return new Font("Microsoft YaHei UI",points,strong?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Point);}
    void TextLine(Label c,string text,int x,int y,int w,int h,float size,Color color,bool bold=false)
    {
        c.Bounds=Box(x,y,w,h);c.Font=Face(size,bold);c.ForeColor=color;c.BackColor=Color.Transparent;
        c.TextAlign=ContentAlignment.MiddleLeft;c.Text=text;c.UseMnemonic=false;c.AutoEllipsis=true;Controls.Add(c);
    }
    void ActionButton(Button c,string text,int x,int w,Color fg)
    {
        c.Text=text;c.Bounds=Box(x,336,w,46);c.ForeColor=fg;c.BackColor=Bg;c.FlatStyle=FlatStyle.Flat;
        c.FlatAppearance.BorderSize=0;c.Font=Face(10.5f,true);c.Cursor=Cursors.Hand;Controls.Add(c);
    }
    internal InstallerView(Options choices,bool existing)
    {
        options=choices;oldActive=existing;
        using(var graphics=Graphics.FromHwnd(IntPtr.Zero))scale=graphics.DpiX/96f;
        AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=true;DoubleBuffered=true;Font=Face(10,false);
        BackColor=Bg;ForeColor=Ink;ClientSize=new Size(P(620),P(406));
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        bool remove=options.Remove;
        Text=Product.Name+(remove?"  ·  卸载":"  ·  安装");
        TextLine(title,remove?"卸载传送门 Link":"一套键鼠，双屏随行",29,87,322,45,18.7f,Ink,true);
        TextLine(subtitle,remove?"卸载前，请先退出传送门 Link。":"鼠标滑过屏幕边缘，键盘跟着切换。",31,128,315,34,10.3f,Soft);
        TextLine(summary,remove?"移除应用和开始菜单入口":"仅为当前用户安装，添加开始菜单入口",101,201,462,29,10.8f,Ink,true);
        TextLine(new Label(),@"%LocalAppData%\Programs\PortalLink",101,228,459,23,9.6f,Soft);
        TextLine(new Label(),remove?"保留设置和已收到的文件。如需清除配对，请先在应用内解除。":"配对后可共享键鼠、剪贴板和文件。安装不会启用系统服务或更改网络配置。",78,271,494,33,9.6f,Soft);
        start.Bounds=Box(33,344,260,30);start.Text="安装完成后启动传送门 Link";start.Checked=false;
        start.Visible=!remove&&!existing;start.Enabled=!existing;start.Cursor=Cursors.Hand;start.FlatStyle=FlatStyle.Standard;
        start.ForeColor=Ink;start.BackColor=Bg;start.Font=Face(10.3f,false);Controls.Add(start);
        TextLine(notice,remove?"本次操作只影响当前用户。":existing?"原版仍在运行，请先退出原版再启动新版。":"",31,325,264,68,9.5f,existing&&!remove?Gold:Muted);
        notice.Visible=existing||remove;
        ActionButton(cancel,"取消",307,99,Ink);
        ActionButton(primary,remove?"确认卸载":"安装到此电脑",415,175,Color.White);
        primary.Click+=async delegate {await Proceed();};cancel.Click+=delegate {if(!busy)Close();};
        AcceptButton=primary;CancelButton=cancel;
        SetFrame(scale,Icon,Product.Version);
        FormClosing+=delegate(object sender,FormClosingEventArgs e){if(busy && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
    }
    async Task Proceed()
    {
        if(complete){Close();return;}
        if(busy)return;
        start.Visible=false;notice.Visible=true;busy=true;primary.Enabled=cancel.Enabled=start.Enabled=false;
        UseWaitCursor=true;
        primary.Text=options.Remove?"正在卸载…":"正在安装…";
        notice.Text="Windows Installer 正在处理，请稍候。";notice.ForeColor=Soft;
        try{
            Result=await Task.Run(()=>Runner.Execute(options));
            Success(Result);
            if(Result==0 && !options.Remove && start.Checked){
                try{Runner.Launch();CloseAfterLaunch();}
                catch(SetupError ex){Alert(ex.Message);}
                catch{Alert("安装成功。请从开始菜单手动启动。");}
            }
        }catch(SetupError ex){Failure(ex.Message,ex.Code);}
        catch(UnauthorizedAccessException){Failure("当前目录或系统策略限制此操作，原有配置已保留。",1603);}
        catch(System.IO.IOException){Failure("文件被占用或磁盘空间不足，请检查后重试。",1603);}
        catch{Failure("安装无法继续，请检查 Windows Installer 和当前用户权限。",1603);}
        finally {
            busy=false;UseWaitCursor=false;primary.Enabled=cancel.Enabled=true;
            start.Enabled=!oldActive&&!complete;primary.Focus();
        }
    }
    void CloseAfterLaunch(){BeginInvoke((Action)delegate {Close();});}
    internal void Success(int result)
    {
        complete=true;Result=result;
        title.Text=options.Remove?"卸载完成":"已安装到这台电脑";
        subtitle.Text=options.Remove?"本机配对设置和已接收的文件已保留。":"打开传送门 Link，选择屏幕位置。";
        summary.Text=options.Remove?"已移除程序和开始菜单入口":"已添加「传送门 Link」开始菜单入口";
        start.Visible=false;cancel.Visible=false;primary.Text="完成";
        notice.Text=options.Remove?"已保留现有配置和收到的文件。":"现在可以在两台电脑上开始配对。";notice.ForeColor=Hex(0x127A76);
        notice.Visible=true;notice.Bounds=Box(59,330,340,58);notice.Left+=BodyOrigin.X;notice.Top+=BodyOrigin.Y;
        Invalidate();
        if(result==3010)Alert("请在方便时重启 Windows 完成操作。");
        else if(oldActive&&!options.Remove)Alert("原版传送门仍在运行。使用新版前请先退出原版。");
        CancelButton=primary;
    }
    void Alert(string text){start.Visible=false;notice.Visible=true;notice.Text=text;notice.ForeColor=Gold;tips.SetToolTip(notice,text);Invalidate();}
    internal void Failure(string message,int code)
    {
        Result=code;primary.Text="重试";Alert(message+"  ("+code+")");
    }
    static void Glow(Graphics g,int x,int y,int w,int h,Color tint)
    {
        using(var shape=new GraphicsPath()){
            shape.AddEllipse(x,y,w,h);
            using(var gradient=new PathGradientBrush(shape)){
                gradient.CenterColor=tint;gradient.SurroundColors=new[]{Color.FromArgb(0,tint)};
                g.FillEllipse(gradient,x,y,w,h);
            }
        }
    }
    static void Star(Graphics g,int x,int y,int r,Color color)
    {
        using(var b=new SolidBrush(color))using(var p=new GraphicsPath()){
            p.AddBezier(x,y-r,x,y-1,x+1,y,x+r,y);p.AddBezier(x+r,y,x+1,y,x,y+1,x,y+r);
            p.AddBezier(x,y+r,x,y+1,x-1,y,x-r,y);p.AddBezier(x-r,y,x-1,y,x,y-1,x,y-r);
            g.FillPath(b,p);
        }
    }
    static void Monitor(Graphics g,int x,int y,bool left)
    {
        var state=g.Save();g.TranslateTransform(x,y);
        Glow(g,-6,79,122,16,Color.FromArgb(70,85,112,168));
        using(var stand=new LinearGradientBrush(new Rectangle(0,72,108,15),Hex(0xA9B8D8),Hex(0xDEE6F7),90f))
            g.FillPolygon(stand,new[]{new Point(46,72),new Point(62,72),new Point(65,85),new Point(43,85)});
        Tile(g,Hex(0xFDFEFF),Hex(0xC1CFE8),32,84,44,4,2);
        for(int i=6;i>0;--i)Tile(g,Color.FromArgb(5,59,96,171),Color.Transparent,-i*.5f,3-i*.45f,108+i,74+i,11);
        Tile(g,Color.White,Hex(0xCCD8EF),0,0,108,74,10);
        using(var screen=Round(4,4,100,66,6.6f)){
            using(var sky=new LinearGradientBrush(new Rectangle(4,4,100,66),left?Hex(0x9585FB):Hex(0x46B4DD),left?Hex(0x4864DB):Hex(0x6BE2D0),32f))
                g.FillPath(sky,screen);
            var clip=g.Save();g.SetClip(screen,CombineMode.Intersect);
            using(var waves=new GraphicsPath()){
                if(left)waves.AddBezier(0,18,34,61,69,6,110,42);
                else waves.AddBezier(0,42,52,10,74,57,110,16);
                waves.AddLine(110,79,0,79);waves.CloseFigure();
                using(var wave=new LinearGradientBrush(new Rectangle(0,16,110,60),left?Hex(0x74ACFF):Hex(0x47B3D8),
                    left?Hex(0x6A48CE):Hex(0x3F78CC),79f))g.FillPath(wave,waves);
            }
            using(var waves=new GraphicsPath()){
                if(left)waves.AddBezier(0,58,41,19,62,80,110,40);
                else waves.AddBezier(0,40,47,76,67,22,110,61);
                waves.AddLine(110,79,0,79);waves.CloseFigure();
                using(var wave=new LinearGradientBrush(new Rectangle(0,37,110,36),left?Hex(0x5F79EC):Hex(0x5C91F3),
                    left?Hex(0x394EC0):Hex(0x5172D7),76f))g.FillPath(wave,waves);
            }
            using(var curve=Line(Color.FromArgb(95,255,255,255),1f)){
                if(left)g.DrawBezier(curve,0,47,31,6,61,68,110,27);
                else g.DrawBezier(curve,0,27,55,67,73,18,110,53);
            }
            if(!left)using(var shape=new GraphicsPath()){
                shape.AddPolygon(new[]{new Point(56,22),new Point(75,35),new Point(67,36),new Point(71,44),new Point(66,46),new Point(62,38),new Point(57,44)});
                using(var outline=Line(Color.FromArgb(145,37,72,144),2.3f))g.DrawPath(outline,shape);
                g.FillPath(Brushes.White,shape);
            }
            g.Restore(clip);
        }
        g.Restore(state);
    }
    static void Illustration(Graphics g)
    {
        Glow(g,324,-69,258,245,Color.FromArgb(106,200,190,255));
        Glow(g,402,-24,289,217,Color.FromArgb(109,146,234,233));
        using(var dots=new SolidBrush(Color.FromArgb(120,135,169,220)))
            for(int x=352;x<382;x+=7)for(int y=47;y<69;y+=7)g.FillEllipse(dots,x,y,1.9f,1.9f);
        Star(g,403,34,8,Hex(0x8D8AF1));Star(g,573,134,6,Hex(0x53C6BA));Star(g,585,24,5,Hex(0x88A7EC));
        Monitor(g,351,58,true);Monitor(g,479,36,false);
        Glow(g,441,64,56,52,Color.FromArgb(80,18,52,123));
        g.FillEllipse(Brushes.White,450,65,38,38);
        using(var border=new Pen(Hex(0xDDE7F9),1))g.DrawEllipse(border,450,65,38,38);
        using(var send=Line(Accent,2.2f))using(var back=Line(Hex(0x13A99F),2.2f)){
            g.DrawLines(send,new[]{new Point(460,81),new Point(477,81),new Point(473,77)});
            g.DrawLines(back,new[]{new Point(477,87),new Point(460,87),new Point(464,91)});
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g=e.Graphics;var state=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;g.TranslateTransform(BodyOrigin.X,BodyOrigin.Y);g.ScaleTransform(scale,scale);
        var art=g.Save();
        g.SetClip(new Rectangle(0,62,620,135),CombineMode.Intersect);
        g.TranslateTransform(80,53);g.ScaleTransform(.85f,.85f);
        Illustration(g);
        g.Restore(art);g.TranslateTransform(0,12);

        Tile(g,Color.FromArgb(10,69,93,167),Color.Transparent,30,175,560,132,19);
        Tile(g,PanelBg,Hex(0xDCE4F2),31,172,558,132,17);
        Tile(g,Hex(0xEBEEFF),Color.Transparent,50,194,42,42,12);
        using(var folder=Line(Accent,1.9f))using(var path=new GraphicsPath()){
            path.AddLines(new[]{new Point(60,221),new Point(60,208),new Point(67,208),new Point(70,211),new Point(81,211),new Point(81,214)});
            g.DrawPath(folder,path);
            g.DrawPolygon(folder,new[]{new Point(60,222),new Point(63,214),new Point(83,214),new Point(80,222)});
        }
        using(var line=new Pen(Hex(0xE5EAF4),1f))g.DrawLine(line,50,250,570,250);
        using(var shield=Line(Hex(0x188F89),1.65f))using(var check=Line(Hex(0x188F89),1.65f))using(var path=new GraphicsPath()){
            path.AddLines(new[]{new Point(51,269),new Point(59,266),new Point(67,269)});
            path.AddBezier(67,269,67,278,66,280,59,284);path.AddBezier(59,284,52,280,51,278,51,269);
            using(var fill=new SolidBrush(Hex(0xD9F8F2)))g.FillPath(fill,path);
            g.DrawPath(shield,path);
            g.DrawLines(check,new[]{new Point(56,275),new Point(58,277),new Point(62,273)});
        }
        if(complete && (!oldActive||options.Remove) && notice.ForeColor!=Gold){
            using(var filled=new SolidBrush(Hex(0xD4F5EA)))g.FillEllipse(filled,34,337,22,22);
            using(var stroke=Line(Hex(0x128471),2.1f))g.DrawLines(stroke,new[]{new Point(40,348),new Point(44,352),new Point(50,345)});
        }
        g.Restore(state);

    }
    protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}




