using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    // A specific address on a specific physical interface. No adapter changes,
    // DNS lookups, forwarding, broadcast on other adapters or address scans.
    internal sealed class LinkNic
    {
        internal readonly Guid Id;
        internal readonly int Index;
        internal readonly string Name;
        internal readonly IPAddress Address, Mask, Broadcast;
        internal readonly bool Wired, Gateway;
        internal string Label
        {
            get { return (Wired ? "有线" : "Wi-Fi") + "  ·  " + Name + "  ·  " + Address; }
        }
        public override string ToString() { return Label; }
        LinkNic(Guid id, int index, string name, IPAddress address, IPAddress mask, bool wired, bool gateway)
        {
            Id=id; Index=index; Name=name; Address=address; Mask=mask; Wired=wired; Gateway=gateway;
            Broadcast=FromNumber(Number(address) | ~Number(mask));
        }

        // Fixed-width Windows SDK MIB_IF_ROW2 prefix, x64. The buffer includes
        // the unused counters. No unmanaged string or lifetime dependencies.
        [StructLayout(LayoutKind.Explicit,Size=2048)]
        internal struct InterfaceRow
        {
            [FieldOffset(8)] internal uint Index;
            [FieldOffset(12)] internal Guid Guid;
            [FieldOffset(1128)] internal uint Type;
            [FieldOffset(1132)] internal uint Tunnel;
            [FieldOffset(1140)] internal uint Medium;
            [FieldOffset(1152)] internal byte Flags;
            [FieldOffset(1156)] internal uint Oper;
            [FieldOffset(1160)] internal uint Admin;
            [FieldOffset(1164)] internal uint Link;
        }
        [StructLayout(LayoutKind.Explicit,Size=56)]
        struct ForwardRow
        {
            [FieldOffset(12)] internal uint Hop;
            [FieldOffset(16)] internal uint Index;
            [FieldOffset(20)] internal uint Kind;
        }
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint GetIfEntry2(ref InterfaceRow row);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint GetBestInterfaceEx(byte[] destination,out uint index);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint GetBestRoute(uint destination,uint source,out ForwardRow route);

        internal static bool Physical(InterfaceRow row,Guid id,int index,bool wired)
        {
            // Permit HardwareInterface, optionally ConnectorPresent. Reject
            // filter/endpoint, paused, unconnected or unauthenticated interfaces.
            return index>0 && row.Index==(uint)index && id!=Guid.Empty && row.Guid==id &&
                row.Tunnel==0 && row.Oper==1 && row.Admin==1 && row.Link==1 && (row.Flags & 0xfb)==1 &&
                (wired ? row.Type==6 && (row.Medium==0 || row.Medium==14)
                       : row.Type==71 && (row.Medium==0 || row.Medium==1 || row.Medium==9));
        }
        static uint Number(IPAddress ip)
        {
            byte[] a=ip.GetAddressBytes();
            return ((uint)a[0]<<24) | ((uint)a[1]<<16) | ((uint)a[2]<<8) | a[3];
        }
        static IPAddress FromNumber(uint n)
        { return new IPAddress(new byte[]{(byte)(n>>24),(byte)(n>>16),(byte)(n>>8),(byte)n}); }
        static bool V4(IPAddress ip) { return ip!=null && ip.AddressFamily==AddressFamily.InterNetwork; }
        static uint PrivateMask(uint ip)
        {
            if((ip&0xff000000)==0x0a000000)return 0xff000000;
            if((ip&0xfff00000)==0xac100000)return 0xfff00000;
            if((ip&0xffff0000)==0xc0a80000)return 0xffff0000;
            if((ip&0xffff0000)==0xa9fe0000 && (ip&0xff00)!=0 && (ip&0xff00)!=0xff00)return 0xffff0000;
            return 0;
        }
        internal static bool Usable(IPAddress host,IPAddress mask)
        {
            if(!V4(host) || !V4(mask))return false;
            uint ip=Number(host), bits=Number(mask), range=PrivateMask(ip), tail=~bits;
            return range!=0 && bits>=range && tail>=3 && (tail&(tail+1))==0 &&
                   (ip&tail)!=0 && (ip&tail)!=tail;
        }
        internal static bool Neighbour(IPAddress local,IPAddress mask,IPAddress peer)
        {
            return Usable(local,mask) && Usable(peer,mask) && !local.Equals(peer) &&
                ((Number(local)^Number(peer))&Number(mask))==0;
        }

        internal static List<LinkNic> List()
        {
            List<LinkNic> list=new List<LinkNic>();
            foreach(NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    bool wired=nic.NetworkInterfaceType==NetworkInterfaceType.Ethernet ||
                               nic.NetworkInterfaceType==NetworkInterfaceType.GigabitEthernet ||
                               nic.NetworkInterfaceType==NetworkInterfaceType.FastEthernetT;
                    Guid id;
                    if((!wired && nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211) ||
                       nic.OperationalStatus!=OperationalStatus.Up || !Guid.TryParse(nic.Id,out id) ||
                       !nic.Supports(NetworkInterfaceComponent.IPv4))continue;
                    IPInterfaceProperties props=nic.GetIPProperties();
                    IPv4InterfaceProperties v4=props.GetIPv4Properties();
                    if(v4==null || v4.IsForwardingEnabled || v4.Index<1)continue;
                    InterfaceRow row=new InterfaceRow {Index=(uint)v4.Index};
                    if(GetIfEntry2(ref row)!=0 || !Physical(row,id,v4.Index,wired))continue;
                    bool gateway=props.GatewayAddresses.Count>0;
                    foreach(UnicastIPAddressInformation a in props.UnicastAddresses)
                    {
                        if(!V4(a.Address) || a.DuplicateAddressDetectionState!=DuplicateAddressDetectionState.Preferred ||
                           !Usable(a.Address,a.IPv4Mask)) continue;
                        list.Add(new LinkNic(id,v4.Index,nic.Name,a.Address,a.IPv4Mask,wired,gateway));
                    }
                }
                catch(NetworkInformationException) { }
                catch(NotSupportedException) { }
                catch(InvalidOperationException) { }
            }
            list.Sort(delegate(LinkNic a, LinkNic b) {
                int order=Rank(a).CompareTo(Rank(b));
                if(order!=0)return order;
                order=a.Index.CompareTo(b.Index);
                return order==0 ? Number(a.Address).CompareTo(Number(b.Address)) : order;
            });
            return list;
        }
        static int Rank(LinkNic n) { return !n.Wired?2:n.Gateway?1:0; }

        bool OnLink(IPAddress destination)
        {
            SocketAddress sa=new IPEndPoint(destination,0).Serialize();
            byte[] bytes=new byte[sa.Size];
            for(int i=0;i<sa.Size;i++)bytes[i]=sa[i];
            uint best;
            ForwardRow route;
            uint source=BitConverter.ToUInt32(Address.GetAddressBytes(),0);
            uint dest=BitConverter.ToUInt32(destination.GetAddressBytes(),0);
            return GetBestInterfaceEx(bytes,out best)==0 && best==(uint)Index &&
                GetBestRoute(dest,source,out route)==0 && route.Index==best && route.Kind==3 &&
                (route.Hop==0 || route.Hop==source);
        }
        bool Present(IPAddress peer)
        {
            bool match=false;
            foreach(LinkNic current in List())
            {
                if(peer!=null && peer.Equals(current.Address))return false;
                if(current.Id==Id && current.Index==Index && current.Address.Equals(Address) &&
                    current.Mask.Equals(Mask))match=true;
            }
            return match;
        }
        internal bool Allows(IPAddress peer)
        {
#if PORTALLINK_DISCOVERY_TESTS
            if(TestPeer!=null)return TestPeer.Equals(peer);
#endif
            try {return Neighbour(Address,Mask,peer) && OnLink(peer) && Present(peer);}
            catch(NetworkInformationException) { return false; }
        }
        internal bool BroadcastAllowed()
        {
#if PORTALLINK_DISCOVERY_TESTS
            if(TestPeer!=null)return true;
#endif
            return Present(null) && OnLink(Broadcast);
        }
