#if !PORTALLINK_DISCOVERY_TESTS
#error This test only runs against loopback-specific discovery.
#endif
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    // The runner links just the transport and file components. No GUI, installed
    // profile, input hooks, real clipboard, adapter enumeration or public peers.
    internal static class SessionTests
    {
        static readonly LinkNic A = LinkNic.Loop("127.0.0.1", "127.0.0.2");
        static readonly LinkNic B = LinkNic.Loop("127.0.0.2", "127.0.0.1");
        static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        static int checks;
        static string stage;

        static void Check(bool pass, string what)
        {
            if (!pass) throw new InvalidOperationException(what);
            Interlocked.Increment(ref checks);
            Console.WriteLine("PASS " + what);
        }

        static async Task Limit(Task operation, int millis, string reason)
        {
            if (await Task.WhenAny(operation, Task.Delay(millis)) != operation)
                throw new TimeoutException(reason);
            await operation;
        }

        static async Task Wait(Func<bool> test, int millis, string what)
        {
            Stopwatch timer = Stopwatch.StartNew();
            while (!test())
            {
                if (timer.ElapsedMilliseconds > millis) throw new TimeoutException(what);
                await Task.Delay(15);
            }
        }

        static async Task<bool> Rejected(Task operation)
        {
            try { await operation; return false; }
            catch (Exception) { return true; }
        }

        static async Task<string[][]> Pair(bool discover)
        {
            stage = discover ? "LinkPair.Run discovery" : "LinkPair.Run direct";
            using (var deadline = new CancellationTokenSource(12000))
            {
                string codeA = null, codeB = null;
                var x = LinkPair.Run(A, true, null, value => { codeA = value; return Task.FromResult(true); }, deadline.Token);
                var y = LinkPair.Run(B, false, discover ? null : A.Address, value => { codeB = value; return Task.FromResult(true); }, deadline.Token);
                await Limit(Task.WhenAll(x, y), 15000, "Pairing deadline");
                Check(codeA != null && codeA.Length == 8 && codeA == codeB, stage + " same user comparison code");
                Check(x.Result[0].Length == 46 && x.Result[0] == y.Result[0], stage + " same pair result");
                Check(x.Result[1] == B.Address.ToString() && y.Result[1] == A.Address.ToString(), stage + " returns exact loopback peers");
                return new[] { x.Result, y.Result };
            }
        }

        // Pause the sender before its second chunk. This makes the concurrency
        // check independent of disk speed, without intercepting the TCP streams.
        sealed class Peer : IDisposable
        {
            internal readonly LinkSession Link;
            internal readonly FileBridge Files;
            internal readonly ConcurrentQueue<byte[]> Received = new ConcurrentQueue<byte[]>();
            internal readonly TaskCompletionSource<bool> Paused = Signal();
            internal readonly TaskCompletionSource<bool> Resume = Signal();
            internal int Lost;
            int chunks;

            static TaskCompletionSource<bool> Signal()
            {
                return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            internal Peer(LinkSession link, string folder)
            {
                Link = link;
                Files = new FileBridge(WriteFile, Path.Combine(Root, folder));
                Files.AcceptFiles = true;
                Files.PeerReady = () => Link.Alive;
                Link.Lost += delegate
                {
                    Files.CancelAll();
                    Resume.TrySetResult(true);
                    Interlocked.Increment(ref Lost);
                };
                Link.Start(Received.Enqueue, Files.ReceiveAsync);
            }
            async Task WriteFile(byte[] message)
            {
                if (message[0] == 0x12 && Interlocked.Increment(ref chunks) == 2)
                {
                    Paused.TrySetResult(true);
                    await Resume.Task;
                }
                await Link.SendFile(message);
            }
            public void Dispose()
            {
                Link.Dispose();
                Resume.TrySetResult(true);
                Files.Dispose();
            }
        }

        static async Task<LinkSession[]> Open(string[][] paired, IPAddress remembered, string name)
        {
            stage = name;
            using (var deadline = new CancellationTokenSource(12500))
            {
                var x = LinkSession.Open(A, true, paired[0][0], IPAddress.Parse(paired[0][1]), deadline.Token);
                var y = LinkSession.Open(B, false, paired[1][0], remembered, deadline.Token);
                await Limit(Task.WhenAll(x, y), 15000, "Session open deadline");
                Check(x.Result.Alive && y.Result.Alive && x.Result.Peer.Equals(B.Address) && y.Result.Peer.Equals(A.Address),
                    name + " authenticated both control and bulk lanes");
                return new[] { x.Result, y.Result };
            }
        }

        static async Task Isolation(string[][] one, string[][] another)
        {
            stage = "Different pairings";
            Check(one[0][0] != another[0][0], "Two independent pairings");
            using (var deadline = new CancellationTokenSource(6000))
            {
                var x = LinkSession.Open(A, true, one[0][0], B.Address, deadline.Token);
                var y = LinkSession.Open(B, false, another[1][0], A.Address, deadline.Token);
                var both = Task.WhenAll(Rejected(x), Rejected(y));
                await Limit(both, 8000, "Different pairs still pending");
                if (!both.Result[0]) x.Result.Dispose();
                if (!both.Result[1]) y.Result.Dispose();
                Check(both.Result[0] && both.Result[1] && !deadline.IsCancellationRequested,
                    "Unrelated paired peers cannot establish a session at remembered IPs");
            }
        }

        static string SourceFile(string name, int length, int seed)
        {
            string path = Path.Combine(Root, name);
            byte[] buffer = new byte[FileBridge.ChunkBytes];
            Random r = new Random(seed);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                while (length > 0)
                {
                    r.NextBytes(buffer);
                    int n = Math.Min(length, buffer.Length);
                    output.Write(buffer, 0, n);
                    length -= n;
                }
            }
            return path;
        }
        static byte[] Digest(string path)
        {
            using (var hash = SHA256.Create())
            using (var input = File.OpenRead(path)) return hash.ComputeHash(input);
        }
        static void VerifyFile(string source, Peer recipient)
        {
            string received = Path.Combine(recipient.Files.ReceiveDirectory, Path.GetFileName(source));
            Check(File.Exists(received) && Crypto.Equal(Digest(source), Digest(received)), "File SHA-256 " + Path.GetFileName(source));
            File.Delete(received); // Known synthetic files in this run's GUID directory only.
        }

        static async Task Traffic(Peer source, Peer recipient, string route, int count)
        {
            var expected = new List<byte[]>();
            byte[] group = Guid.NewGuid().ToByteArray();
            for (int i = 0; i < count; ++i)
            {
                byte[] motion = Crypto.Join(new byte[] { 0x20, 4 }, group, BitConverter.GetBytes(i + 1), BitConverter.GetBytes(-i));
                expected.Add(motion);
                // Await each item so movement aggregation cannot change the fixture.
                await source.Link.SendInput(motion);
                if (i % 8 == 0)
                {
                    byte[] text = Crypto.Join(new byte[] { 0x21 }, Encoding.UTF8.GetBytes(route + "-\u6a21\u62df-" + i));
                    expected.Add(text);
                    await source.Link.SendInput(text);
                }
            }
            await Wait(() => recipient.Received.Count >= expected.Count, 4500, route + " receive");
            foreach (var item in expected)
            {
                byte[] data;
                if (!recipient.Received.TryDequeue(out data) || !Crypto.Equal(data, item))
                    throw new InvalidDataException("Mixed or unordered synthetic frames " + route);
            }
            Check(recipient.Received.IsEmpty, route + " " + expected.Count + " movement/text frames in order without leaked heartbeats");
        }

        static async Task Latency(Peer a, Peer b)
        {
            await Wait(() => a.Link.Latency(0) > 0 && a.Link.Latency(1) > 0 &&
                b.Link.Latency(0) > 0 && b.Link.Latency(1) > 0, 5500, "Authenticated latency sample");
            Check(a.Link.Alive && b.Link.Alive, "RTT available in both directions on both channels");
            Console.WriteLine("Loopback RTT A ctrl/file " + a.Link.Latency(0) + "/" + a.Link.Latency(1) +
                " ms, B ctrl/file " + b.Link.Latency(0) + "/" + b.Link.Latency(1) + " ms.");
        }

        static async Task Load(string[][] paired, string first, string second)
        {
            var opened = await Open(paired, IPAddress.Parse(paired[1][1]), "Remembered-IP connection");
            using (var a = new Peer(opened[0], "left"))
            using (var b = new Peer(opened[1], "right"))
            {
                stage = "Two simultaneous files";
                var fromA = a.Files.SendPathsAsync(new[] { first });
                var fromB = b.Files.SendPathsAsync(new[] { second });
                await Limit(Task.WhenAll(a.Paused.Task, b.Paused.Task), 6000, "Both bulk writes in progress");
                Check(a.Files.TransferActive && b.Files.TransferActive, "Simultaneous bidirectional bulk transfers in progress");
                await Latency(a, b);
                await Limit(Task.WhenAll(Traffic(a, b, "A to B busy", 64), Traffic(b, a, "B to A busy", 64)),
                    8000, "Control while bulk paused");
                a.Resume.SetResult(true);
                b.Resume.SetResult(true);
                await Limit(Task.WhenAll(fromA, fromB, Traffic(a, b, "A to B", 160), Traffic(b, a, "B to A", 160)),
                    20000, "Concurrent transfer");
                VerifyFile(first, b);
                VerifyFile(second, a);
                Check(a.Link.Alive && b.Link.Alive && !a.Files.TransferActive && !b.Files.TransferActive,
                    "No pending transfers or premature disconnect");
                stage = "Graceful peer disconnect";
                a.Link.Dispose();
                await Wait(() => Volatile.Read(ref b.Lost) != 0, 6000, "Peer close signal");
                Check(!b.Link.Alive && b.Lost == 1 && a.Lost == 0 && b.Link.Latency(0) == -1 && b.Link.Latency(1) == -1,
                    "Peer close retires both channels, clears RTT and delivers a single loss");
                Check(await Rejected(b.Link.SendInput(new byte[] { 0x21, 1 })) &&
                    await Rejected(b.Link.SendFile(new byte[] { 0x10, 1 })), "Retired session cannot queue more data");
            }
        }

        static async Task RejoinAndFail(string[][] paired, string file)
        {
            // 127.0.0.3 is deliberately not allowed by either synthetic NIC. The
            // current peer must be rediscovered, never contacted at the stale IP.
            var opened = await Open(paired, IPAddress.Parse("127.0.0.3"), "Stale-IP rediscovery after disconnect");
            using (var a = new Peer(opened[0], "retry-left"))
            using (var b = new Peer(opened[1], "retry-right"))
            {
                await Latency(a, b);
                await Task.WhenAll(Traffic(a, b, "Rejoined A to B", 8), Traffic(b, a, "Rejoined B to A", 8));
                stage = "Failure while receiving";
                var sending = a.Files.SendPathsAsync(new[] { file });
                await Limit(a.Paused.Task, 6000, "Simulated failure fixture");
                Check(b.Files.TransferActive, "Receiver has an unfinished file");
                b.Link.Fail();
                b.Link.Fail();
                await Wait(() => Volatile.Read(ref a.Lost) != 0 && Volatile.Read(ref b.Lost) != 0, 6000, "Loss notification");
                Task<bool> aborted = Rejected(sending);
                await Limit(aborted, 5000, "Aborted send completion");
                await Wait(() => !a.Files.TransferActive && !b.Files.TransferActive, 3000, "Clear canceled transfer");
                Check(a.Lost == 1 && b.Lost == 1 && !a.Link.Alive && !b.Link.Alive, "Idempotent failure release at both peers");
                Check(aborted.Result && (sending.IsFaulted || sending.IsCanceled), "Interrupted send cannot report success");
                Check(Directory.GetFileSystemEntries(b.Files.ReceiveDirectory).Length == 0, "Aborted receive leaves no final or partial file");
            }
        }

        static async Task Run()
        {
            string leaf = new DirectoryInfo(Root).Name;
            Guid unique;
            if (!leaf.StartsWith("loop-session-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(leaf.Substring("loop-session-".Length), "N", out unique))
                throw new InvalidOperationException("Use run-session.ps1 in its isolated GUID directory");
            Check(IPAddress.IsLoopback(A.Address) && IPAddress.IsLoopback(B.Address) &&
                A.TestPeer.Equals(B.Address) && B.TestPeer.Equals(A.Address), "Private loopback fixture only");
            string[][] paired = await Pair(true);
            string first = SourceFile("generated-A.bin", 8 * 1024 * 1024 + 317, 12);
            string second = SourceFile("generated-B.bin", 4 * 1024 * 1024 + 69, 23);
            try
            {
                await Load(paired, first, second);
                await RejoinAndFail(paired, first);
                string[][] other = await Pair(false);
                await Isolation(paired, other);
                var opened = await Open(paired, null, "Authenticated rediscovery after failure");
                using (var a = new Peer(opened[0], "last-A"))
                using (var b = new Peer(opened[1], "last-B"))
                {
                    await Latency(a, b);
                    await Traffic(a, b, "Final fresh session", 16);
                }
            }
            finally { File.Delete(first); File.Delete(second); }
        }

        static int Main()
        {
            try
            {
                Limit(Run(), 90000, "Suite deadline").GetAwaiter().GetResult();
                Console.WriteLine("TOTAL PASS " + checks + " loopback-only session checks. No real profiles, key hooks, clipboard or client.");
                return 0;
            }
            catch (Exception e)
            {
                Console.WriteLine("FAIL " + stage + " " + e.GetType().Name + " " + e.Message);
                Console.WriteLine(e.StackTrace);
                return 1;
            }
        }
    }
}
