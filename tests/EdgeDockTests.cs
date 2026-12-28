using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Portal;

// No real shell registration, work-area changes, input hooks or visible forms.
internal static class EdgeDockTests
{
    static int checks;
    static void Check(bool value,string label)
    {
        if(!value)throw new Exception(label);
        ++checks;
        Console.WriteLine("PASS "+label);
    }
    sealed class Fake
    {
        internal int adds,removes,sets,queries,notices,bottom=48,top,sideGap;
        internal uint failOn=999;
        internal bool invalid,adjust,alive,shiftDown;
        internal Rectangle final;
        internal UIntPtr Send(uint msg,ref EdgeDock.Data d)
        {
            if(d.size!=48 || d.window!=new IntPtr(17) || d.callback!=EdgeDock.Callback)
                throw new Exception("bad APPBARDATA");
            if(msg==failOn)return UIntPtr.Zero;
            if(msg==EdgeDock.New)
            {
                if(alive)throw new Exception("repeated registration");
                alive=true; ++adds;
            }
            else if(!alive && msg==EdgeDock.Remove)return UIntPtr.Zero;
            else if(!alive)throw new Exception("message outside registration");
            else if(msg==EdgeDock.Remove) { alive=false; ++removes; }
            else if(msg==EdgeDock.Query)
            {
                ++queries;
                if(d.edge==EdgeDock.Top || d.edge==EdgeDock.Bottom)
                {
                    if(d.Area.Height!=6)throw new Exception("expected fixed height");
                    d.left+=sideGap; d.right-=sideGap;
                    if(d.edge==EdgeDock.Top)d.top+=top;
                    else d.bottom-=bottom;
                }
                else
                {
                    if(d.Area.Width!=6)throw new Exception("expected fixed width");
                    d.bottom-=bottom; d.top+=top;
                    if(d.edge==EdgeDock.Left)d.left+=sideGap;
                    else if(d.edge==EdgeDock.Right)d.right-=sideGap;
                    else throw new Exception("unexpected side");
                }
            }
            else if(msg==EdgeDock.Set)
            {
                ++sets;
                if(invalid)d.bottom=d.top;
                if(shiftDown) { d.top+=8;d.bottom+=8; }
                if(adjust)
                {
                    if(d.edge==EdgeDock.Top || d.edge==EdgeDock.Bottom)d.left+=2;
                    else d.top+=2;
                }
                final=d.Area;
            }
            else if(msg==EdgeDock.WindowChanged||msg==EdgeDock.Activate)++notices;
            else throw new Exception("unknown message");
            return new UIntPtr(1);
        }
    }
    static void StackedScreens()
    {
        Check(EdgeDock.SideFor("top")==1 && EdgeDock.SideFor("bottom")==3 &&
            EdgeDock.SideFor("left")==0 && EdgeDock.SideFor("right")==2,"four peer positions select the matching shell edge");
        Rectangle monitor=new Rectangle(-1920,-30,1920,1080),r;
        Rectangle work=new Rectangle(-1920,-30,1920,1032);
        Rectangle lower=new Rectangle(-1920,996,1920,6);
        Rectangle upper=new Rectangle(-1920,-30,1920,6);
        Check(EdgeDock.AtEdge(work,EdgeDock.Bottom)==lower && EdgeDock.AtEdge(work,EdgeDock.Top)==upper,
            "fallback leaves the taskbar available above and below the seam");
        var fake=new Fake();
        using(var dock=new EdgeDock(new IntPtr(17),fake.Send))
        {
            Check(dock.Arrange(monitor,work,EdgeDock.Bottom,out r) && r==lower && fake.final==r,
                "upper PC reserves a horizontal strip directly above the taskbar");
            fake.bottom=0;
            Check(dock.Arrange(monitor,work,EdgeDock.Bottom,out r) && r==lower && fake.sets==1,
                "a full-screen shell reply cannot cover the taskbar");
            work.Height-=6;
            for(int i=0;i<100;i++)
                if(!dock.Arrange(monitor,work,EdgeDock.Bottom,out r)||r!=lower)
                    throw new Exception("own bottom reservation drifted");
            Check(fake.adds==1 && fake.sets==1,"bottom callbacks never re-reserve space");
            Check(dock.Arrange(monitor,monitor,EdgeDock.Bottom,out r) && r.Bottom==monitor.Bottom,
                "bottom strip follows the physical edge when the taskbar is hidden");
            fake.bottom=48;
            work.Height+=6;
            Check(dock.Arrange(monitor,work,EdgeDock.Bottom,out r) && r==lower,
                "bottom strip follows a returning taskbar");
            fake.bottom=0;
            work.Height-=6;
            Check(dock.Arrange(monitor,work,EdgeDock.Top,out r) && r==upper && fake.sets==4,
                "lower PC uses the top edge on a negative-origin monitor");
            work.Y+=6;
            Check(dock.Arrange(monitor,work,EdgeDock.Top,out r) && r==upper && fake.sets==4,
                "own top inset is stable");
            Check(dock.Arrange(monitor,work,EdgeDock.Left,out r) && r==new Rectangle(-1920,-30,6,1032),
                "changing orientation drops only our own previous inset");
            fake.top=32;fake.sideGap=14;fake.adjust=true;
            work=new Rectangle(-1880,2,1830,1000);
            Check(dock.Arrange(monitor,work,EdgeDock.Top,out r) && r==new Rectangle(-1878,2,1828,6),
                "top bar respects taskbar, side reservations and final shell adjustment");
            fake.invalid=true;
            Check(!dock.Arrange(monitor,work,EdgeDock.Bottom,out r) && !fake.alive,
                "invalid horizontal allocation releases the appbar");
            fake.invalid=false;fake.shiftDown=true;
            Check(!dock.Arrange(monitor,work,EdgeDock.Bottom,out r) && !fake.alive,
                "final shell allocation cannot put the strip over the taskbar");
        }
    }
    static Bitmap Render(bool horizontal,int length,double time,bool hover,double progress,bool reverse)
    {
        var image=new Bitmap(horizontal?length:6,horizontal?6:length);
        using(var g=Graphics.FromImage(image))
            EdgePainter.Draw(g,image.Width,image.Height,time,hover,progress,true,horizontal,reverse);
        return image;
    }
    static void HorizontalPainting()
    {
        foreach(int length in new[]{1,7,8,9,10,319,320,1920,3841})
        using(var vertical=Render(false,length,1.7,false,-1,false))
        using(var horizontal=Render(true,length,1.7,false,-1,false))
        {
            for(int x=0;x<length;x++)for(int y=0;y<6;y++)
                if(horizontal.GetPixel(x,y).A!=255 || vertical.GetPixel(y,x)!=horizontal.GetPixel(x,y))
                    throw new Exception("horizontal raster mismatch at "+x+","+y+" of "+length);
        }
        Check(true,"horizontal rainbow matches every vertical pixel at odd and even screen sizes");
        using(var start=Render(true,320,0,false,-1,false))
        using(var later=Render(true,320,1.7,false,-1,false))
        using(var half=Render(true,320,0,false,.5,false))
        using(var down=Render(true,320,0,true,-1,false))
        using(var up=Render(true,320,0,true,-1,true))
        {
            Check(start.GetPixel(34,2)!=later.GetPixel(34,2),"horizontal rainbow animates");
            Check(start.GetPixel(30,0)!=half.GetPixel(30,0) && start.GetPixel(290,0)==half.GetPixel(290,0),
                "horizontal progress fills left to right");
            Check(down.GetPixel(154,4)!=up.GetPixel(154,4) && down.GetPixel(154,1)!=up.GetPixel(154,1)
                && down.GetPixel(100,2)==up.GetPixel(100,2),"hover arrows change direction without changing rainbow");
        }
    }
    static void Reservation()
    {
        Check(Marshal.SizeOf(typeof(EdgeDock.Data))==48 && Marshal.OffsetOf(typeof(EdgeDock.Data),"param").ToInt32()==40,"APPBARDATA x64 ABI");
        Rectangle screen=new Rectangle(0,0,1920,1080),r;
        Fake fake=new Fake();
        EdgeDock dock=new EdgeDock(new IntPtr(17),fake.Send);
        Check(dock.Arrange(screen,true,out r) && r==new Rectangle(0,0,6,1032),"right PC reserves left strip above taskbar");
        for(int i=0;i<100;++i)
            if(!dock.Arrange(screen,true,out r)||r.X!=0)throw new Exception("recursive layout drift");
        Check(fake.adds==1&&fake.queries==101&&fake.sets==1,"repeated callbacks do not accumulate or repost SETPOS");
        Check(dock.Arrange(screen,false,out r)&&r==new Rectangle(1914,0,6,1032)&&fake.sets==2,"left PC reserves right strip");
        fake.sideGap=40;fake.top=36;fake.bottom=0;
        Check(dock.Arrange(screen,false,out r)&&r==new Rectangle(1874,36,6,1044),"existing right and top bars respected");
        Check(dock.Arrange(screen,true,out r)&&r==new Rectangle(40,36,6,1044),"existing left and top bars respected");
        fake.adjust=true;
        Check(dock.Arrange(new Rectangle(-2560,-50,2560,1440),true,out r)&&r==new Rectangle(-2520,-12,6,1402),"honor final shell geometry after monitor change");
        dock.Notify(EdgeDock.Activate);dock.Notify(EdgeDock.WindowChanged);dock.Notify(EdgeDock.New);
        Check(fake.notices==2,"only activation and position may be forwarded");
        fake.alive=false; dock.ExplorerRestarted();
        Check(!dock.Registered&&dock.Arrange(screen,true,out r)&&fake.adds==2,"Explorer restart re-registers");
        dock.ExplorerRestarted();
        Check(!fake.alive&&dock.Arrange(screen,true,out r)&&fake.adds==3&&fake.removes==1,"DPI change cleans old registration before re-adding");
        dock.Dispose(); dock.Dispose();
        Check(!fake.alive && fake.removes==2 && !dock.Arrange(screen,true,out r),"release once and never reattach after disposal");
        foreach(uint message in new uint[]{EdgeDock.New,EdgeDock.Query,EdgeDock.Set})
        {
            fake=new Fake { failOn=message };
            using(var d=new EdgeDock(new IntPtr(17),fake.Send))
            {
                Check(!d.Arrange(screen,true,out r)&&!fake.alive&&!d.Registered,"no orphan after failure "+message);
                fake.failOn=999;
                Check(d.Arrange(screen,true,out r)&&d.Registered,"shell retry succeeds "+message);
            }
        }
        fake=new Fake { invalid=true };
        using(var d=new EdgeDock(new IntPtr(17),fake.Send))
            Check(!d.Arrange(screen,true,out r)&&!fake.alive,"empty final position releases reservation");
        fake=new Fake { bottom=0 };
        using(var d=new EdgeDock(new IntPtr(17),fake.Send))
        {
            Rectangle monitor=new Rectangle(0,0,2560,1600);
            Check(d.Arrange(monitor,new Rectangle(0,0,2560,1528),false,out r)&&r==new Rectangle(2554,0,6,1528)&&fake.final==r,"bottom taskbar remains visible even on a full-height shell response");
            Check(d.Arrange(monitor,new Rectangle(0,0,2554,1528),false,out r)&&r.X==2554&&fake.sets==1,"own work area reservation never pushes next layout inward");
            Check(d.Arrange(monitor,new Rectangle(6,48,2554,1552),true,out r)&&r==new Rectangle(0,48,6,1552),"top taskbar and own left-side reservation");
        }
    }
    static object Get(object o,string n) { return o.GetType().GetField(n,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o); }
    static void Call(PortalForm o,string n,params object[] args)
    { typeof(PortalForm).GetMethod(n,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(o,args); }
    static void Forms()
    {
        Check(!PortalForm.PopupReady(false,0)&&!PortalForm.PopupReady(false,399)&&PortalForm.PopupReady(false,400),"crossing does not flash progress popup");
        Check(PortalForm.PopupReady(true,0),"drag receives immediate feedback");
        string dummy=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Guid.NewGuid().ToString("N"));
        string mode="Link";
        using(var form=new PortalForm(dummy,new Settings{Left=true}))
        {
            ((Timer)Get(form,"tick")).Stop();
            
            Check(!form.Visible&&Get(form,"edgeDock")==null,"no registration for preview "+mode);
            Rectangle before=form.Bounds;
            Call(form,"BeginHover",false);
            Check(form.Bounds==before&&before.Width==(6),"hover keeps width "+mode);
            Check(!((Form)Get(form,"progressPopup")).Visible,"no popup on entry "+mode);
            Call(form,"EndHover");
            Check(form.Bounds==before&&!(bool)Get(form,"hover"),"leaving keeps width "+mode);
            ((Form)Get(form,"progressPopup")).Dispose();
            ((NotifyIcon)Get(form,"tray")).Dispose();
            ((Timer)Get(form,"tick")).Dispose();
        }
    }
    [STAThread] static int Main(string[] args)
    {
        try {
            Reservation();StackedScreens();HorizontalPainting();
            if(Array.IndexOf(args,"--geometry-only")<0)Forms();
            Console.WriteLine("PASS "+checks+" edge tests; fake shell.");return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
    }
}