#if PORTALLINK_DISCOVERY_TESTS
        internal IPAddress TestPeer;
        internal static LinkNic Loop(string local,string other)
        {
            IPAddress source=IPAddress.Parse(local), peer=IPAddress.Parse(other);
            if(!IPAddress.IsLoopback(source) || !IPAddress.IsLoopback(peer))throw new ArgumentException();
            return new LinkNic(Guid.NewGuid(),NetworkInterface.LoopbackInterfaceIndex,"loop",source,IPAddress.Parse("255.0.0.0"),true,false){TestPeer=peer};
        }
#endif
    }

    // Discovery yields an untrusted candidate address only. The independent TCP
    // exchange still needs authentication and, for a new pair, human confirmation.
    internal sealed class Discovery : IDisposable
    {
        internal const int Port=45750;
        const int Size=53;
        const byte Query=1, Offer=2, Pick=3;
        readonly LinkNic nic;
        readonly bool left;
        readonly byte[] key;
        readonly object gate=new object();
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        bool active,disposed;
        readonly IPAddress filter;
        internal Discovery(LinkNic nic,bool left,string group,IPAddress filter=null)
        {
            if(nic==null)throw new ArgumentNullException("nic");
            if(group!="pair")
            {
                if(group==null || group.Length!=32)throw new ArgumentException("无效的发现标识");
                foreach(char c in group)
                    if(!(c>='a'&&c<='f') && !(c>='0'&&c<='9'))throw new ArgumentException("无效的发现标识");
            }
            this.nic=nic; this.left=left;this.filter=filter;
            // Neither a stable identifier nor a computer name is put on the wire.
            using(SHA256 hash=SHA256.Create())
                key=hash.ComputeHash(Encoding.ASCII.GetBytes("PortalLink/discovery/v1/"+group));
        }
        static byte[] RandomBytes()
        {
            byte[] nonce=new byte[16];
            using(RandomNumberGenerator gen=RandomNumberGenerator.Create())gen.GetBytes(nonce);
            return nonce;
        }
        static bool Equal(byte[] a,int start,byte[] b)
        {
            int d=0;for(int i=0;i<16;i++)d|=a[start+i]^b[i];return d==0;
        }
        static byte[] Nonce(byte[] packet,int offset)
        { byte[] n=new byte[16];Buffer.BlockCopy(packet,offset,n,0,16);return n; }
        byte[] Tag(byte[] packet)
        { using(HMACSHA256 h=new HMACSHA256(key))return h.ComputeHash(packet,0,Size-16); }
        byte[] Packet(byte type,byte[] client,byte[] server)
        {
            byte[] data=new byte[Size];data[0]=80;data[1]=76;data[2]=68;data[3]=1;data[4]=type;
            Buffer.BlockCopy(client,0,data,5,16);
            if(server!=null)Buffer.BlockCopy(server,0,data,21,16);
            Buffer.BlockCopy(Tag(data),0,data,37,16);
            return data;
        }
        bool Valid(byte[] p,int size)
        {
            return size==Size && p[0]==80 && p[1]==76 && p[2]==68 && p[3]==1 &&
                (left?(p[4]==Query || p[4]==Pick):p[4]==Offer) && Equal(p,37,Tag(p));
        }
        // A stateless, short-lived challenge binds the selection to this peer
        // and search. Multiple listening machines need not all start TCP pairing.
        static byte[] Challenge(byte[] secret,IPAddress peer,byte[] client)
        {
            byte[] input=new byte[20];Buffer.BlockCopy(peer.GetAddressBytes(),0,input,0,4);
            Buffer.BlockCopy(client,0,input,4,16);
            using(HMACSHA256 h=new HMACSHA256(secret))return h.ComputeHash(input);
        }
        internal async Task<IPAddress> FindAsync(CancellationToken token)
        {
            CancellationTokenSource joint;
            lock(gate)
            {
                if(disposed)throw new ObjectDisposedException("Discovery");
                if(active)throw new InvalidOperationException("当前正在查找设备");
                joint=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,token);
                active=true;
            }
            try
            {
                using(joint)
                    return await Task.Run(()=>Search(joint.Token),joint.Token).ConfigureAwait(false);
            }
            finally
            {
                lock(gate){ active=false;if(disposed)Array.Clear(key,0,key.Length); }
            }
        }
        internal static bool Arrival(LinkNic nic,int index,IPAddress dest,bool query)
        {
            return index==nic.Index && (nic.Address.Equals(dest) || (query && nic.Broadcast.Equals(dest)));
        }
        IPAddress Search(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            byte[] nonce=RandomBytes();
            byte[] query=Packet(Query,nonce,null), buffer=new byte[Size+1];
            IPEndPoint target=new IPEndPoint(nic.Broadcast,Port);
#if PORTALLINK_DISCOVERY_TESTS
            if(nic.TestPeer!=null)target=new IPEndPoint(nic.TestPeer,Port);
#endif
            Stopwatch clock=Stopwatch.StartNew();
            long nextSend=0,nextReply=0,nextCheck=0;
            using(Socket socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp))
            {
                socket.ExclusiveAddressUse=true;
                socket.Ttl=1;
                socket.EnableBroadcast=!left;
                socket.ReceiveTimeout=250;
                socket.SendTimeout=250;
                socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
                // Windows IP_RECEIVE_BROADCAST and IP_UNICAST_IF, interface in network order.
                socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)22,left?1:0);
                if(nic.Index>0)socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(nic.Index));
                socket.Bind(new IPEndPoint(nic.Address,Port));
                for(;;)
                {
                    ct.ThrowIfCancellationRequested();
                    long now=clock.ElapsedMilliseconds;
                    if(now>=nextCheck)
                    {
                        if(!nic.BroadcastAllowed())throw new InvalidOperationException("所选网卡或局域网路由已改变，请重新选择网卡。");
                        nextCheck=now+1000;
                    }
                    if(!left && now>=nextSend)
                    {
                        socket.SendTo(query,target);
                        nextSend=now+750+(nonce[0]%150);
                    }
                    if(!socket.Poll(100000,SelectMode.SelectRead))continue;
                    EndPoint from=new IPEndPoint(nic.Address,0);
                    SocketFlags flags=SocketFlags.None;
                    IPPacketInformation arrival;
                    int count;
                    try { count=socket.ReceiveMessageFrom(buffer,0,buffer.Length,ref flags,ref from,out arrival); }
                    catch(SocketException e)
                    {
                        if(e.SocketErrorCode==SocketError.MessageSize || e.SocketErrorCode==SocketError.TimedOut ||
                            e.SocketErrorCode==SocketError.ConnectionReset || e.SocketErrorCode==SocketError.WouldBlock)continue;
                        throw;
                    }
                    IPEndPoint peer=from as IPEndPoint;
                    if(peer==null || peer.Port!=Port || (filter!=null&&!filter.Equals(peer.Address)) || !Valid(buffer,count))continue;
                    if(!Arrival(nic,arrival.Interface,arrival.Address,buffer[4]==Query))continue;
                    ct.ThrowIfCancellationRequested();
                    if(left)
                    {
                        byte[] client=Nonce(buffer,5), server=Challenge(nonce,peer.Address,client);
                        if(buffer[4]==Pick)
                        {
                            if(Equal(buffer,21,server) && nic.Allows(peer.Address))return peer.Address;
                        }
                        else if(now>=nextReply && Equal(buffer,21,new byte[16]))
                        {
                            nextReply=now+90;
                            if(nic.Allows(peer.Address))socket.SendTo(Packet(Offer,client,server),peer);
                        }
                    }
                    else if(Equal(buffer,5,nonce) && nic.Allows(peer.Address))
                    {
                        byte[] pick=Packet(Pick,nonce,Nonce(buffer,21));
                        for(int i=0;i<3;i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            socket.SendTo(pick,peer);
                            if(i<2)ct.WaitHandle.WaitOne(24);
                        }
                        return peer.Address;
                    }
                }
            }
        }
        public void Dispose()
        {
            lock(gate)
            {
                if(disposed)return;
                disposed=true;stop.Cancel();stop.Dispose();
                if(!active)Array.Clear(key,0,key.Length);
            }
        }
    }
}

