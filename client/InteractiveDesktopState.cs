using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Portal
{
    internal enum InteractiveDesktopKind
    {
        OtherOrUnavailable = 0,
        CurrentUserDefault = 1,
        Winlogon = 2
    }

    // Read-only observation for choosing a backend. This is NOT a WTS lock test,
    // an authorization grant, or an atomic desktop lease. Call on the input/UI
    // thread: a different thread can be attached to a different desktop.
    internal static class InteractiveDesktopState
    {
        internal static bool IsOrdinaryUserProcess()
        { try { return new NativeReader().IsCurrentUserProcess(); } catch { return false; } }
        internal static InteractiveDesktopKind Read()
        {
            return Read(new NativeReader());
        }

        // Tests use only this fake-reader overload; they do not inspect or switch
        // the real input desktop, create windows, install hooks, or inject input.
        internal static InteractiveDesktopKind Read(IInteractiveDesktopReader reader)
        {
            if (reader == null) return InteractiveDesktopKind.OtherOrUnavailable;
            IntPtr input = IntPtr.Zero;
            try
            {
                if (!reader.IsActiveConsole()) return InteractiveDesktopKind.OtherOrUnavailable;
                string station = reader.WindowStationName();
                string thread = reader.ThreadDesktopName();
                if (!NameIs(station, "WinSta0") || (!NameIs(thread, "Default") && !NameIs(thread, "Winlogon")))
                    return InteractiveDesktopKind.OtherOrUnavailable;
                input = reader.OpenInputDesktop();
                if (input == IntPtr.Zero) return InteractiveDesktopKind.OtherOrUnavailable;
                string name = reader.DesktopName(input);
                // OpenInputDesktop may return the future input desktop of a
                // disconnected session. It may also cease to be active during
                // these reads. Fail closed for either observation.
                if (!reader.IsInputDesktop(input) || !reader.IsActiveConsole())
                    return InteractiveDesktopKind.OtherOrUnavailable;
                if (NameIs(name, "Winlogon")) return InteractiveDesktopKind.Winlogon;
                if (NameIs(thread, "Default") && NameIs(name, "Default") && reader.IsCurrentUserProcess())
                    return InteractiveDesktopKind.CurrentUserDefault;
            }
            catch { }
            finally
            {
                // Only OpenInputDesktop returns an owned handle. Never close
                // GetThreadDesktop or GetProcessWindowStation borrowed handles.
                if (input != IntPtr.Zero) { try { reader.CloseDesktop(input); } catch { } }
            }
            return InteractiveDesktopKind.OtherOrUnavailable;
        }

        private static bool NameIs(string value, string expected)
        { return String.Equals(value, expected, StringComparison.OrdinalIgnoreCase); }

        private sealed class NativeReader : IInteractiveDesktopReader
        {
            public bool IsCurrentUserProcess()
            {
                // The ordinary process is not allowed to turn this classification
                // into a SYSTEM Default backend, even if accidentally elevated.
                IntPtr token;
                if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 8, out token)) return false; // TOKEN_QUERY.
                try
                {
                    using (WindowsIdentity identity = new WindowsIdentity(token))
                    {
                        SecurityIdentifier sid = identity.User;
                        return sid != null && !sid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
                            !sid.IsWellKnown(WellKnownSidType.LocalServiceSid) &&
                            !sid.IsWellKnown(WellKnownSidType.NetworkServiceSid) &&
                            !sid.IsWellKnown(WellKnownSidType.AnonymousSid);
                    }
                }
                finally { Native.CloseHandle(token); }
            }
            public bool IsActiveConsole()
            {
                uint own;
                return Native.ProcessIdToSessionId(Native.GetCurrentProcessId(), out own) &&
                    own != 0 && own == Native.WTSGetActiveConsoleSessionId();
            }
            public string WindowStationName() { return ObjectName(Native.GetProcessWindowStation()); }
            public string ThreadDesktopName() { return ObjectName(Native.GetThreadDesktop(Native.GetCurrentThreadId())); }
            public IntPtr OpenInputDesktop() { return Native.OpenInputDesktop(0, false, 1); } // DESKTOP_READOBJECTS only.
            public string DesktopName(IntPtr desktop) { return ObjectName(desktop); }
            public bool IsInputDesktop(IntPtr desktop)
            {
                int value, needed;
                return Native.GetUserObjectInformationFlag(desktop, 6, out value, 4, out needed) && needed == 4 && value != 0; // UOI_IO.
            }
            public void CloseDesktop(IntPtr desktop) { Native.CloseDesktop(desktop); }
            private static string ObjectName(IntPtr handle)
            {
                if (handle == IntPtr.Zero) return null;
                StringBuilder result = new StringBuilder(256); int needed;
                return Native.GetUserObjectInformationName(handle, 2, result, result.Capacity * 2, out needed) &&
                    needed <= result.Capacity * 2 ? result.ToString() : null;
            }
        }

        private static class Native
        {
            [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
            [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
            [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
            [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
            [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
            [DllImport("kernel32.dll")] internal static extern uint WTSGetActiveConsoleSessionId();
            [DllImport("user32.dll")] internal static extern IntPtr GetProcessWindowStation();
            [DllImport("user32.dll")] internal static extern IntPtr GetThreadDesktop(uint threadId);
            [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
            [DllImport("user32.dll")] internal static extern bool CloseDesktop(IntPtr desktop);
            [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern bool GetUserObjectInformationName(IntPtr handle, int index, StringBuilder text, int length, out int needed);
            [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
            internal static extern bool GetUserObjectInformationFlag(IntPtr handle, int index, out int value, int length, out int needed);
        }
    }

    internal interface IInteractiveDesktopReader
    {
        bool IsActiveConsole();
        bool IsCurrentUserProcess();
        string WindowStationName();
        string ThreadDesktopName();
        IntPtr OpenInputDesktop();
        string DesktopName(IntPtr desktop);
        bool IsInputDesktop(IntPtr desktop);
        void CloseDesktop(IntPtr desktop);
    }
}
