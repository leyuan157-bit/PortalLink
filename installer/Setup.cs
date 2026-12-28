using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]
[assembly: AssemblyFileVersion(Product.Version+".0")]
[assembly: AssemblyVersion(Product.Version+".0")]
[assembly: AssemblyTitle("传送门 Link 安装程序")]
[assembly: AssemblyProduct(Product.Name)]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: AssemblyCompany(Product.Publisher)]

internal sealed class SetupError : Exception
{
    internal readonly int Code;
    internal SetupError(string message,int code=1603) :base(message){Code=code;}
}
internal sealed class Options
{
    internal bool Silent,Remove;
    internal static Options Parse(string[] args)
    {
        var options=new Options();
        foreach(string item in args) {
            switch(item.ToLowerInvariant()) {
                case "/s":case "/quiet":case "--silent": options.Silent=true;break;
                case "/uninstall":case "--uninstall": options.Remove=true;break;
                case "/install":case "--install": break;
                default:throw new SetupError("不支持的安装选项。",1639);
            }
        }
        return options;
    }
}
internal sealed class Owner
{
    internal readonly string Code,Hash;
    internal readonly Version Version;
    internal Owner(string code,string hash,string version)
    {
        Guid id; Version v;
        if(!Guid.TryParseExact(code,"B",out id) || id==Guid.Empty || hash==null || hash.Length!=64 ||
           !System.Version.TryParse(version,out v) || v.Build<0)throw new SetupError("安装记录不完整，请通过 Windows 设置修复或卸载。");
        foreach(char c in hash)if(!Uri.IsHexDigit(c))throw new SetupError("安装校验信息损坏。");
        Code=code;Hash=hash.ToUpperInvariant();Version=v;
    }
}
internal sealed class Destination
{
    internal readonly string Root,Folder,Client,Shortcut;
    internal Destination(string local,string programs)
    {
        if(String.IsNullOrWhiteSpace(local)||String.IsNullOrWhiteSpace(programs))throw new SetupError("无法确定当前用户的安装位置。");
        Root=local;
        Folder=Path.Combine(local,"Programs","PortalLink");
        Client=Path.Combine(Folder,"PortalLink.exe");
        Shortcut=Path.Combine(programs,Product.Name+".lnk");
    }
    internal static Destination Current()
    {
        return new Destination(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    }
    internal static void SafePath(string path)
    {
        if(String.IsNullOrEmpty(path)||path.Length<3||path.IndexOf(':',2)>=0||!Path.IsPathRooted(path)||path.StartsWith(@"\\")||
            !String.Equals(path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase)||
            new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
            throw new SetupError("仅支持本地固定磁盘上的普通用户目录。");
        bool child=false;
        while(!String.IsNullOrEmpty(path)) {
            try {
                FileAttributes attributes=File.GetAttributes(path);
                if((attributes & FileAttributes.ReparsePoint)!=0 || (child && (attributes & FileAttributes.Directory)==0))
                    throw new SetupError("安装路径包含链接或无效的父目录。为保护现有文件，操作已停止。");
            } catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            child=true;path=Path.GetDirectoryName(path);
        }
    }
    internal static string Digest(Stream file)
    {
        using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(file)).Replace("-","");
    }
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    static void InspectFile(string path,string expected)
    {
        if(Directory.Exists(path))throw new SetupError("目标文件名已被文件夹占用。");
        if(!File.Exists(path))return;
        using(var s=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            FileInfoNative info;
            if(!GetFileInformationByHandle(s.SafeFileHandle,out info)||info.Links!=1)
                throw new SetupError("安装文件包含硬链接或无法验证，已停止操作。");
            if(expected!=null && (s.Length>134217728 || Digest(s)!=expected))
                throw new SetupError("已有文件与本产品安装记录不匹配，已保留原文件。");
        }
    }
    internal void Preflight(Owner old,bool remove,bool running)
    {
        SafePath(Client);SafePath(Shortcut);
        if(running)throw new SetupError("请从托盘退出「传送门 Link」后重试。",1618);
        if(old==null){
            if(remove)throw new SetupError("当前用户未安装此程序。",1605);
            if(File.Exists(Client)||File.Exists(Shortcut)||Directory.Exists(Shortcut)||Directory.Exists(Client)||
                (Directory.Exists(Folder) && Directory.GetFileSystemEntries(Folder).Length!=0))
                throw new SetupError("安装目录或开始菜单已有同名内容，未覆盖任何文件。请先检查同名文件。");
            return;
        }
        if(!remove && old.Version > new Version(Product.Version))throw new SetupError("已有更新版本，不能覆盖为旧版。",1638);
        InspectFile(Client,old.Hash); InspectFile(Shortcut,null);
    }
    internal void ValidatePayload()
    {
        SafePath(Client);
        if(!File.Exists(Client))throw new SetupError("没有找到已安装的客户端，请检查 Windows 安装记录。");
        InspectFile(Client,Identity.Hash);
    }
}
internal static class NativeMsi
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiEnumRelatedProducts(string family,uint flags,uint index,StringBuilder result);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetProductInfo(string product,string property,StringBuilder value,ref uint length);
    [DllImport("msi.dll")] static extern uint MsiSetInternalUI(uint level,IntPtr hwnd);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiInstallProduct(string package,string command);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiConfigureProductEx(string product,int level,int state,string command);
    internal static Owner ReadOwner()
    {
        string product=null,hash=null;
        using(var key=Registry.CurrentUser.OpenSubKey(Product.RegPath,false)){
            if(key!=null) {
                product=key.GetValue("ProductCode",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                hash=key.GetValue("PayloadSHA256",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            }
        }
        var b=new StringBuilder(40);
        int status=MsiEnumRelatedProducts(Product.Family,0,0,b);
        if(status==259 && product==null&&hash==null)return null;
        if(status!=0 || product==null || !String.Equals(product,b.ToString(),StringComparison.OrdinalIgnoreCase) ||
            MsiEnumRelatedProducts(Product.Family,0,1,b)!=259)
            throw new SetupError("安装记录存在冲突，请在 Windows 设置的「已安装的应用」中检查传送门 Link。");
        uint n=40;
        if(MsiGetProductInfo(product,"VersionString",b,ref n)!=0)throw new SetupError("Windows Installer 无法核对安装版本。");
        return new Owner(product,hash,b.ToString());
    }
    internal static int Run(Owner old,string package,bool remove)
    {
        uint prior=MsiSetInternalUI(2,IntPtr.Zero);
        if(prior==0)throw new SetupError("无法初始化 Windows Installer。");
        try {
            const string flags="REBOOT=ReallySuppress MSIRESTARTMANAGERCONTROL=Disable";
            if(remove)return MsiConfigureProductEx(old.Code,0,2,flags+" REMOVE=ALL");
            bool repair=old!=null && old.Code==Identity.Code;
            return MsiInstallProduct(package,flags+(repair?" REINSTALL=ALL REINSTALLMODE=amus":""));
        } finally {MsiSetInternalUI(prior,IntPtr.Zero);}
    }
}
internal static class Runner
{
    internal static bool Active(string name)
    {
        var procs=Process.GetProcessesByName(name);
        try { return procs.Length>0; }
        finally { foreach(var p in procs)p.Dispose(); }
    }
    internal static bool OtherPortal()
    {
        try { return Active("Portal") || Active("PortalInput"); } catch { return true; }
    }
    internal static void EnsureOrdinaryUser()
    {
        using(var user=WindowsIdentity.GetCurrent())
            if(user.IsSystem || new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new SetupError("请使用普通用户权限打开安装包，无需以管理员身份运行。",1925);
    }
    // Only this program's embedded MSI is eligible. The destination is a fresh
    // private per-user staging directory, never a command-line path or URL.
    internal static int WithPackage(string root,Func<string,int> action)
    {
        string folder=Path.Combine(root,"PortalLink-Setup-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(folder,"PortalLink.msi");
        Destination.SafePath(file);
        if(Directory.Exists(folder))throw new SetupError("临时路径冲突。");
        Directory.CreateDirectory(folder);
        bool own=false;
        try {
            Destination.SafePath(file);
            using(var src=Assembly.GetExecutingAssembly().GetManifestResourceStream("PortalLink.msi"))
            using(var dst=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                own=true;src.CopyTo(dst);dst.Flush(true);
            }
            using(var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(Destination.Digest(stream)!=Identity.MsiHash)throw new SetupError("安装包校验失败，请重新取得原始安装包。",1620);
                return action(file);
            }
        } finally {
            try{
                Destination.SafePath(file);
                if(own && File.Exists(file))File.Delete(file);
                Directory.Delete(folder,false);
            } catch { }
        }
    }
    internal static int Execute(Options options)
    {
        EnsureOrdinaryUser();
        using(var mutex=new Mutex(false,@"Local\PortalLink.Setup."+Product.Family)){
            bool entered=false;
            try {
                try {entered=mutex.WaitOne(0);}catch(AbandonedMutexException){entered=true;}
                if(!entered)throw new SetupError("另一项安装任务正在进行。",1618);
                Destination dest=Destination.Current();
                Owner old=NativeMsi.ReadOwner();
                dest.Preflight(old,options.Remove,Active("PortalLink"));
                int code=options.Remove ? NativeMsi.Run(old,null,true) :
                    WithPackage(dest.Root,path=>NativeMsi.Run(old,path,false));
                if(code==0) {
                    if(options.Remove) {
                        if(NativeMsi.ReadOwner()!=null)throw new SetupError("卸载记录未清理完成。");
                    } else {
                        dest.ValidatePayload();
                        Owner record=NativeMsi.ReadOwner();
                        if(record==null || record.Hash!=Identity.Hash || record.Code!=Identity.Code)
                            throw new SetupError("无法确认 Windows 安装记录。");
                    }
                }
                if(code!=0 && code!=3010)throw new SetupError(Explain(code),code);
                return code;
            } finally {if(entered)mutex.ReleaseMutex();}
        }
    }
    internal static string Explain(int code)
    {
        switch(code){
            case 1602:return "操作已取消。";
            case 1618:return "另一项安装任务正在进行，请稍后重试。";
            case 1619:case 1620:return "Windows 无法打开安装包，请检查文件完整性。";
            case 1625:return "系统策略限制安装。请联系设备管理员。";
            case 1638:return "已有其他版本。请检查 Windows 设置中的安装记录。";
            case 1601:return "Windows Installer 服务不可用，请联系系统管理员。";
            default:return "Windows Installer 未完成操作。请检查空间、安装权限及占用情况。";
        }
    }
    internal static void Launch()
    {
        if(OtherPortal()||Active("PortalLink"))throw new SetupError("已有传送门在运行。请先退出，再从开始菜单打开「传送门 Link」。");
        var dest=Destination.Current();dest.ValidatePayload();
        using(var launched=Process.Start(new ProcessStartInfo(dest.Client){UseShellExecute=false,WorkingDirectory=dest.Folder})){}
    }
    [STAThread] static int Main(string[] args)
    {
        try {
            var options=Options.Parse(args);
            if(options.Silent)return Execute(options);
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            using(var view=new InstallerView(options,OtherPortal())){Application.Run(view);return view.Result;}
        } catch(SetupError failure){return failure.Code;}
        catch{return 1603;}
    }
}


