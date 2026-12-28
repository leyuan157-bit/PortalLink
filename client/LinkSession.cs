using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
namespace Portal {
    // One UI, one lifetime. A new session takes ownership only after BOTH
    // independent, role-bound handshakes have completed. No Internet path.
    internal sealed class LinkSession : IDisposable {
        const int Control=45752, Files=45753;
        readonly CancellationTokenSource closed=new CancellationTokenSource();
        readonly CancellationToken life;
        readonly CableChannel[] lanes;
        readonly SendQueue[] queues;
        readonly long[] last=new long[2], pending=new long[2];
        readonly int[] rtt={-1,-1};
        readonly LinkNic nic;
        internal readonly IPAddress Peer;
        int ended;
        internal bool Alive { get { return Volatile.Read(ref ended)==0; } }
        internal int Latency(int n){return Alive?Volatile.Read(ref rtt[n]):-1;}
        internal event Action Lost;
        LinkSession(LinkNic card,CableChannel a,CableChannel b){
            nic=card;Peer=a.RemoteEndPoint.Address;
            lanes=new[]{a,b};life=closed.Token;
            queues=new[]{new SendQueue(data=>a.SendAsync(data,life)),new SendQueue(data=>b.SendAsync(data,life))};
        }
        static string Group(string key){
            var bytes=PortalTransport.ParsePairCode(key);
            try { return BitConverter.ToString(Crypto.Expand(bytes,"PortalLink/discovery"),0,16).Replace("-","").ToLowerInvariant(); }
            finally{Array.Clear(bytes,0,bytes.Length);}
        }
        internal static async Task<LinkSession> Open(LinkNic card,bool left,string key,IPAddress remembered,CancellationToken ct){
            string group=Group(key);
            IPAddress remote=remembered;
            Socket accepted=null;
            CableChannel a=null,b=null;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
            try{
                deadline.CancelAfter(left?12000:3800);
                var token=deadline.Token;
                if(left){
                    accepted=await LinkPair.Accept(card,group,Control,null,token).ConfigureAwait(false);
                    remote=((IPEndPoint)accepted.RemoteEndPoint).Address;
                }else if(remote==null || !card.Allows(remote)){
                    using(var find=new Discovery(card,false,group))remote=await find.FindAsync(token).ConfigureAwait(false);
                }
                if(!card.Allows(remote))throw new IOException("网卡与对端地址不匹配");
                deadline.CancelAfter(4400);
                a=await CableChannel.OpenAsync(card.Address,remote,Control,left,key,false,token,accepted).ConfigureAwait(false);
                accepted=null;
                b=await CableChannel.OpenAsync(card.Address,remote,Files,left,key,true,token).ConfigureAwait(false);
                if(!card.Allows(remote))throw new IOException("网卡已切换");
                byte[] ready={0x75,1};
                await a.SendAsync(ready,token).ConfigureAwait(false);
                if(!Crypto.Equal(ready,await a.ReadAsync(token).ConfigureAwait(false)))throw new IOException("对方版本不兼容");
                token.ThrowIfCancellationRequested();
                var done=new LinkSession(card,a,b);a=b=null;return done;
            }finally{
                if(accepted!=null)accepted.Dispose();
                if(a!=null)a.Dispose();if(b!=null)b.Dispose();
            }
        }
        internal void Start(Action<byte[]> control,Func<byte[],Task> file) {
            last[0]=last[1]=Stopwatch.GetTimestamp();
            Task.Run(()=>Read(0,control,null));Task.Run(()=>Read(1,null,file));Task.Run((Func<Task>)Monitor);
        }
        internal Task SendInput(byte[] b){return queues[0].Enqueue(b,true);}
        internal Task SendFile(byte[] b){return queues[1].Enqueue(b,false);}
        async Task Read(int n,Action<byte[]> control,Func<byte[],Task> file){
            try{
                while(Alive){
                    var payload=await lanes[n].ReadAsync(life).ConfigureAwait(false);
                    if(!Alive)return;
                    long now=Stopwatch.GetTimestamp();
                    Interlocked.Exchange(ref last[n],now);
                    if(payload.Length==10 && payload[0]==0x77){
                        long stamp=BitConverter.ToInt64(payload,2);
                        if(payload[1]==0){
                            payload[1]=1;
                            await lanes[n].SendAsync(payload,life).ConfigureAwait(false);
                        }else if(payload[1]==1 && stamp>0 && Interlocked.CompareExchange(ref pending[n],0,stamp)==stamp){
                            Volatile.Write(ref rtt[n],Math.Max(1,(int)Math.Round((now-stamp)*1000d/Stopwatch.Frequency)));
                        }
                    }else if(payload.Length>0){
                        if(n==0 && payload[0]>=0x20 && payload[0]<=0x23)control(payload);
                        else if(n==1 && payload[0]>=0x10 && payload[0]<=0x15)await file(payload).ConfigureAwait(false);
                        else throw new InvalidDataException();
                    }
                }
            }catch {Fail();}
        }
        async Task Monitor(){
            try{
                int t=0;
                while(Alive){
                    if(++t%3==0 && !nic.Allows(Peer))throw new IOException();
                    for(int n=0;n<2;n++){
                        long now=Stopwatch.GetTimestamp();
                        if(now-Interlocked.Read(ref last[n])>Stopwatch.Frequency*(n==0?5:16))throw new IOException();
                        long old=Interlocked.Read(ref pending[n]);
                        if(old!=0 && now-old<Stopwatch.Frequency*3)continue;
                        if(old!=0)Volatile.Write(ref rtt[n],-1);
                        Interlocked.Exchange(ref pending[n],now);
                        var ping=Crypto.Join(new byte[]{0x77,0},BitConverter.GetBytes(now));
                        // A large in-flight file must never delay control failure detection.
                        Task write=lanes[n].SendAsync(ping,life);
                        if(!write.IsCompleted){
                            Task observer=WatchWrite(write);
                        }else await write.ConfigureAwait(false);
                    }
                    await Task.Delay(1000,life).ConfigureAwait(false);
                }
            } catch {Fail();}
        }
        async Task WatchWrite(Task task) {
            try { await task.ConfigureAwait(false); }catch{ Fail(); }
        }
        internal void Fail(){Close(true);}
        public void Dispose(){Close(false);}
        void Close(bool notify) {
            if(Interlocked.Exchange(ref ended,1)!=0)return;
            closed.Cancel();
            queues[0].Dispose();queues[1].Dispose();
            lanes[0].Dispose();lanes[1].Dispose();
            closed.Dispose();
            Action lost=Lost;if(notify&&lost!=null)lost();
        }
    }
}
