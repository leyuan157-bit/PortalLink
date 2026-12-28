using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Portal;

internal static class DiscoveryTests
{
    static int count;
    static IPAddress I(string s) {return IPAddress.Parse(s);}
    static void Check(bool ok,string name)
    {
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name); count++;
    }
    static void Policy()
    {
        Guid id=Guid.NewGuid();
        var row=new LinkNic.InterfaceRow { Index=21,Guid=id,Type=6,Medium=14,Flags=5,Link=1,Admin=1,Oper=1 };
        Check(Marshal.SizeOf(typeof(LinkNic.InterfaceRow))>=1352,"MIB_IF_ROW2 buffer");
        Check(LinkNic.Physical(row,id,21,true),"physical Ethernet");
        Check(!LinkNic.Physical(row,id,22,true),"reject different index");
        Check(!LinkNic.Physical(row,Guid.NewGuid(),21,true),"reject index reuse");
        row.Flags=4;
        Check(!LinkNic.Physical(row,id,21,true),"reject software NIC");
        row.Flags=5;row.Tunnel=13;
        Check(!LinkNic.Physical(row,id,21,true),"reject tunnel");
        row.Tunnel=0;row.Type=71;row.Medium=9;
        Check(LinkNic.Physical(row,id,21,false),"physical WLAN");
        row.Flags=17;
        Check(!LinkNic.Physical(row,id,21,false),"reject disconnected interface");
        row.Flags=1;row.Admin=2;
        Check(!LinkNic.Physical(row,id,21,false),"reject disabled interface");
        IPAddress mask=I("255.255.255.0"), host=I("192.168.4.7");
        Check(LinkNic.Neighbour(host,mask,I("192.168.4.8")),"private neighbour");
        Check(!LinkNic.Neighbour(host,mask,I("192.168.4.7")),"reject self");
        Check(!LinkNic.Neighbour(host,mask,I("192.168.4.0")),"reject network ID");
        Check(!LinkNic.Neighbour(host,mask,I("192.168.4.255")),"reject broadcast peer");
        Check(!LinkNic.Neighbour(host,mask,I("192.168.5.8")),"reject other subnet");
        Check(!LinkNic.Neighbour(host,mask,I("::ffff:192.168.4.8")),"reject v6 literal");
        Check(!LinkNic.Usable(I("127.0.0.1"),mask),"reject loopback outside test build");
        Check(!LinkNic.Usable(I("0.0.0.0"),mask),"reject unspecified");
        Check(!LinkNic.Usable(I("100.64.8.9"),mask),"reject CGNAT");
        Check(!LinkNic.Usable(I("172.32.0.9"),mask),"reject public");
        Check(LinkNic.Usable(I("172.31.0.9"),I("255.240.0.0")),"allow 172.16/12");
        Check(!LinkNic.Usable(I("172.31.0.9"),I("255.128.0.0")),"reject overly wide private prefix");
        Check(LinkNic.Usable(I("10.0.0.1"),I("255.0.0.0")),"allow 10/8");
        Check(!LinkNic.Usable(host,I("255.255.0.255")),"reject non-contiguous mask");
        Check(!LinkNic.Usable(host,I("255.255.255.254")),"reject /31");
        Check(LinkNic.Neighbour(I("192.168.4.1"),I("255.255.255.252"),I("192.168.4.2")),"allow private /30");
        Check(LinkNic.Neighbour(I("169.254.24.5"),I("255.255.0.0"),I("169.254.201.85")),"allow APIPA");
        Check(!LinkNic.Usable(I("169.254.255.1"),I("255.255.0.0")),"reject reserved APIPA");
        Check(!LinkNic.Usable(I("169.254.0.5"),I("255.255.0.0")),"reject reserved low APIPA");
    }
    static LinkNic A(){return LinkNic.Loop("127.0.0.1","127.0.0.2");}
    static LinkNic B(){return LinkNic.Loop("127.0.0.2","127.0.0.1");}
    const string Group="1234aabbeeff01234567890123456abc";
    static void Parse()
    {
        LinkNic a=A();
        var nativeRow=new LinkNic.InterfaceRow {Index=(uint)a.Index};
        object[] nativeArg={nativeRow};
        uint error=(uint)typeof(LinkNic).GetMethod("GetIfEntry2",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,nativeArg);
        nativeRow=(LinkNic.InterfaceRow)nativeArg[0];
        Check(error==0 && nativeRow.Type==24 && nativeRow.Index==(uint)a.Index &&
            nativeRow.Guid!=Guid.Empty && nativeRow.Oper==1 && nativeRow.Admin==1 && (nativeRow.Flags & 1)==0,
            "Windows loopback verifies MIB_IF_ROW2 native field offsets");
        Check((bool)typeof(LinkNic).GetMethod("OnLink",BindingFlags.NonPublic|BindingFlags.Instance)
            .Invoke(a,new object[]{a.TestPeer}),"Windows loopback route restricted to matching interface");
        Check(Discovery.Arrival(a,a.Index,a.Broadcast,true),"accept directed broadcast query");
        Check(!Discovery.Arrival(a,a.Index,a.Broadcast,false),"reject broadcast offer");
        Check(!Discovery.Arrival(a,a.Index+1,a.Address,true),"reject cross-interface arrival");
        Check(!Discovery.Arrival(a,a.Index,IPAddress.Any,true),"reject wildcard destination");
        foreach(string val in new string[]{null,"",Group.ToUpperInvariant(),"pairing", "0123",Group+"e"})
        {
            bool rejected=false;
            try{using(var d=new Discovery(a,true,val)){}}
            catch(ArgumentException){rejected=true;}
            Check(rejected,"invalid discovery group");
        }
        using(var server=new Discovery(a,true,Group))
        using(var client=new Discovery(B(),false,Group))
        {
            BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
            MethodInfo packet=typeof(Discovery).GetMethod("Packet",flags);
            MethodInfo valid=typeof(Discovery).GetMethod("Valid",flags);
            byte[] bytes=(byte[])packet.Invoke(client,new object[]{(byte)1,new byte[16],null});
            Check(Encoding.ASCII.GetString(bytes).IndexOf(Group,StringComparison.Ordinal)<0,"no stable group identifier in plaintext");
            Check((bool)valid.Invoke(server,new object[]{bytes,bytes.Length}),"valid request");
            Check(!(bool)valid.Invoke(client,new object[]{bytes,bytes.Length}),"same role never matches");
            Check(!(bool)valid.Invoke(server,new object[]{bytes,bytes.Length-1}),"truncated request");
            bytes[7]^=1;
            Check(!(bool)valid.Invoke(server,new object[]{bytes,bytes.Length}),"altered request");
        }
    }
    static async Task Pair(string group,bool delayLeft)
    {
        using(var deadline=new CancellationTokenSource(4500))
        using(var left=new Discovery(A(),true,group))
        using(var right=new Discovery(B(),false,group))
        {
            var r=right.FindAsync(deadline.Token);
            if(delayLeft)await Task.Delay(340);
            var l=left.FindAsync(deadline.Token);
            var matches=await Task.WhenAll(l,r);
            Check(matches[0].Equals(B().Address)&&matches[1].Equals(A().Address),
                delayLeft?"loopback retry after missed initial datagram":"loopback discovery selected expected peers");
        }
    }
    static async Task Different()
    {
        using(var cancel=new CancellationTokenSource())
        using(var left=new Discovery(A(),true,Group))
        using(var right=new Discovery(B(),false,"pair"))
        {
            var l=left.FindAsync(cancel.Token); var r=right.FindAsync(cancel.Token);
            await Task.Delay(1000);
            Check(!l.IsCompleted&&!r.IsCompleted,"unrelated groups do not match");
            bool rejected=false;
            try{await left.FindAsync(cancel.Token);}
            catch(InvalidOperationException){rejected=true;}
            Check(rejected,"reject second concurrent lookup");
            Stopwatch clock=Stopwatch.StartNew();cancel.Cancel();
            try{await Task.WhenAll(l,r);}
            catch(OperationCanceledException){}
            Check(l.IsCanceled&&r.IsCanceled&&clock.ElapsedMilliseconds<1200,"bounded cancel");
        }
    }
    static async Task Close()
    {
        var d=new Discovery(A(),true,"pair");
        var task=d.FindAsync(CancellationToken.None);
        await Task.Delay(100); d.Dispose();
        try {await task;}
        catch(OperationCanceledException){}
        Check(task.IsCanceled,"dispose stops a live search");
        bool disposed=false;
        try {await d.FindAsync(CancellationToken.None);}
        catch(ObjectDisposedException){disposed=true;}
        Check(disposed,"cannot reuse disposed search");
    }
    static int Main()
    {
        try
        {
            Policy(); Parse();
            Different().GetAwaiter().GetResult();
            Close().GetAwaiter().GetResult();
            Pair("pair",true).GetAwaiter().GetResult();
            Pair(Group,false).GetAwaiter().GetResult();
            Console.WriteLine("TOTAL PASS "+count+"; fake adapters and loopback datagrams only.");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
