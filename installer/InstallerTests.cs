using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class InstallerTests
{
    static int count;
    static void Assert(bool ok,string text)
    {
        if(!ok)throw new Exception("FAILED "+text);
        count++;Console.WriteLine("PASS "+text);
    }
    static void Reject(Action action,string text)
    {
        bool rejected=false;
        try{action();}catch(SetupError){rejected=true;}catch(IOException){rejected=true;}
        Assert(rejected,text);
    }
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiOpenDatabase(string file,IntPtr mode,out uint db);
    [DllImport("msi.dll")] static extern int MsiCloseHandle(uint handle);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiOpenPackageEx(string path,uint flags,out uint package);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiDoAction(uint package,string action);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiSetProperty(uint package,string key,string value);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetTargetPath(uint package,string key,System.Text.StringBuilder text,ref uint length);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetComponentState(uint package,string key,out int installed,out int request);
    [DllImport("msi.dll")] static extern uint MsiSetInternalUI(uint level,IntPtr hwnd);
    static void ValidateCosts(string staged,string local,string menu,Destination dest)
    {
        // Flag 1 creates a restricted handle incapable of changing the machine.
        // Only plan the destination and component selection. No Install action.
        uint handle=0,prior=MsiSetInternalUI(2,IntPtr.Zero);
        try{
            int result=MsiOpenPackageEx(staged,1,out handle);
            Assert(result==0,"restricted costing handle opens under read lock "+result);
            Assert(MsiSetProperty(handle,"LocalAppDataFolder",local+"\\")==0,"mock local folder");
            Assert(MsiSetProperty(handle,"ProgramMenuFolder",menu+"\\")==0,"mock programs menu");
            foreach(string action in new[]{"LaunchConditions","CostInitialize","FileCost","CostFinalize"}){
                result=MsiDoAction(handle,action);Assert(result==0,action+" "+result);
            }
            var folder=new System.Text.StringBuilder(8192);
            uint n=8192;
            Assert(MsiGetTargetPath(handle,"LinkAppDir",folder,ref n)==0 && String.Equals(folder.ToString().TrimEnd('\\'),dest.Folder,StringComparison.OrdinalIgnoreCase),"installer resolves the expected path "+folder);
            int installed,request;
            Assert(MsiGetComponentState(handle,"PortalLinkClient",out installed,out request)==0 && request==3,"client selected for local install");
        }finally{
            if(handle!=0)MsiCloseHandle(handle);
            MsiSetInternalUI(prior,IntPtr.Zero);
        }
    }
    [STAThread] static int Main()
    {
        var root=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
        if(Path.GetFileName(root)!="test-build")return 3;
        string fixture=Path.Combine(root,"sandbox-"+Guid.NewGuid().ToString("N"));
        string local=Path.Combine(fixture,"AppData","Local");
        string menu=Path.Combine(fixture,"Menu");
        Directory.CreateDirectory(local);Directory.CreateDirectory(menu);
        Assert(Options.Parse(new[]{"/S"}).Silent,"/S quiet");
        Assert(Options.Parse(new[]{"--silent"}).Silent,"--silent quiet");
        Assert(Options.Parse(new[]{"/uninstall","/S"}).Remove,"quiet removal");
        Assert(!Options.Parse(new string[0]).Silent,"interactive default");
        Reject(()=>Options.Parse(new[]{"--start"}),"no command-line launch");
        Reject(()=>Options.Parse(new[]{"--path",fixture}),"no arbitrary destination");
        Reject(()=>Destination.SafePath(@"\\host\share\Portal.exe"),"reject network paths");
        Reject(()=>Destination.SafePath("C:\\local\\..\\elsewhere"),"reject path traversal");
        Reject(()=>Destination.SafePath("C:\\local\\app.exe:other"),"reject streams");
        Reject(()=>new Owner("bad","bad","0"),"reject invalid owner");
        var dest=new Destination(local,menu);
        dest.Preflight(null,false,false);Assert(!Directory.Exists(dest.Folder),"preflight does not create destination");
        Reject(()=>dest.Preflight(null,true,false),"uninstall requires installed owner");
        Reject(()=>dest.Preflight(null,false,true),"no running client replacement");
        File.WriteAllText(dest.Shortcut,"unrelated");
        Reject(()=>dest.Preflight(null,false,false),"preserve same-named shortcut");
        File.Delete(dest.Shortcut);
        Directory.CreateDirectory(dest.Folder);
        File.WriteAllText(dest.Client,"unrelated");
        var record=new Owner(Identity.Code,Identity.Hash,Product.Version);
        Reject(()=>dest.Preflight(null,false,false),"no replacing existing client");
        Reject(()=>dest.Preflight(record,false,false),"upgrade checks existing hash");
        Reject(()=>dest.Preflight(record,true,false),"uninstall checks existing hash");
        Assert(File.ReadAllText(dest.Client)=="unrelated","unrelated file unchanged");
        File.Copy(Path.Combine(root,"author","Mock.exe"),dest.Client,true);
        dest.Preflight(record,false,false);dest.Preflight(record,true,false);dest.ValidatePayload();Assert(true,"owned fixture upgrade and removal preflight");
        using(var locked=File.Open(dest.Client,FileMode.Open,FileAccess.Read,FileShare.None))
            Reject(()=>dest.Preflight(record,false,false),"reject busy file");
        var newer=new Owner(Identity.Code,Identity.Hash,"6.0.0");
        Reject(()=>dest.Preflight(newer,false,false),"reject downgrade");
        int value=Runner.WithPackage(local,delegate(string staged){
            uint handle;
            int status=MsiOpenDatabase(staged,IntPtr.Zero,out handle);
            if(status==0)MsiCloseHandle(handle);
            Assert(status==0,"MSI staged package opens read-only under hash lock "+status);
            ValidateCosts(staged,local,menu,dest);
            return 1625;
        });
        Assert(value==1625 && Directory.GetDirectories(local,"PortalLink-Setup-*").Length==0,"mock MSI failure propagates and cleans staging");
        Reject(()=>Runner.WithPackage(local,delegate(string file){throw new IOException();}),"staging failure handled");
        Assert(Directory.GetDirectories(local,"PortalLink-Setup-*").Length==0,"cleanup on exception");
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        foreach(string state in new[]{"first","conflict","complete","uninstall","error"}){
            using(var form=new InstallerView(new Options {Remove=state=="uninstall"},state=="conflict")){
                if(state=="complete")form.Success(0);
                if(state=="error")form.Failure("请从托盘退出「传送门 Link」后重试。",1618);
                GC.KeepAlive(form.Handle);foreach(Control ctl in form.Controls)GC.KeepAlive(ctl.Handle);using(var bitmap=new Bitmap(form.Width,form.Height)){
                    form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
                    bitmap.Save(Path.Combine(root,state+".png"));
                }
                foreach(Control c in form.Controls)
                    if(c is CheckBox)Assert(!((CheckBox)c).Checked && (state!="conflict"||!c.Enabled),"no auto-start "+state);
            }
        }
        Console.WriteLine(count+" checks passed. Only synthetic files and MSI database reads. No installation, registry updates, network, input or application launch.");
        return 0;
    }
}


