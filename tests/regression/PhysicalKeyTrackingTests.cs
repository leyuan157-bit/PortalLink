using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using Portal;

internal static class PhysicalKeyTrackingTests
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    static int checks;
    sealed class Parking:ICursorParking
    { public bool IsParked{get{return false;}} public bool Park(Point p){return true;} public void Restore(){} public void Dispose(){} }
    sealed class Fixture:IDisposable
    {
        internal readonly Control Ui=new Control();internal readonly InputBridge Bridge;
        internal Fixture(){Bridge=new InputBridge(Ui,delegate(byte[] b){},new Parking());Bridge.KeyboardMouseEnabled=true;Bridge.PeerReady=true;}
        internal HashSet<int> Keys{get{return (HashSet<int>)typeof(InputBridge).GetField("_physicalKeys",Private).GetValue(Bridge);}}
        internal int IdCount{get{return ((Dictionary<int,int>)typeof(InputBridge).GetField("_physicalKeyIds",Private).GetValue(Bridge)).Count;}}
        internal void Key(int vk,int scan,bool extended,bool down){typeof(InputBridge).GetMethod("TrackPhysicalKey",Private).Invoke(Bridge,new object[]{vk,scan,extended,down});}
        internal bool Ordinary{get{return (bool)typeof(InputBridge).GetMethod("AnyOrdinaryKeyDown",Private).Invoke(Bridge,null);}}
        public void Dispose(){Bridge.Dispose();Ui.Dispose();}
    }
    static void Check(bool okay,string text){if(!okay)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
    [STAThread] static int Main()
    {
        try
        {
            foreach(bool numFirst in new[]{false,true})using(var f=new Fixture())
            {
                f.Key(numFirst?0x62:0x28,0x50,false,true);f.Key(numFirst?0x65:0x0C,0x4C,false,true);
                Check(f.Ordinary&&f.Keys.Count==2&&f.IdCount==2,"Num2/Num5 two physical downs are held");
                f.Key(numFirst?0x28:0x62,0x50,false,true);f.Key(numFirst?0x0C:0x65,0x4C,false,true);
                Check(f.Keys.Count==2&&f.IdCount==2,"VK-changing autorepeat cannot add phantom down");
                f.Key(numFirst?0x28:0x62,0x50,false,false);f.Key(numFirst?0x0C:0x65,0x4C,false,false);
                Check(!f.Ordinary&&f.Keys.Count==0&&f.IdCount==0,"opposite NumLock/Shift VK ups clear source edge gate");
            }
            using(var f=new Fixture())
            {
                f.Key(0x28,0x50,false,true);f.Key(0x28,0x50,true,true);f.Key(0x62,0x50,false,false);
                Check(f.Keys.SetEquals(new[]{0x28})&&f.IdCount==1&&f.Ordinary,"keypad up preserves independent same-VK arrow");
                f.Key(0x28,0x50,true,false);Check(!f.Ordinary&&f.Keys.Count==0,"last physical arrow up clears shared VK");
            }
            using(var f=new Fixture())
            {
                f.Key(0xA2,0x1D,false,true);f.Key(0xA3,0x1D,true,true);f.Key(0xA2,0x1D,false,false);
                Check(f.Keys.SetEquals(new[]{0xA3})&&!f.Ordinary,"extended right Ctrl remains modifier after left Ctrl release");
                f.Keys.Add(0xA0);f.Key(0xA0,0x2A,false,false);
                Check(!f.Keys.Contains(0xA0),"first observed modifier up clears pre-handoff held snapshot");
                f.Bridge.KeyboardMouseEnabled=false;
                Check(f.Keys.Count==0&&f.IdCount==0,"hook removal clears both source ledgers");
                f.Bridge.KeyboardMouseEnabled=true;Check(!f.Ordinary,"reinstalled fake hooks do not inherit source phantom key");
            }
            using(var f=new Fixture())
            {
                f.Key(0x62,0,false,true);f.Key(0x62,0,false,false);
                Check(f.Keys.Count==0&&f.IdCount==0,"scan-less input retains VK identity");
            }
            Console.WriteLine("PhysicalKeyTrackingTests: "+checks+" PASS; fake state only.");return 0;
        }
        catch(Exception error){Console.Error.WriteLine("FAIL "+error.Message);return 1;}
    }
}
