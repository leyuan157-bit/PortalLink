using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Portal;

// Fake constructor only. Native INPUT values are inspected, never submitted.
internal static class NumericKeypadTests
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static int checks;
    static readonly int[] Scans = { 0x52,0x4F,0x50,0x51,0x4B,0x4C,0x4D,0x47,0x48,0x49,0x53 };
    static readonly int[] Navigation = { 0x2D,0x23,0x28,0x22,0x25,0x0C,0x27,0x24,0x26,0x21,0x2E };
    sealed class Parking : ICursorParking
    { public bool IsParked { get { return false; } } public bool Park(Point point) { return true; } public void Restore() {} public void Dispose() {} }
    sealed class Fixture : IDisposable
    {
        internal readonly Control Ui = new Control();
        internal readonly InputBridge Bridge;
        internal readonly Guid Id = Guid.NewGuid();
        internal Fixture()
        {
            Bridge = new InputBridge(Ui, delegate(byte[] packet) {}, new Parking());
            Bridge.KeyboardMouseEnabled = true; Bridge.PeerReady = true;
            Bridge.Receive(Frame(1, Id, delegate(BinaryWriter w) { w.Write(1); w.Write(5000); }));
        }
        internal IDictionary Keys { get { return (IDictionary)Read(Bridge, "_injectedKeys"); } }
        internal void Key(int vk, int scan, bool extended, bool down)
        { Bridge.Receive(Frame(7, Id, delegate(BinaryWriter w) { w.Write(vk); w.Write(scan); w.Write(extended); w.Write(down); })); }
        internal object Find(int scan, bool extended)
        {
            foreach(object state in Keys.Values) if ((int)Read(state,"Scan") == scan && (bool)Read(state,"Extended") == extended) return state;
            throw new Exception("Missing held state");
        }
        public void Dispose() { Bridge.Dispose(); Ui.Dispose(); }
    }
    static object Read(object target, string name) { return target.GetType().GetField(name, Fields).GetValue(target); }
    static object Native(object state, bool down)
    {
        object input = typeof(InputBridge).GetMethod("KeyInput", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null,new[] { state,(object)down });
        return Read(Read(input,"union"),"keyboard");
    }
    static byte[] Frame(byte op, Guid id, Action<BinaryWriter> payload)
    { using(var s=new MemoryStream()) using(var w=new BinaryWriter(s)) { w.Write((byte)0x20);w.Write(op);w.Write(id.ToByteArray());payload(w);return s.ToArray(); } }
    static void Check(bool okay,string name) { if(!okay)throw new Exception(name);checks++;Console.WriteLine("PASS "+name); }
    static void NumericMapping()
    {
        for(int shifted=0;shifted<2;shifted++) for(int num=0;num<2;num++) for(int i=0;i<Scans.Length;i++) using(var f=new Fixture())
        {
            if(shifted!=0)f.Key(0xA0,0x2A,false,true);
            int vk=num!=0?0x60+i:Navigation[i];if(i==10&&num!=0)vk=0x6E;
            f.Key(vk,Scans[i],false,true);object state=f.Find(Scans[i],false);object down=Native(state,true),up=Native(state,false);
            int character=i==10?'.':'0'+i;
            Check((uint)Read(down,"flags")==4 && (ushort)Read(down,"vk")==0 && (ushort)Read(down,"scan")==character &&
                (uint)Read(up,"flags")==6,"fixed numeric Unicode down/up: shift="+shifted+" num="+num+" digit="+i);
            f.Key(Navigation[i],Scans[i],false,false);
            Check(f.Keys.Count==shifted,"different VK on key-up releases original physical key");
        }
    }
    static void Boundaries()
    {
        for(int mixed=0;mixed<2;mixed++) using(var f=new Fixture())
        {
            f.Key(0x62,0x50,false,true);f.Key(0x65,0x4C,false,true);
            f.Key(0x28,0x50,false,true);f.Key(0x0C,0x4C,false,true);
            Check(f.Keys.Count==2&&(uint)Read(Native(f.Find(0x50,false),false),"flags")==6&&
                (uint)Read(Native(f.Find(0x4C,false),false),"flags")==6,"Num2/Num5 repeats retain two paired Unicode releases");
            f.Key(mixed==0?0x28:0x62,0x50,false,false);f.Key(mixed==0?0x65:0x0C,0x4C,false,false);
            Check(f.Keys.Count==0,"mixed Num2/Num5 up VKs clear both receiver states "+mixed);
        }
        for(int i=0;i<Scans.Length;i++) using(var f=new Fixture())
        {
            f.Key(Navigation[i],Scans[i],true,true);object key=Native(f.Find(Scans[i],true),true);
            Check((uint)Read(key,"flags")==9&&(ushort)Read(key,"scan")==Scans[i],"extended navigation unchanged "+i);
        }
        foreach(int modifier in new[]{0x11,0xA2,0xA3,0x12,0xA4,0xA5,0x5B,0x5C}) using(var f=new Fixture())
        {
            f.Key(modifier,0,false,true);f.Key(0x62,0x50,false,true);object state=f.Find(0x50,false);
            Check((uint)Read(Native(state,true),"flags")==8,"shortcut keeps raw key "+modifier);
            f.Key(modifier,0,false,false);f.Key(0x28,0x50,false,true);
            Check(Object.ReferenceEquals(state,f.Find(0x50,false))&&(uint)Read(Native(state,false),"flags")==10,"repeat/up keep first-down shortcut mapping "+modifier);
        }
        using(var f=new Fixture())
        {
            f.Key(0x62,0x50,false,true);object state=f.Find(0x50,false);
            f.Key(0x11,0,false,true);f.Key(0x28,0x50,false,true);
            Check(Object.ReferenceEquals(state,f.Find(0x50,false))&&(uint)Read(Native(state,false),"flags")==6,"modifier arriving mid-press cannot change release mapping");
            f.Bridge.PeerReady=false;Check(f.Keys.Count==0,"disconnect clears mapped held keys");
        }
        using(var f=new Fixture())
        {
            f.Key(0x28,0x50,true,true);f.Key(0x28,0x50,false,true);
            Check(f.Keys.Count==2,"extended navigation and numeric key have distinct identities");
            f.Key(0x62,0x50,false,false);Check(f.Keys.Count==1,"numeric up cannot release independent navigation key");
            f.Bridge.ReleaseControl();Check(f.Keys.Count==0,"manual release clears remaining navigation key");
        }
        foreach(int vk in new[]{0x60,0x69,0x6E}) using(var f=new Fixture())
        { f.Key(vk,0,false,true);Check((uint)Read(Native(f.Find(0,false),true),"flags")==4,"scan-less explicit numpad VK maps "+vk); }
        foreach(int scan in new[]{0x45,0x37,0x4A,0x4E,0x35,0x1C}) using(var f=new Fixture())
        { f.Key(0x90,scan,false,true);Check((uint)Read(Native(f.Find(scan,false),true),"flags")==8,"NumLock/operators/Enter unchanged "+scan); }
    }
    [STAThread] static int Main()
    { try { NumericMapping();Boundaries();Console.WriteLine("NumericKeypadTests: "+checks+" PASS; fake input only.");return 0; }catch(Exception error){Console.Error.WriteLine("FAIL "+error.Message);return 1;} }
}
