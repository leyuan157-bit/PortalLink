using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Portal
{
    // The shell owns the work area. Do not write SPI_SETWORKAREA, resize
    // other windows or change the screen bounds used by input handoff.
    internal sealed class EdgeDock : IDisposable
    {
        internal const int Width = 6;
        internal const int Callback = 0x8000 + 0x36A;
        internal const uint New = 0, Remove = 1, Query = 2, Set = 3, Activate = 6, WindowChanged = 9;
        internal const uint Left = 0, Top = 1, Right = 2, Bottom = 3;
        [StructLayout(LayoutKind.Sequential)]
        internal struct Data
        {
            public uint size;
            public IntPtr window;
            public uint callback, edge;
            public int left, top, right, bottom;
            public IntPtr param;
            internal Rectangle Area
            {
                get { return Rectangle.FromLTRB(left,top,right,bottom); }
                set { left=value.Left; top=value.Top; right=value.Right; bottom=value.Bottom; }
            }
        }
        internal delegate UIntPtr Shell(uint message,ref Data data);
        [DllImport("shell32.dll", ExactSpelling=true)]
        static extern UIntPtr SHAppBarMessage(uint message,ref Data data);
        readonly Shell shell;
        readonly IntPtr handle;
        readonly uint size = (uint)Marshal.SizeOf(typeof(Data));
        bool registered, disposed, busy;
        Rectangle requested, allocated;
        uint lastSide;
        internal bool Registered { get { return registered; } }
        internal EdgeDock(IntPtr window) : this(window,SHAppBarMessage) { }
        internal EdgeDock(IntPtr window,Shell send)
        {
            if(window==IntPtr.Zero || send==null) throw new ArgumentException();
            handle=window; shell=send;
        }
        Data Header()
        {
            return new Data { size=size, window=handle, callback=Callback };
        }
        internal static uint SideFor(string peerSide)
        {
            switch(peerSide)
            {
                case "left": return Left;
                case "right": return Right;
                case "top": return Top;
                case "bottom": return Bottom;
                default: throw new ArgumentOutOfRangeException("peerSide");
            }
        }
        internal static Rectangle AtEdge(Rectangle bounds,uint side)
        {
            if(side==Top || side==Bottom)
                return new Rectangle(bounds.Left,side==Top?bounds.Top:bounds.Bottom-Width,bounds.Width,Width);
            return new Rectangle(side==Left?bounds.Left:bounds.Right-Width,bounds.Top,Width,bounds.Height);
        }
        // Always start with the monitor bounds. WorkingArea already excludes our
        // own reservation, so using it as the next proposal would move the bar.
        internal bool Arrange(Rectangle monitor,bool left,out Rectangle position)
        {
            return Arrange(monitor,monitor,left,out position);
        }
        static Rectangle ClipLength(Rectangle strip,Rectangle workArea,bool horizontal)
        {
            if(horizontal)
                return Rectangle.FromLTRB(Math.Max(strip.Left,workArea.Left),strip.Top,
                    Math.Min(strip.Right,workArea.Right),strip.Bottom);
            return Rectangle.FromLTRB(strip.Left,Math.Max(strip.Top,workArea.Top),
                strip.Right,Math.Min(strip.Bottom,workArea.Bottom));
        }
        internal bool Arrange(Rectangle monitor,Rectangle workArea,bool left,out Rectangle position)
        {
            return Arrange(monitor,workArea,left?Left:Right,out position);
        }
        internal bool Arrange(Rectangle monitor,Rectangle workArea,uint side,out Rectangle position)
        {
            position=Rectangle.Empty;
            bool horizontal=side==Top || side==Bottom;
            if(disposed || busy || side>Bottom || (horizontal?monitor.Height:monitor.Width)<=Width ||
               (horizontal?monitor.Width:monitor.Height)<=0) return false;
            busy=true;
            try
            {
                if(!registered)
                {
                    Data registration=Header();
                    if(shell(New,ref registration)==UIntPtr.Zero) return false;
                    registered=true;
                }
                Data d=Header();
                d.edge=side; d.Area=AtEdge(monitor,side);
                if(shell(Query,ref d)==UIntPtr.Zero) { Release(); return false; }
                // Some shells reply with the entire display, including the
                // taskbar. Remove our own strip from the work-area insets first
                // so position broadcasts cannot push the strip further inward.
                if(!allocated.IsEmpty && monitor.Contains(allocated))
                {
                    workArea=Rectangle.FromLTRB(
                        lastSide==Left && workArea.Left==allocated.Right ? allocated.Left : workArea.Left,
                        lastSide==Top && workArea.Top==allocated.Bottom ? allocated.Top : workArea.Top,
                        lastSide==Right && workArea.Right==allocated.Left ? allocated.Right : workArea.Right,
                        lastSide==Bottom && workArea.Bottom==allocated.Top ? allocated.Bottom : workArea.Bottom);
                }
                if(side==Bottom) d.bottom=Math.Min(d.bottom,workArea.Bottom);
                if(side==Top) d.top=Math.Max(d.top,workArea.Top);
                Rectangle proposal=ClipLength(AtEdge(d.Area,side),workArea,horizontal);
                if(!Valid(monitor,workArea,proposal,horizontal)) { Release(); return false; }
                // ABM_SETPOS itself broadcasts ABN_POSCHANGED, including to
                // this window. Never commit an identical proposal in a loop.
                if(lastSide!=side || requested!=proposal || allocated.IsEmpty)
                {
                    d.edge=side; d.Area=proposal;
                    if(shell(Set,ref d)==UIntPtr.Zero) { Release(); return false; }
                    Rectangle approved=ClipLength(d.Area,workArea,horizontal);
                    if(!Valid(monitor,workArea,approved,horizontal)) { Release(); return false; }
                    requested=proposal; allocated=approved; lastSide=side;
                }
                position=allocated;
                return true;
            }
            finally { busy=false; }
        }
        static bool Valid(Rectangle monitor,Rectangle workArea,Rectangle area,bool horizontal)
        {
            return monitor.Contains(area) &&
                (horizontal ? area.Height==Width && area.Width>0 && workArea.Contains(area) :
                              area.Width==Width && area.Height>0);
        }
        internal void Notify(uint message)
        {
            if(!registered || busy || disposed) return;
            if(message!=WindowChanged && message!=Activate) return;
            Data d=Header();
            shell(message,ref d);
        }
        internal void ExplorerRestarted()
        {
            // TaskbarCreated can also mean a DPI change. A registration
            // belonging to this HWND may still be present in that case.
            Release();
        }
        void Release()
        {
            if(!registered) return;
            registered=false;
            allocated=requested=Rectangle.Empty;
            Data d=Header();
            shell(Remove,ref d);
        }
        public void Dispose() { disposed=true; Release(); }
    }

    internal sealed partial class PortalForm
    {
        EdgeDock edgeDock;
        bool edgeStarted, arrangePending, shellChanged, yieldingEdge, dragHover;
        int explorerMessage, retryDockAt, hoverAt;
        const int FullscreenNotice = 2, PositionNotice = 1, StateNotice = 0;
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

        void StartEdgeDock()
        {
            if(closing || edgeStarted) return;
            edgeStarted=true;
            explorerMessage=RegisterWindowMessage("TaskbarCreated");
            PlaceEdge();
        }
        void StopEdgeDock()
        {
            edgeStarted=false;
            ReleaseDockHandle();
        }
        void ReleaseDockHandle()
        {
            EdgeDock previous=edgeDock; edgeDock=null;
            if(previous!=null)previous.Dispose();
        }
        void PlaceEdge()
        {
            Screen screen=Screen.PrimaryScreen;
            if(screen==null) return;
            uint side=EdgeDock.SideFor(settings.PeerSide);
            Rectangle target;
            if(edgeStarted && !closing && IsHandleCreated)
            {
                if(edgeDock==null) edgeDock=new EdgeDock(Handle);
                if(!edgeDock.Arrange(screen.Bounds,screen.WorkingArea,side,out target))
                {
                    // Explorer may be restarting. Keep a usable drop target and
                    // retry without disabling the paired transports or the tray.
                    target=EdgeDock.AtEdge(screen.WorkingArea,side);
                    retryDockAt=unchecked(Environment.TickCount+5000);
                }
            }
            else target=EdgeDock.AtEdge(screen.WorkingArea,side);
            if(Bounds!=target) { EndHover(); Bounds=target; }
        }
        void YieldToFullscreen(bool fullscreen)
        {
            if(yieldingEdge==fullscreen || closing) return;
            yieldingEdge=fullscreen;
            EndHover();
            // A true fullscreen app (unlike a maximized app) owns the monitor.
            // Keep the work area registered throughout and leave input alone.
            TopMost=!fullscreen;
            if(fullscreen) SetWindowPos(Handle,new IntPtr(1),0,0,0,0,0x0001|0x0002|0x0010|0x0200);
            else { arrangePending=true; Invalidate(); }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if(edgeStarted) arrangePending=true;
        }
        protected override void WndProc(ref Message m)
        {
            if(edgeStarted && !closing)
            {
                if(m.Msg==0x0002) ReleaseDockHandle(); // WM_DESTROY, including handle recreation.
                else if(m.Msg==EdgeDock.Callback && edgeDock!=null && edgeDock.Registered)
                {
                    long notice=m.WParam.ToInt64();
                    if(notice==PositionNotice || notice==StateNotice) arrangePending=true;
                    else if(notice==FullscreenNotice) YieldToFullscreen(m.LParam!=IntPtr.Zero);
                    m.Result=IntPtr.Zero;
                    return;
                }
                else if(explorerMessage!=0 && m.Msg==explorerMessage)
                {
                    shellChanged=arrangePending=true;
                }
                else if(m.Msg==0x007E || m.Msg==0x02E0 || (m.Msg==0x001A && m.WParam.ToInt64()==0x2F))
                    arrangePending=true; // WM_DISPLAYCHANGE, WM_DPICHANGED, SPI_SETWORKAREA.
                else if(edgeDock!=null)
                {
                    if(m.Msg==0x0047) edgeDock.Notify(EdgeDock.WindowChanged);
                    else if(m.Msg==0x0006) edgeDock.Notify(EdgeDock.Activate);
                }
            }
            base.WndProc(ref m);
        }
        void TickEdge()
        {
            if(closing) return;
            if(edgeStarted && shellChanged)
            {
                shellChanged=false;
                if(edgeDock!=null)edgeDock.ExplorerRestarted();
                YieldToFullscreen(false);
            }
            if(edgeStarted && (arrangePending || (edgeDock!=null && !edgeDock.Registered &&
                unchecked(Environment.TickCount-retryDockAt)>=0)))
            {
                arrangePending=false;
                PlaceEdge();
            }
            if(yieldingEdge || sessionLocked || !Visible) return;
            Invalidate();
            if(hover)UpdateProgressPopup();
        }
        internal static bool PopupReady(bool dragging,int elapsed) { return dragging || elapsed>=400; }
        void BeginHover(bool dragging)
        {
            if(yieldingEdge || sessionLocked || closing) return;
            if(!hover) hoverAt=Environment.TickCount;
            hover=true;
            dragHover|=dragging;
            if(dragging)UpdateProgressPopup();
        }
        void EndHover()
        {
            hover=dragHover=false;
            if(progressPopup.Visible)progressPopup.Hide();
        }
    }
}

