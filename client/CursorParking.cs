using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Portal
{
    internal interface ICursorParking : IDisposable
    {
        bool IsParked { get; }
        bool Park(Point point);
        void Restore();
    }

    // A process-owned, three-pixel window owns only the idle cursor's hit-test
    // point. Nothing changes Windows' cursor scheme, visibility counter, mouse
    // capture, clipping or device configuration. Destroying it releases that point.
    internal sealed class CursorParking : ICursorParking
    {
        private readonly Control owner;
        private ParkingWindow window;
        private bool disposed;

        public CursorParking(Control owner)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            this.owner = owner;
        }

        public bool IsParked { get { return !disposed && window != null && !window.IsDisposed && window.Parked; } }

        public bool Park(Point point)
        {
            if (disposed || owner.IsDisposed || !owner.IsHandleCreated || owner.InvokeRequired) return false;
            try
            {
                if (window == null || window.IsDisposed) window = new ParkingWindow();
                window.Bounds = new Rectangle(point.X - 1, point.Y - 1, 3, 3);
                window.Parked = true;
                if (!window.Visible) window.Show(owner);
                Point current = Cursor.Position;
                if (!window.Bounds.Contains(current) || Native.WindowFromPoint(current) != window.Handle)
                {
                    Restore();
                    return false;
                }
                // WM_SETCURSOR keeps this in effect while the cursor remains over
                // our window. The null cursor belongs only to this small window.
                Native.SetCursor(IntPtr.Zero);
                return true;
            }
            catch
            {
                Restore();
                return false;
            }
        }

        public void Restore()
        {
            if (window == null || window.IsDisposed) return;
            bool wasParked = window.Parked;
            window.Parked = false;
            if (wasParked && window.IsHandleCreated && Native.WindowFromPoint(Cursor.Position) == window.Handle)
                Native.SetCursor(Cursors.Default.Handle);
            if (window.Visible) window.Hide();
        }

        public void Dispose()
        {
            if (disposed) return;
            Restore();
            disposed = true;
            if (window != null) { window.Dispose(); window = null; }
        }

        private sealed class ParkingWindow : Form
        {
            internal bool Parked;
            internal ParkingWindow()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                ClientSize = new Size(3, 3);
                BackColor = Color.Black;
                // Alpha must be nonzero: fully transparent/color-keyed windows
                // pass hit testing to the application underneath.
                Opacity = 1d / 255d;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; }
            }
            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x0021) { message.Result = new IntPtr(3); return; } // MA_NOACTIVATE
                if (message.Msg == 0x0020 && Parked)
                {
                    Native.SetCursor(IntPtr.Zero);
                    message.Result = new IntPtr(1);
                    return;
                }
                base.WndProc(ref message);
            }
        }

        private static class Native
        {
            [DllImport("user32.dll")] internal static extern IntPtr SetCursor(IntPtr cursor);
            [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
        }
    }
}
