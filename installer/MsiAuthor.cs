// Offline authoring only. This program creates a Windows Installer database.
// It never runs Windows Installer actions and is not included in the installer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static class MsiAuthor
{
    const string Dll="msi.dll";
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiVerifyPackage(string path);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiOpenDatabase(string file,IntPtr mode,out uint db);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiDatabaseOpenView(uint db,string query,out uint view);
    [DllImport(Dll)] static extern int MsiViewExecute(uint view,uint record);
    [DllImport(Dll)] static extern int MsiViewFetch(uint view,out uint record);
    [DllImport(Dll)] static extern uint MsiCreateRecord(uint fields);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiRecordSetString(uint record,uint n,string value);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiRecordGetString(uint record,uint n,StringBuilder result,ref uint size);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiRecordSetStream(uint record,uint n,string path);
    [DllImport(Dll)] static extern int MsiRecordReadStream(uint record,uint n,byte[] data,ref uint size);
    [DllImport(Dll)] static extern int MsiRecordSetInteger(uint record,uint n,int value);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiGetSummaryInformation(uint db,string file,uint count,out uint summary);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiSummaryInfoSetProperty(uint sum,uint index,uint kind,int number,IntPtr time,string text);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiSummaryInfoGetProperty(uint sum,uint index,out uint kind,out int number,IntPtr time,StringBuilder text,ref uint count);
    [DllImport(Dll,CharSet=CharSet.Unicode)] static extern int MsiDatabaseImport(uint db,string dir,string filename);
    [DllImport(Dll)] static extern int MsiSummaryInfoPersist(uint info);
    [DllImport(Dll)] static extern int MsiDatabaseCommit(uint db);
    [DllImport(Dll)] static extern int MsiCloseHandle(uint id);
    static uint db;
    static void Ok(int result,string operation)
    {
        if(result!=0)throw new InvalidOperationException(operation+" failed with MSI error "+result);
    }
    sealed class Blob
    {
        public readonly string File;
        public Blob(string file){File=file;}
    }
    static void Exec(string sql,params object[] fields)
    {
        uint view=0,record=0;
        try {
            Ok(MsiDatabaseOpenView(db,sql,out view),sql);
            if(fields.Length>0) {
                record=MsiCreateRecord((uint)fields.Length);
                if(record==0)throw new InvalidOperationException("MSI record allocation failed.");
                for(uint index=1;index<=fields.Length;index++){
                    object field=fields[index-1];
                    if(field==null)continue;
                    if(field is int) Ok(MsiRecordSetInteger(record,index,(int)field),sql);
                    else if(field is Blob)Ok(MsiRecordSetStream(record,index,((Blob)field).File),sql);
                    else Ok(MsiRecordSetString(record,index,(string)field),sql);
                }
            }
            Ok(MsiViewExecute(view,record),sql);
        } finally { if(record!=0)MsiCloseHandle(record);if(view!=0)MsiCloseHandle(view); }
    }
    static Dictionary<string,string> inserts=new Dictionary<string,string>();
    static void Schema(string name,string key,params string[] fields)
    {
        var cols=new List<string>();var defs=new List<string>();var args=new List<string>();
        foreach(string field in fields) {
            int space=field.IndexOf(' ');
            string col="`"+field.Substring(0,space)+"`";
            defs.Add(col+field.Substring(space));cols.Add(col);args.Add("?");
        }
        Exec("CREATE TABLE `"+name+"` ("+String.Join(", ",defs)+" PRIMARY KEY `"+key.Replace(",","`, `")+"`)");
        inserts.Add(name,"INSERT INTO `"+name+"` ("+String.Join(",",cols)+") VALUES ("+String.Join(",",args)+")");
    }
    static void Row(string table,params object[] values){Exec(inserts[table],values);}
    static void Prop(string key,string value){Row("Property",key,value);}
    static void Metadata(string folder)
    {
        string idt=Path.Combine(folder,"codepage.idt");
        File.WriteAllText(idt,"\r\n\r\n936\t_ForceCodepage\r\n",Encoding.ASCII);
        Ok(MsiDatabaseImport(db,folder,"codepage.idt"),"Set code page");
        uint h;
        Ok(MsiGetSummaryInformation(db,null,16,out h),"Summary");
        try {
            Action<uint,string> text=(id,value)=>Ok(MsiSummaryInfoSetProperty(h,id,30,0,IntPtr.Zero,value),"Summary "+id);
            Action<uint,int> number=(id,value)=>Ok(MsiSummaryInfoSetProperty(h,id,id==1?2U:3U,value,IntPtr.Zero,null),"Summary "+id);
            number(1,936); text(2,"Installation Database"); text(3,Product.Name);
            text(4,Product.Publisher); text(5,"Installer,MSI,PortalLink");text(7,"x64;2052");
            text(9,Guid.NewGuid().ToString("B").ToUpperInvariant());
            number(14,500); number(15,2|8); text(18,"Portal Link Build"); number(19,2);
            Ok(MsiSummaryInfoPersist(h),"Persist summary");
        } finally {MsiCloseHandle(h);}
    }
    static void Sequence(string table,string action,int n,string condition=null){Row(table,action,condition,n);}
    static void Create(string folder,string exe,string cab,string icon,string productCode)
    {
        Metadata(folder);
        Schema("Property","Property","Property CHAR(72) NOT NULL","Value CHAR(0) NOT NULL LOCALIZABLE");
        Prop("ProductCode",productCode);Prop("ProductName",Product.Name);
        Prop("ProductVersion",Product.Version);Prop("Manufacturer",Product.Publisher);
        Prop("ProductLanguage","2052");Prop("UpgradeCode",Product.Family);
        Prop("ARPPRODUCTICON","PortalLink.ico");Prop("ARPNOMODIFY","1");Prop("ARPNOREPAIR","1");
        Prop("MSIRESTARTMANAGERCONTROL","Disable");Prop("REBOOT","ReallySuppress");
        Prop("SecureCustomProperties","PL_OLDER;PL_NEWER");
        Prop("INSTALLLEVEL","1");
        Schema("Directory","Directory","Directory CHAR(72) NOT NULL","Directory_Parent CHAR(72)","DefaultDir CHAR(255) NOT NULL LOCALIZABLE");
        Row("Directory","TARGETDIR",null,"SourceDir");
        Row("Directory","LocalAppDataFolder","TARGETDIR",".");
        Row("Directory","ProgramMenuFolder","TARGETDIR",".");
        Row("Directory","UserPrograms","LocalAppDataFolder","Programs");
        Row("Directory","LinkAppDir","UserPrograms","PORTAL~1|PortalLink");
        Schema("Component","Component","Component CHAR(72) NOT NULL","ComponentId CHAR(38)","Directory_ CHAR(72) NOT NULL","Attributes SHORT NOT NULL","Condition CHAR(255)","KeyPath CHAR(72)");
        Row("Component","PortalLinkClient","{45AB97C2-67E1-463E-BEF2-DEC5EBC7D270}","LinkAppDir",260,null,"ProductOwner");
        Schema("Registry","Registry","Registry CHAR(72) NOT NULL","Root SHORT NOT NULL","Key CHAR(255) NOT NULL LOCALIZABLE","Name CHAR(255) LOCALIZABLE","Value CHAR(0) LOCALIZABLE","Component_ CHAR(72) NOT NULL");
        Row("Registry","ProductOwner",1,Product.RegPath,"ProductCode","[ProductCode]","PortalLinkClient");
        Row("Registry","PayloadHash",1,Product.RegPath,"PayloadSHA256",Hash(exe),"PortalLinkClient");
        Schema("Feature","Feature","Feature CHAR(38) NOT NULL","Feature_Parent CHAR(38)","Title CHAR(64) LOCALIZABLE","Description CHAR(255) LOCALIZABLE","Display SHORT","Level SHORT NOT NULL","Directory_ CHAR(72)","Attributes SHORT NOT NULL");
        Row("Feature","Client",null,Product.Name,null,1,1,null,24);
        Schema("FeatureComponents","Feature_,Component_","Feature_ CHAR(38) NOT NULL","Component_ CHAR(72) NOT NULL");
        Row("FeatureComponents","Client","PortalLinkClient");
        Schema("File","File","File CHAR(72) NOT NULL","Component_ CHAR(72) NOT NULL","FileName CHAR(255) NOT NULL LOCALIZABLE","FileSize LONG NOT NULL","Version CHAR(72)","Language CHAR(20)","Attributes SHORT","Sequence SHORT NOT NULL");
        Row("File","PortalExe","PortalLinkClient","PORTAL~1.EXE|PortalLink.exe",checked((int)new FileInfo(exe).Length),Product.Version+".0",null,512|16384,1);
        Schema("Media","DiskId","DiskId SHORT NOT NULL","LastSequence SHORT NOT NULL","DiskPrompt CHAR(64) LOCALIZABLE","Cabinet CHAR(255)","VolumeLabel CHAR(32)","Source CHAR(72)");
        Row("Media",1,1,null,"#Portal.cab",null,null);
        Exec("INSERT INTO `_Streams` (`Name`,`Data`) VALUES (?,?)","Portal.cab",new Blob(cab));
        Schema("Icon","Name","Name CHAR(72) NOT NULL","Data OBJECT NOT NULL");
        Row("Icon","PortalLink.ico",new Blob(icon));
        Schema("Shortcut","Shortcut","Shortcut CHAR(72) NOT NULL","Directory_ CHAR(72) NOT NULL","Name CHAR(128) NOT NULL LOCALIZABLE","Component_ CHAR(72) NOT NULL","Target CHAR(72) NOT NULL","Arguments CHAR(255)","Description CHAR(255) LOCALIZABLE","Hotkey SHORT","Icon_ CHAR(72)","IconIndex SHORT","ShowCmd SHORT","WkDir CHAR(72)","DisplayResourceDLL CHAR(255)","DisplayResourceId SHORT","DescriptionResourceDLL CHAR(255)","DescriptionResourceId SHORT");
        Row("Shortcut","LinkShortcut","ProgramMenuFolder","PTLLINK|"+Product.Name,"PortalLinkClient","[#PortalExe]",null,Product.Name,null,null,null,1,"LinkAppDir",null,null,null,null);
        Schema("Upgrade","UpgradeCode,VersionMin,VersionMax,Language,Attributes","UpgradeCode CHAR(38) NOT NULL","VersionMin CHAR(20)","VersionMax CHAR(20)","Language CHAR(255)","Attributes LONG NOT NULL","Remove CHAR(255)","ActionProperty CHAR(72) NOT NULL");
        Row("Upgrade",Product.Family,null,Product.Version,null,512,null,"PL_OLDER");
        Row("Upgrade",Product.Family,Product.Version,null,null,2,null,"PL_NEWER");
        Schema("LaunchCondition","Condition","Condition CHAR(255) NOT NULL","Description CHAR(255) NOT NULL LOCALIZABLE");
        Row("LaunchCondition","Installed OR (VersionNT64 AND NOT ALLUSERS)","请使用当前用户在 64 位 Windows 上安装。");
        Row("LaunchCondition","Installed OR NOT PL_NEWER","已安装更新的版本，请使用新版。");
        Schema("RemoveFile","FileKey","FileKey CHAR(72) NOT NULL","Component_ CHAR(72) NOT NULL","FileName CHAR(255) LOCALIZABLE","DirProperty CHAR(72) NOT NULL","InstallMode SHORT NOT NULL");
        Row("RemoveFile","EmptyLinkOnly","PortalLinkClient",null,"LinkAppDir",2);
        Schema("InstallExecuteSequence","Action","Action CHAR(72) NOT NULL","Condition CHAR(255)","Sequence SHORT");
        const string seq="InstallExecuteSequence";
        Sequence(seq,"FindRelatedProducts",25,"NOT Installed");Sequence(seq,"LaunchConditions",100);
        Sequence(seq,"CostInitialize",800);Sequence(seq,"FileCost",900);Sequence(seq,"CostFinalize",1000);
        Sequence(seq,"InstallValidate",1400);Sequence(seq,"InstallInitialize",1500);
        Sequence(seq,"RemoveExistingProducts",1510,"NOT Installed AND PL_OLDER");
        Sequence(seq,"ProcessComponents",1600);Sequence(seq,"UnpublishFeatures",1800);
        Sequence(seq,"RemoveRegistryValues",2600);Sequence(seq,"RemoveShortcuts",3200);Sequence(seq,"RemoveFiles",3500);
        Sequence(seq,"RemoveFolders",3600);Sequence(seq,"CreateFolders",3700);Sequence(seq,"InstallFiles",4000);
        Sequence(seq,"CreateShortcuts",4500);Sequence(seq,"WriteRegistryValues",5000);
        Sequence(seq,"RegisterUser",6000);Sequence(seq,"RegisterProduct",6100);Sequence(seq,"PublishFeatures",6300);
        Sequence(seq,"PublishProduct",6400);Sequence(seq,"InstallFinalize",6600);
        Ok(MsiDatabaseCommit(db),"Commit");
    }
    static string Hash(string file) {
        using(var h=SHA256.Create())using(var s=File.OpenRead(file))
            return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
    }
    static void Check(bool ok,string id) { if(!ok)throw new Exception("Validation failed: "+id); }
    static void Expect(string sql,string expected,bool stream=false){
        uint v=0,r=0;
        try{
            Ok(MsiDatabaseOpenView(db,sql,out v),sql);Ok(MsiViewExecute(v,0),sql);Ok(MsiViewFetch(v,out r),sql);
            if(stream){
                using(var m=new MemoryStream())using(var h=SHA256.Create()){
                    byte[] bytes=new byte[65536];uint count;
                    do{count=(uint)bytes.Length;Ok(MsiRecordReadStream(r,1,bytes,ref count),sql);m.Write(bytes,0,(int)count);}while(count!=0);
                    Check(BitConverter.ToString(h.ComputeHash(m.ToArray())).Replace("-","")==expected,sql);
                }
            }else{
                StringBuilder b=new StringBuilder(4096);uint len=4096;
                Ok(MsiRecordGetString(r,1,b,ref len),sql); Check(b.ToString()==expected,sql+" yielded "+b);
            }
            MsiCloseHandle(r);r=0; Check(MsiViewFetch(v,out r)==259,sql+" row count");
        }finally{if(r!=0)MsiCloseHandle(r);if(v!=0)MsiCloseHandle(v);}
    }
    static void Verify(string exe,string cab,string icon,string code)
    {
        uint h;Ok(MsiGetSummaryInformation(db,null,0,out h),"summary");
        try{
            uint type;int number;uint n=256;
            Ok(MsiSummaryInfoGetProperty(h,15,out type,out number,IntPtr.Zero,new StringBuilder(256),ref n),"per-user");
            Check(number==10,"compressed no-elevation");
        }finally{MsiCloseHandle(h);}
        Expect("SELECT `Value` FROM `Property` WHERE `Property`='ProductName'",Product.Name);
        Expect("SELECT `Value` FROM `Property` WHERE `Property`='ProductCode'",code);
        Expect("SELECT `Name` FROM `Shortcut`","PTLLINK|"+Product.Name);
        Expect("SELECT `Directory_` FROM `Shortcut`","ProgramMenuFolder");
        Expect("SELECT `FileName` FROM `File`","PORTAL~1.EXE|PortalLink.exe");
        Expect("SELECT `DefaultDir` FROM `Directory` WHERE `Directory`='LinkAppDir'","PORTAL~1|PortalLink");
        Expect("SELECT `Directory_Parent` FROM `Directory` WHERE `Directory`='UserPrograms'","LocalAppDataFolder");
        Expect("SELECT `Value` FROM `Registry` WHERE `Registry`='PayloadHash'",Hash(exe));
        Expect("SELECT `Root` FROM `Registry` WHERE `Registry`='ProductOwner'","1");
        Expect("SELECT `Data` FROM `_Streams` WHERE `Name`='Portal.cab'",Hash(cab),true);
        Expect("SELECT `Data` FROM `Icon` WHERE `Name`='PortalLink.ico'",Hash(icon),true);
        Expect("SELECT `Sequence` FROM `InstallExecuteSequence` WHERE `Action`='RemoveExistingProducts'","1510");
        Expect("SELECT `DirProperty` FROM `RemoveFile`","LinkAppDir");
        Expect("SELECT `FileName` FROM `RemoveFile`","");
        Console.WriteLine("MSI readback OK. One payload, HKCU key path, matched CAB and icon, bootstrapped user-only install.");
    }
    static int Main(string[] args)
    {
        if(args.Length!=5)return 2;
        string dest=args[0],exe=args[1],cab=args[2],icon=args[3],code=args[4];
        if(FileVersionInfo.GetVersionInfo(exe).FileVersion!=Product.Version+".0")throw new InvalidDataException("File version mismatch");
        try{
            Ok(MsiOpenDatabase(dest,new IntPtr(3),out db),"Create");
            Create(Path.GetDirectoryName(dest),exe,cab,icon,code);
        }finally{if(db!=0)MsiCloseHandle(db);}
        db=0;
        try{
            Ok(MsiVerifyPackage(dest),"MsiVerifyPackage");
            Ok(MsiOpenDatabase(dest,IntPtr.Zero,out db),"Read");
            Verify(exe,cab,icon,code);
        }finally{if(db!=0)MsiCloseHandle(db);}
        return 0;
    }
}

