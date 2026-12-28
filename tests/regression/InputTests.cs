using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Portal;

class InputTests
{
    sealed class FakeParking : ICursorParking
    {
        public bool IsParked { get; private set; }
        public bool Park(System.Drawing.Point point) { IsParked = true; return true; }
        public void Restore() { IsParked = false; }
        public void Dispose() { IsParked = false; }
    }
    static int checks;
    static void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static object Static(string name, params object[] args)
    { return typeof(InputBridge).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null,args); }
    static object Field(InputBridge bridge, string name)
    { return typeof(InputBridge).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bridge); }
    static void SetField(InputBridge bridge, string name, object value)
    { typeof(InputBridge).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(bridge, value); }
    static void NoteButton(InputBridge bridge, int message, int now)
    { typeof(InputBridge).GetMethod("NoteLocalButtonActivity", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(bridge, new object[] { message, now }); }
    static bool RejectPng(byte[] data)
    { try { Static("ValidatePng", data); return false; } catch (TargetInvocationException e) { return e.InnerException is InvalidDataException; } }
    [STAThread]
    static int Main()
    {
        // Only create an invisible WinForms handle. Features remain disabled: no hooks,
        // clipboard listener, keyboard/mouse injection, or clipboard reads/writes.
        using (Control ui = new Control())
        {
            var sent = new List<byte[]>();
            using (InputBridge bridge = new InputBridge(ui, delegate(byte[] data) { sent.Add(data); }, new FakeParking()))
            {
                Check(!bridge.ClipboardEnabled && !bridge.KeyboardMouseEnabled && !bridge.PeerReady,"defaults disabled");
                bridge.Receive(new byte[] { 0x21, 65 });
                bridge.PeerReady = true;
                bridge.Receive(new byte[] { 0x21, 65 });
                bridge.Receive(new byte[] { 0x22, 1, 2, 3 });
                bridge.Receive(new byte[] { 0x20, 1 });
                bridge.ReleaseControl();
                Check(sent.Count == 0,"disabled features ignore received clipboard/input");
                Check((IntPtr)typeof(InputBridge).GetField("_keyboardHook", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bridge) == IntPtr.Zero,"no keyboard hook installed");
                Check((IntPtr)typeof(InputBridge).GetField("_mouseHook", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bridge) == IntPtr.Zero,"no mouse hook installed");
                Check(!(bool)typeof(InputBridge).GetField("_listenerInstalled", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bridge),"no clipboard listener installed");
                bridge.PeerSide = "left"; Check(bridge.PeerSide == "left","side change");
                bool badSide=false; try { bridge.PeerSide="above"; } catch (ArgumentException) { badSide=true; }
                Check(badSide,"invalid side rejected");
                foreach(int message in new int[] {0x201,0x202,0x204,0x205,0x207,0x208,0x20B,0x20C})
                {
                    SetField(bridge,"_edgeArmed",true); SetField(bridge,"_cooldown",false);
                    NoteButton(bridge,message,1234);
                    Check(!(bool)Field(bridge,"_edgeArmed") && (bool)Field(bridge,"_cooldown") && (int)Field(bridge,"_cooldownStarted")==1234,"physical button message "+message+" starts edge grace period");
                }
                NoteButton(bridge,0x202,1510);
                Check((int)Field(bridge,"_cooldownStarted")==1510,"release or second click restarts grace period");
                SetField(bridge,"_pending",true); SetField(bridge,"_session",Guid.NewGuid());
                NoteButton(bridge,0x201,1800);
                Check(!(bool)Field(bridge,"_pending") && (Guid)Field(bridge,"_session")==Guid.Empty,"local click cancels pending acknowledgement");
                SetField(bridge,"_outgoing",true); SetField(bridge,"_cooldown",false);
                NoteButton(bridge,0x201,1900);
                Check(!(bool)Field(bridge,"_cooldown") && (bool)Field(bridge,"_outgoing"),"forwarded click preserves active remote control");
                SetField(bridge,"_outgoing",false);
                NoteButton(bridge,0x200,2000);
                Check(!(bool)Field(bridge,"_cooldown"),"ordinary movement does not start click grace period");
            }
        }
        var inputType=typeof(InputBridge).GetNestedType("Input",BindingFlags.NonPublic);
        Check(Marshal.SizeOf(inputType)==(IntPtr.Size==8?40:28),"native INPUT structure ABI");
        Check((bool)Static("Equal",new byte[]{1,2},new byte[]{1,2}),"digest equality");
        Check(!(bool)Static("Equal",new byte[]{1,2},new byte[]{1,3}),"digest mismatch");
        Check(!(bool)Static("Equal",new byte[]{1,2},null),"missing digest not equal");
        Check((bool)Static("ShouldBeginEdge",true,true,true,false,false),"idle unheld edge is eligible");
        for(int button=0;button<5;button++)
        {
            object[] states=new object[]{0,0,0,0,0}; states[button]=0x8000;
            bool held=(bool)Static("AnyButtonPressed",states);
            Check(held && !(bool)Static("ShouldBeginEdge",true,true,true,false,held),"button "+button+" blocks takeover during drag");
        }
        Check(!(bool)Static("ShouldBeginEdge",false,true,true,false,false),"offline blocks takeover");
        Check(!(bool)Static("ShouldBeginEdge",true,false,true,false,false),"opt-out blocks takeover");
        Check(!(bool)Static("ShouldBeginEdge",true,true,false,false,false),"busy session blocks takeover");
        Check(!(bool)Static("ShouldBeginEdge",true,true,true,true,false),"cooldown blocks takeover");
        Check(RejectPng(new byte[]{0x22,1,2}),"short image rejected");
        byte[] png=new byte[34]; png[0]=0x22; Array.Copy(new byte[]{137,80,78,71,13,10,26,10},0,png,1,8);
        png[13]=(byte)'I';png[14]=(byte)'H';png[15]=(byte)'D';png[16]=(byte)'R';png[20]=1;png[24]=1;
        Static("ValidatePng",png); Check(true,"bounded PNG header accepted before decoder");
        png[17]=0x7F; Check(RejectPng(png),"oversized image rejected before decoder");
        png[17]=0;png[20]=0;Check(RejectPng(png),"zero-width image rejected");
        Console.WriteLine("Input tests completed: "+checks+" checks. No hooks installed or clipboard modified.");
        return 0;
    }
}
