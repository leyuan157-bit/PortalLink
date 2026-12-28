using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal {
    // No account, shared installation secret or reusable PIN. The number is for
    // human comparison only. Both fresh public contributions must be committed
    // before either party can see the other's random public material.
    internal static class LinkPair {
        const int PairPort=45751;
        static byte[] Tag(string name) { return Encoding.ASCII.GetBytes("PortalLink/1/"+name); }
        internal static async Task<string> ExchangeAsync(Socket connected,bool left,Func<string,Task<bool>> confirm,CancellationToken token,bool vertical=false) {
            if(confirm==null)throw new ArgumentNullException("confirm");
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(var stream=new NetworkStream(connected,false))
            using(var keys=new ECDiffieHellmanCng(256)){
                connected.NoDelay=true;
                deadline.CancelAfter(9000);
                keys.KeyDerivationFunction=ECDiffieHellmanKeyDerivationFunction.Hash;
                keys.HashAlgorithm=CngAlgorithm.Sha256;
                var ct=deadline.Token;
                byte role=(byte)(left?0:1);
                byte[] secret=null,derived=null;
                using(ct.Register(delegate { try { connected.Close(0); } catch{} }))
                try {
                    byte[] hello=Crypto.Join(new[]{role},Crypto.Random(32),keys.Key.Export(CngKeyBlobFormat.EccPublicBlob));
                    if(hello.Length!=105)throw new CryptographicException();
                    // Bind the axis to the paired identities. Keep the original horizontal wire format.
                    byte[] marker=Tag(vertical?"vert":"pair");
                    byte[] commitment=Crypto.Join(marker,new[]{role},Crypto.Sha(hello));
                    byte[] first=await Trade(stream,commitment,ct).ConfigureAwait(false);
                    if(!Crypto.Equal(marker,Crypto.Slice(first,0,marker.Length))||first[marker.Length]!=(byte)(1-role))
                        throw new InvalidDataException("请按一左一右或一上一下选择位置，并使用相同版本。");
                    byte[] other=await Trade(stream,hello,ct).ConfigureAwait(false);
                    if(other[0]!=1-role || !Crypto.Equal(Crypto.Sha(other),Crypto.Slice(first,marker.Length+1,32)))
                        throw new CryptographicException();
                    byte[] transcript=Crypto.Sha(Crypto.Join(marker,left?hello:other,left?other:hello));
                    using(var pub=CngKey.Import(Crypto.Slice(other,33,72),CngKeyBlobFormat.EccPublicBlob))
                        secret=keys.DeriveKeyMaterial(pub);
                    derived=Crypto.Hmac(transcript,secret);
                    byte[] sas=Crypto.Hmac(derived,Tag("compare"));
                    string code=(BitConverter.ToUInt32(sas,0)%100000000).ToString("D8",CultureInfo.InvariantCulture);
                    deadline.CancelAfter(90000);
                    // Read the remote vote while waiting for the explicit local
                    // click, so a refusal immediately invalidates this round.
                    var remote=Read(stream,32,ct);
                    var local=confirm(code);
                    var timeout=Task.Delay(Timeout.Infinite,ct);
                    Task firstVote=await Task.WhenAny(remote,local,timeout).ConfigureAwait(false);
                    if(firstVote==timeout)throw new OperationCanceledException();
                    byte[] expected=Crypto.Hmac(derived,Tag(left?"accept-R":"accept-L"));
                    if(firstVote==remote && !Crypto.Equal(await remote.ConfigureAwait(false),expected))throw new IOException("对方已取消配对。");
                    if(await Task.WhenAny(local,timeout).ConfigureAwait(false)!=local || !await local.ConfigureAwait(false))
                        throw new OperationCanceledException();
                    byte[] vote=Crypto.Hmac(derived,Tag(left?"accept-L":"accept-R"));
                    await stream.WriteAsync(vote,0,vote.Length,ct).ConfigureAwait(false);
                    if(!Crypto.Equal(await remote.ConfigureAwait(false),expected))throw new CryptographicException();
                    byte[] ack=await Trade(stream,Crypto.Hmac(derived,Tag(left?"finish-L":"finish-R")),ct).ConfigureAwait(false);
                    if(!Crypto.Equal(ack,Crypto.Hmac(derived,Tag(left?"finish-R":"finish-L"))))throw new CryptographicException();
                    token.ThrowIfCancellationRequested();
                    return "P1."+Crypto.Base64Url(Crypto.Hmac(derived,Tag("link")));
                } catch { try{connected.Close();} catch{} token.ThrowIfCancellationRequested();throw; }
                finally{
                    if(secret!=null)Array.Clear(secret,0,secret.Length);
                    if(derived!=null)Array.Clear(derived,0,derived.Length);
                }
            }
        }
        static async Task<byte[]> Read(NetworkStream wire,int n,CancellationToken token) {
            var data=new byte[n];int offset=0;
            while(offset<n) {
                int got=await wire.ReadAsync(data,offset,n-offset,token).ConfigureAwait(false);
                if(got==0)throw new EndOfStreamException("另一台已离开配对。");
                offset+=got;
            }
            return data;
        }
        static async Task<byte[]> Trade(NetworkStream wire,byte[] message,CancellationToken token){
            await wire.WriteAsync(message,0,message.Length,token).ConfigureAwait(false);
            return await Read(wire,message.Length,token).ConfigureAwait(false);
        }
        internal static async Task<Socket> Dial(IPAddress local,IPAddress peer,int port,CancellationToken ct) {
            for(;;){
                ct.ThrowIfCancellationRequested();
                var sock=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try {
                    sock.Bind(new IPEndPoint(local,0));
                    using(ct.Register(delegate {try{sock.Close();}catch{}}))
                        await Task.Factory.FromAsync((cb,state)=>sock.BeginConnect(new IPEndPoint(peer,port),cb,state),sock.EndConnect,null).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return sock;
                }
                catch(SocketException ex) {
                    sock.Dispose();
                    if(ex.SocketErrorCode!=SocketError.ConnectionRefused)throw;

                } catch {sock.Dispose();throw;}
                await Task.Delay(220,ct).ConfigureAwait(false);
            }
        }
        internal static async Task<Socket> Accept(LinkNic nic,string group,int port,IPAddress filter,CancellationToken token) {
            using(var listener=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(stop.Token.Register(delegate {listener.Dispose();})){
                listener.ExclusiveAddressUse=true;
                listener.Bind(new IPEndPoint(nic.Address,port));listener.Listen(4);
                Task advertise=Advertise(nic,group,filter,stop.Token);
                try {
                    while(true){
                        token.ThrowIfCancellationRequested();
                        var conn=await Task<Socket>.Factory.FromAsync(listener.BeginAccept,listener.EndAccept,null).ConfigureAwait(false); bool keep=false;try {
                            IPAddress peer=((IPEndPoint)conn.RemoteEndPoint).Address;
                            if(!nic.Allows(peer) || (filter!=null&&!filter.Equals(peer)))continue;
                            stop.Cancel();
                            await advertise.ConfigureAwait(false);
                            keep=true;
                            return conn;
                        } finally{if(!keep)conn.Dispose();}
                    }
                } finally {stop.Cancel();}
            }
        }
        static async Task Advertise(LinkNic nic,string group,IPAddress filter,CancellationToken ct) {
            while(!ct.IsCancellationRequested) {
                int delay=150;
                try{
                    using(var d=new Discovery(nic,true,group,filter))await d.FindAsync(ct).ConfigureAwait(false);
                }catch(OperationCanceledException){return;}
                catch { delay=950; } // Keep the direct TCP fallback responsive.
                try{await Task.Delay(delay,ct).ConfigureAwait(false);}
                catch(OperationCanceledException){return;}
            }
        }
        internal static async Task<string[]> Run(LinkNic nic,bool left,IPAddress target,Func<string,Task<bool>> confirm,CancellationToken token,bool vertical=false) {
            string key=null;
            if(left){
                using(var s=await Accept(nic,"pair",PairPort,target,token).ConfigureAwait(false)){
                    target=((IPEndPoint)s.RemoteEndPoint).Address;
                    key=await ExchangeAsync(s,true,confirm,token,vertical).ConfigureAwait(false);
                }
            }else{
                if(target==null)using(var search=new Discovery(nic,false,"pair"))target=await search.FindAsync(token).ConfigureAwait(false);
                if(!nic.Allows(target))throw new IOException("对方不在所选网络。");
                using(var c=await Dial(nic.Address,target,PairPort,token).ConfigureAwait(false))
                    key=await ExchangeAsync(c,false,confirm,token,vertical).ConfigureAwait(false);
            }
            if(!nic.Allows(target))throw new IOException("网络已变化，请重新配对。");
            return new[]{key,target.ToString()};
        }
    }
}


