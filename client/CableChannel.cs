using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    // A single authenticated, ordered stream. One owner reads; concurrent
    // writers must take the same lock for sequence assignment and socket writes.
    // The caller selects and validates the dedicated NIC and sets the deadlines.
    internal sealed class CableChannel : IDisposable
    {
        readonly Socket socket;
        readonly SecureSession session;
        readonly object cryptoGate = new object();
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        readonly byte[] prefix = new byte[4];
        int closed, reading;
        internal IPEndPoint LocalEndPoint { get; private set; }
        internal IPEndPoint RemoteEndPoint { get; private set; }

        CableChannel(Socket connected, byte[] key, bool listen)
        {
            socket = connected;
            socket.NoDelay = true;
            LocalEndPoint = (IPEndPoint)socket.LocalEndPoint;
            RemoteEndPoint = (IPEndPoint)socket.RemoteEndPoint;
            session = new SecureSession(key, listen ? (byte)0 : (byte)1);
        }

        static bool Unicast(IPAddress address)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetwork) return false;
            byte first = address.GetAddressBytes()[0];
            return first > 0 && first < 224;
        }

        // Closing the socket is required to interrupt outstanding .NET Framework
        // BeginAccept/Connect/Receive/Send operations. Never wait for the peer.
        static void Abort(object value)
        {
            try { ((Socket)value).Close(0); }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        static async Task<Socket> AcceptAsync(IPAddress local, IPAddress remote, int port, CancellationToken token)
        {
            using (var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            using (token.Register(Abort, listener))
            {
                listener.ExclusiveAddressUse = true;
                listener.Bind(new IPEndPoint(local, port));
                listener.Listen(1);
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    Socket peer = await Task<Socket>.Factory.FromAsync(listener.BeginAccept, listener.EndAccept, null).ConfigureAwait(false);
                    bool keep = false;
                    try
                    {
                        // Do not expose a hello or any other data to a different source.
                        if (!remote.Equals(((IPEndPoint)peer.RemoteEndPoint).Address)) continue;
                        keep = true;
                        return peer;
                    }
                    finally { if (!keep) Abort(peer); }
                }
            }
        }

        internal static async Task<CableChannel> OpenAsync(IPAddress local, IPAddress remote, int port,
            bool listen, string pairCode, bool bulk, CancellationToken token, Socket accepted=null)
        {
            token.ThrowIfCancellationRequested();
            if (!Unicast(local) || !Unicast(remote) || IPAddress.IsLoopback(local) != IPAddress.IsLoopback(remote) ||
                (local.Equals(remote) && !IPAddress.IsLoopback(local)))
                throw new ArgumentException("直连需要指定两端的 IPv4 单播地址。");
            if (port < 1 || port > IPEndPoint.MaxPort) throw new ArgumentOutOfRangeException("port");

            byte[] pairing = PortalTransport.ParsePairCode(pairCode);
            byte[] key;
            try
            {
                string purpose = bulk ? "PortalLink-030-bulk-v1" : "PortalLink-030-control-v1";
                key = Crypto.Hmac(pairing, Encoding.ASCII.GetBytes(purpose));
            }
            finally { Array.Clear(pairing, 0, pairing.Length); }

            Socket connected = null;
            CableChannel channel = null;
            try
            {
                if (listen && accepted!=null) connected=accepted;
                else if (listen) connected = await AcceptAsync(local, remote, port, token).ConfigureAwait(false);
                else
                {
                    connected = await LinkPair.Dial(local,remote,port,token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                channel = new CableChannel(connected, key, listen);
                if (!channel.LocalEndPoint.Address.Equals(local) || !channel.RemoteEndPoint.Address.Equals(remote) ||
                    (listen ? channel.LocalEndPoint.Port : channel.RemoteEndPoint.Port) != port)
                    throw new IOException("直连端点不匹配。");
                using (token.Register(Abort, connected))
                    await channel.AuthenticateAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return channel;
            }
            catch
            {
                if (channel != null) channel.Dispose();
                else if (connected != null) Abort(connected);
                token.ThrowIfCancellationRequested();
                throw;
            }
            finally { Array.Clear(key, 0, key.Length); }
        }

        // Both endpoints send a short hello, then prove possession of the
        // resulting session keys. OpenAsync never returns a half-ready channel.
        async Task AuthenticateAsync(CancellationToken token)
        {
            await WriteFrameAsync(session.Hello, token).ConfigureAwait(false);
            byte[] hello = await ReadFrameAsync(session.Hello.Length, token).ConfigureAwait(false);
            session.AcceptHello(hello);
            byte[] proof = session.Encrypt(session.TranscriptHash, true);
            await WriteFrameAsync(proof, token).ConfigureAwait(false);
            byte[] response = await ReadFrameAsync(proof.Length, token).ConfigureAwait(false);
            bool confirmation;
            byte[] transcript = session.Decrypt(response, out confirmation);
            if (!confirmation || !Crypto.Equal(transcript, session.TranscriptHash))
                throw new CryptographicException("网线直连配对确认失败。");
        }

        // Four-byte big-endian length. Send the prefix and encrypted body in
        // one operation for small pointer frames. TCP may split any operation.
        async Task WriteFrameAsync(byte[] packet, CancellationToken token)
        {
            int size = packet.Length;
            if (size <= 0 || size > SecureSession.MaxWire) throw new InvalidDataException();
            byte[] frame = new byte[4 + size];
            frame[0] = (byte)(size >> 24); frame[1] = (byte)(size >> 16);
            frame[2] = (byte)(size >> 8); frame[3] = (byte)size;
            Buffer.BlockCopy(packet, 0, frame, 4, size);
            int offset = 0;
            while (offset < frame.Length)
            {
                token.ThrowIfCancellationRequested();
                int sent = await Task<int>.Factory.FromAsync((cb, state) =>
                    socket.BeginSend(frame, offset, frame.Length - offset, SocketFlags.None, cb, state),
                    socket.EndSend, null).ConfigureAwait(false);
                if (sent <= 0) throw new EndOfStreamException();
                offset += sent;
            }
        }

        async Task ReadAllAsync(byte[] output, CancellationToken token)
        {
            int offset = 0;
            while (offset < output.Length)
            {
                token.ThrowIfCancellationRequested();
                int count = await Task<int>.Factory.FromAsync((cb, state) =>
                    socket.BeginReceive(output, offset, output.Length - offset, SocketFlags.None, cb, state),
                    socket.EndReceive, null).ConfigureAwait(false);
                if (count <= 0) throw new EndOfStreamException();
                offset += count;
            }
        }
        async Task<byte[]> ReadFrameAsync(int expected, CancellationToken token)
        {
            await ReadAllAsync(prefix, token).ConfigureAwait(false);
            int size = (prefix[0] << 24) | (prefix[1] << 16) | (prefix[2] << 8) | prefix[3];
            if (size <= 0 || size > SecureSession.MaxWire || (expected != 0 && expected != size))
                throw new InvalidDataException("网线直连数据长度无效。");
            byte[] packet = new byte[size];
            await ReadAllAsync(packet, token).ConfigureAwait(false);
            return packet;
        }

        void RequireOpen()
        {
            if (Volatile.Read(ref closed) != 0) throw new ObjectDisposedException("CableChannel");
        }
        internal async Task SendAsync(byte[] data, CancellationToken token)
        {
            if (data == null || data.Length > SecureSession.MaxPlaintext) throw new ArgumentException("消息过大。");
            RequireOpen();
            await sendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // After sequence assignment a partial write invalidates this
                // session. Never retry an old frame through a replacement link.
                using (token.Register(Abort, socket))
                {
                    byte[] packet;
                    lock (cryptoGate) { RequireOpen(); packet = session.Encrypt(data, false); }
                    await WriteFrameAsync(packet, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
            }
            catch { Dispose(); token.ThrowIfCancellationRequested(); throw; }
            finally { sendLock.Release(); }
        }
        internal async Task<byte[]> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireOpen();
            if (Interlocked.CompareExchange(ref reading, 1, 0) != 0)
                throw new InvalidOperationException("直连通道已在读取。");
            try
            {
                byte[] packet;
                using (token.Register(Abort, socket)) packet = await ReadFrameAsync(0, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                lock (cryptoGate)
                {
                    RequireOpen();
                    bool confirmation;
                    byte[] data = session.Decrypt(packet, out confirmation);
                    if (confirmation) throw new InvalidDataException("重复的配对确认。");
                    return data;
                }
            }
            catch { Dispose(); token.ThrowIfCancellationRequested(); throw; }
            finally { Volatile.Write(ref reading, 0); }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            Abort(socket);
            lock (cryptoGate) session.Dispose();
            // SemaphoreSlim owns no wait handle here. Pending writers must be
            // able to finish the release path after socket shutdown.
        }
    }
}


