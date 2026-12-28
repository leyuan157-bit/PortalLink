using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Portal
{
    public sealed class TransferProgress
    {
        // Direction is "send" or "receive". Byte counts and speed describe this file.
        public string Direction;
        public string FileName;
        public long CompletedBytes;
        public long TotalBytes;
        public double BytesPerSecond;
        public bool Complete;
    }

    // Only authenticated peer frames belong here. No file is executed or overwritten.
    public sealed class FileBridge : IDisposable
    {
        public const int ChunkBytes = 128 * 1024;
        public const long MaximumFileBytes = 20L * 1024 * 1024 * 1024;
        public const int MaximumBatchFiles = 4096;
        const int MaximumIncoming = 4;
        const int WaitSeconds = 30;
        readonly Func<byte[], Task> send;
        readonly string root;
        readonly SemaphoreSlim receiveGate = new SemaphoreSlim(1, 1);
        readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
        readonly object sync = new object();
        readonly Dictionary<Guid, Outgoing> outgoing = new Dictionary<Guid, Outgoing>();
        readonly Dictionary<Guid, Incoming> incoming = new Dictionary<Guid, Incoming>();
        readonly Dictionary<Guid, Batch> batches = new Dictionary<Guid, Batch>();
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly Timer timer;
        CancellationTokenSource currentSend;
        volatile bool disposed;
        volatile bool acceptFiles = true;

        public event Action<string> Status;
        public event Action<string> FileReceived;
        public event Action<double> Progress;
        public event Action<TransferProgress> DetailedProgress;
        public Func<bool> PeerReady;
        public bool AcceptFiles { get { return acceptFiles; } set { acceptFiles = value; } }
        public string ReceiveDirectory { get { return root; } }
        internal bool TransferActive
        {
            get
            {
                lock (sync) if (currentSend != null || outgoing.Count != 0) return true;
                if (!receiveGate.Wait(0)) return true;
                try { return incoming.Count != 0 || batches.Count != 0; }
                finally { receiveGate.Release(); }
            }
        }

        sealed class Outgoing
        {
            public readonly TaskCompletionSource<bool> Accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<bool> Finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        sealed class Incoming : IDisposable
        {
            public Guid Id;
            public string Part, Target;
            public long Length, Written;
            public uint NextChunk;
            public DateTime LastActivity;
            public FileStream Stream;
            public SHA256 Hash;
            public bool Complete, OwnsPart;
            public Guid BatchId;
            public Stopwatch Clock;
            public long LastDetailsMs = -1000;
            public void Dispose()
            {
                if (Stream != null) { Stream.Dispose(); Stream = null; }
                if (Hash != null) { Hash.Dispose(); Hash = null; }
                if (!Complete && OwnsPart && Part != null) { try { File.Delete(Part); } catch { } }
            }
        }
        sealed class Batch
        {
            public int Count, Offered, Completed;
            public DateTime LastActivity;
            // Directory drops keep their original top-level name, without merging existing folders.
            public readonly Dictionary<string, string> TopDirectories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        sealed class Item { public string Full, Relative; public long Length; }

        public FileBridge(Func<byte[], Task> sender, string receiveDirectory, bool lazyFolder=false)
        {
            if (sender == null) throw new ArgumentNullException("sender");
            if (String.IsNullOrWhiteSpace(receiveDirectory)) throw new ArgumentException("接收目录不能为空");
            send = sender;
            string fullRoot = Path.GetFullPath(receiveDirectory);
            if (fullRoot.TrimEnd('\\', '/') == Path.GetPathRoot(fullRoot).TrimEnd('\\', '/')) throw new ArgumentException("请选择具体的接收文件夹，不能使用磁盘根目录");
            root = fullRoot.TrimEnd(Path.DirectorySeparatorChar);
            if(!lazyFolder)Directory.CreateDirectory(root);
            EnsureNoReparse(root, root);
            timer = new Timer(delegate { CleanupExpired(); }, null, 15000, 15000);
        }

        public async Task SendPathsAsync(string[] paths)
        {
            ThrowIfDisposed();
            // Reject overlapping drops instead of silently queueing sensitive files for much later.
            if (!await sendGate.WaitAsync(0).ConfigureAwait(false)) throw new InvalidOperationException("已有文件正在发送，请等它完成后再拖入。");
            CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            lock (sync) currentSend = cts;
            try
            {
                EnsurePeer();
                List<Item> files = Collect(paths);
                if (files.Count == 0) throw new IOException("没有可发送的普通文件。空文件夹和链接会跳过。");
                long total = 0, completed = 0;
                foreach (Item item in files) total = checked(total + item.Length);
                Guid batchId = Guid.NewGuid();
                RaiseStatus("准备发送 " + files.Count + " 个文件");
                RaiseProgress(0);
                foreach (Item item in files)
                {
                    cts.Token.ThrowIfCancellationRequested(); EnsurePeer();
                    Guid id = Guid.NewGuid();
                    Outgoing state = new Outgoing();
                    lock (sync) outgoing.Add(id, state);
                    try
                    {
                        // Share.Read prevents a local writer from changing the file during transmission.
                        using (FileStream stream = new FileStream(item.Full, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkBytes, FileOptions.SequentialScan))
                        using (SHA256 hash = SHA256.Create())
                        {
                            if ((File.GetAttributes(item.Full) & FileAttributes.ReparsePoint) != 0) throw new IOException("不能发送文件链接");
                            if (stream.Length != item.Length) throw new IOException("文件大小已改变，请重新拖入");
                            await send(Packet(0x10, id, delegate(BinaryWriter w) {
                                w.Write(batchId.ToByteArray()); w.Write(files.Count); WriteText(w, item.Relative); w.Write(item.Length);
                            })).ConfigureAwait(false);
                            await WaitFor(state.Accepted.Task, cts.Token).ConfigureAwait(false);
                            RaiseStatus("正在发送：" + Path.GetFileName(item.Relative));
                            Stopwatch clock = Stopwatch.StartNew(); long lastDetailsMs = -1000;
                            RaiseDetailed("send", item.Relative, 0, item.Length, clock, ref lastDetailsMs, false, true);
                            byte[] buffer = new byte[ChunkBytes];
                            long sent = 0; uint sequence = 0;
                            int read;
                            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false)) != 0)
                            {
                                EnsurePeer(); cts.Token.ThrowIfCancellationRequested();
                                hash.TransformBlock(buffer, 0, read, null, 0);
                                int count = read; uint seq = sequence++;
                                await send(Packet(0x12, id, delegate(BinaryWriter w) { w.Write(seq); w.Write(count); w.Write(buffer, 0, count); })).ConfigureAwait(false);
                                sent += count;
                                RaiseProgress(total == 0 ? 0 : (double)(completed + sent) / total);
                                RaiseDetailed("send", item.Relative, sent, item.Length, clock, ref lastDetailsMs, false, sent == item.Length);
                            }
                            if (sent != item.Length) throw new IOException("文件在发送时发生变化");
                            hash.TransformFinalBlock(new byte[0], 0, 0);
                            await send(Packet(0x13, id, delegate(BinaryWriter w) { w.Write(hash.Hash); })).ConfigureAwait(false);
                            await WaitFor(state.Finished.Task, cts.Token).ConfigureAwait(false);
                            RaiseDetailed("send", item.Relative, sent, item.Length, clock, ref lastDetailsMs, true, true);
                        }
                        completed += item.Length;
                    }
                    catch
                    {
                        CancelPeerBackground(id, "发送已取消或失败");
                        throw;
                    }
                    finally { lock (sync) outgoing.Remove(id); }
                }
                RaiseProgress(1);
                RaiseStatus("已送达 " + files.Count + " 个文件");
            }
            catch (OperationCanceledException) { RaiseStatus("传输已取消"); throw; }
            catch (Exception ex) { RaiseStatus("发送失败：" + ex.Message); throw; }
            finally
            {
                lock (sync) { if (currentSend == cts) currentSend = null; }
                cts.Dispose(); sendGate.Release();
            }
        }

        public async Task ReceiveAsync(byte[] message)
        {
            if (disposed || message == null || message.Length == 0 || message[0] < 0x10 || message[0] > 0x15) return;
            await receiveGate.WaitAsync().ConfigureAwait(false);
            Guid id = Guid.Empty;
            byte kind = message[0];
            Task errorResponse = null;
            try
            {
                if (disposed) return;
                if (message.Length < 17 || message.Length > ChunkBytes + 8192) throw new InvalidDataException("文件消息长度无效");
                using (MemoryStream ms = new MemoryStream(message, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    r.ReadByte(); id = ReadGuid(r);
                    if (id == Guid.Empty) throw new InvalidDataException("无效的传输标识");
                    if (kind == 0x10) await Offer(r, id).ConfigureAwait(false);
                    else if (kind == 0x11 || kind == 0x14)
                    {
                        byte success = r.ReadByte(); string reason = ReadText(r, 2048); End(r);
                        if (success > 1) throw new InvalidDataException("无效的传输响应");
                        Outgoing state;
                        lock (sync) outgoing.TryGetValue(id, out state);
                        if (state != null)
                        {
                            TaskCompletionSource<bool> tcs = kind == 0x11 ? state.Accepted : state.Finished;
                            if (success == 1) tcs.TrySetResult(true);
                            else tcs.TrySetException(new IOException("另一台拒绝接收：" + reason));
                        }
                    }
                    else if (kind == 0x12) Chunk(r, id);
                    else if (kind == 0x13) await Finish(r, id).ConfigureAwait(false);
                    else
                    {
                        string reason = ReadText(r, 2048); End(r);
                        DropIncoming(id);
                        Outgoing state;
                        lock (sync) outgoing.TryGetValue(id, out state);
                        if (state != null)
                        {
                            state.Accepted.TrySetException(new IOException("另一台取消了传输：" + reason));
                            state.Finished.TrySetException(new IOException("另一台取消了传输：" + reason));
                        }
                        RaiseStatus("文件传输已取消");
                    }
                }
            }
            catch (Exception ex)
            {
                if (id != Guid.Empty)
                {
                    DropIncoming(id);
                    if (kind == 0x10) errorResponse = Respond(0x11, id, false, ex.Message);
                    else if (kind != 0x11 && kind != 0x14 && kind != 0x15) errorResponse = CancelPeer(id, ex.Message);
                }
                RaiseStatus("接收失败：" + ex.Message);
            }
            finally { receiveGate.Release(); }
            if (errorResponse != null) await errorResponse.ConfigureAwait(false);
        }

        async Task Offer(BinaryReader r, Guid id)
        {
            Guid batchId = ReadGuid(r); int count = r.ReadInt32();
            string relative = ReadText(r, 4096); long length = r.ReadInt64(); End(r);
            if (!AcceptFiles) throw new IOException("已暂停接收文件");
            if (incoming.ContainsKey(id)) throw new InvalidDataException("重复的传输标识");
            if (incoming.Count >= MaximumIncoming) throw new IOException("同时接收的文件过多");
            if (batchId == Guid.Empty || count < 1 || count > MaximumBatchFiles) throw new InvalidDataException("文件批次无效");
            if (length < 0 || length > MaximumFileBytes) throw new IOException("单个文件最大支持 20 GiB");
            relative = ValidateRelative(relative);
            EnsureNoReparse(root, root);
            Directory.CreateDirectory(root); EnsureNoReparse(root,root);
            DriveInfo drive = new DriveInfo(Path.GetPathRoot(root));
            if (drive.IsReady && drive.AvailableFreeSpace < length + 16L * 1024 * 1024) throw new IOException("接收磁盘剩余空间不足");
            Batch batch;
            if (!batches.TryGetValue(batchId, out batch))
            {
                if (batches.Count >= 32) throw new IOException("接收批次过多，请稍后重试");
                batch = new Batch { Count = count, Offered = 0, LastActivity = DateTime.UtcNow };
                batches.Add(batchId, batch);
            }
            if (batch.Count != count || batch.Offered >= batch.Count) throw new InvalidDataException("批次中的文件数量无效");
            batch.Offered++; batch.LastActivity = DateTime.UtcNow;
            string[] pieces = relative.Split(Path.DirectorySeparatorChar);
            string target;
            if (pieces.Length > 1)
            {
                string folder;
                if (!batch.TopDirectories.TryGetValue(pieces[0], out folder))
                {
                    folder = UniquePath(Path.Combine(root, pieces[0]), true);
                    EnsureNoReparse(root, folder);
                    Directory.CreateDirectory(folder); EnsureNoReparse(root, folder);
                    batch.TopDirectories.Add(pieces[0], folder);
                }
                string rest = String.Join(Path.DirectorySeparatorChar.ToString(), pieces, 1, pieces.Length - 1);
                target = Path.GetFullPath(Path.Combine(folder, rest));
            }
            else target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("非法接收路径");
            string parent = Path.GetDirectoryName(target);
            EnsureNoReparse(root, parent);
            Directory.CreateDirectory(parent); EnsureNoReparse(root, parent);
            target = UniquePath(target, false);
            string partials = Path.Combine(root, ".portal-partials");
            EnsureNoReparse(root, partials); Directory.CreateDirectory(partials); EnsureNoReparse(root, partials);
            try { File.SetAttributes(partials, File.GetAttributes(partials) | FileAttributes.Hidden); } catch { }
            Incoming state = new Incoming { Id = id, BatchId = batchId, Target = target, Part = Path.Combine(partials, id.ToString("N") + ".part"), Length = length, LastActivity = DateTime.UtcNow, Clock = Stopwatch.StartNew() };
            try
            {
                state.Stream = new FileStream(state.Part, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkBytes, FileOptions.SequentialScan);
                state.OwnsPart = true;
                state.Hash = SHA256.Create(); incoming.Add(id, state);
            }
            catch { state.Dispose(); CleanPartialsDirectory(); throw; }
            RaiseStatus("正在接收：" + Path.GetFileName(relative));
            RaiseDetailed("receive", relative, 0, length, state.Clock, ref state.LastDetailsMs, false, true);
            await Respond(0x11, id, true, "").ConfigureAwait(false);
        }

        void Chunk(BinaryReader r, Guid id)
        {
            Incoming state;
            if (!incoming.TryGetValue(id, out state)) throw new InvalidDataException("找不到对应的文件传输");
            if (!AcceptFiles) throw new IOException("已暂停接收文件");
            uint sequence = r.ReadUInt32(); int size = r.ReadInt32();
            if (sequence != state.NextChunk || size < 1 || size > ChunkBytes || r.BaseStream.Length - r.BaseStream.Position != size) throw new InvalidDataException("文件分块无效或顺序错误");
            if (state.Written + size > state.Length) throw new InvalidDataException("文件超过声明大小");
            byte[] data = r.ReadBytes(size);
            state.Stream.Write(data, 0, data.Length); state.Hash.TransformBlock(data, 0, data.Length, null, 0);
            state.Written += data.Length; state.NextChunk++; state.LastActivity = DateTime.UtcNow;
            Batch batch; if (batches.TryGetValue(state.BatchId, out batch)) batch.LastActivity = state.LastActivity;
            RaiseProgress(state.Length == 0 ? 0 : (double)state.Written / state.Length);
            RaiseDetailed("receive", state.Target, state.Written, state.Length, state.Clock, ref state.LastDetailsMs, false, state.Written == state.Length);
        }

        async Task Finish(BinaryReader r, Guid id)
        {
            byte[] expected = r.ReadBytes(32); if (expected.Length != 32) throw new InvalidDataException("文件校验信息不完整"); End(r);
            Incoming state;
            if (!incoming.TryGetValue(id, out state)) throw new InvalidDataException("找不到对应的文件传输");
            if (state.Written != state.Length) throw new InvalidDataException("文件尚未接收完整");
            state.Hash.TransformFinalBlock(new byte[0], 0, 0);
            if (!Equal(expected, state.Hash.Hash)) throw new InvalidDataException("文件校验失败，未保存不完整内容");
            state.Stream.Flush(true); state.Stream.Dispose(); state.Stream = null;
            EnsureNoReparse(root, Path.GetDirectoryName(state.Target));
            string target = UniquePath(state.Target, false);
            if (!AcceptFiles) throw new IOException("已暂停接收文件");
            File.Move(state.Part, target); state.Complete = true;
            incoming.Remove(id); state.Dispose();
            CleanPartialsDirectory();
            Batch completedBatch;
            if (batches.TryGetValue(state.BatchId, out completedBatch))
            {
                completedBatch.Completed++;
                if (completedBatch.Completed >= completedBatch.Count) batches.Remove(state.BatchId);
            }
            // Preserve Windows' downloaded-file warning where the filesystem supports it.
            try { File.WriteAllText(target + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", Encoding.ASCII); } catch { }
            RaiseProgress(1); RaiseStatus("已收到：" + Path.GetFileName(target));
            RaiseDetailed("receive", target, state.Written, state.Length, state.Clock, ref state.LastDetailsMs, true, true);
            Action<string> handler = FileReceived; if (handler != null) { try { handler(target); } catch { } }
            await Respond(0x14, id, true, "").ConfigureAwait(false);
        }

        public void CancelAll()
        {
            CancellationTokenSource cts;
            lock (sync) cts = currentSend;
            if (cts != null) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
            ClearIncomingAsync();
        }

        async void ClearIncomingAsync()
        {
            await receiveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                List<Guid> ids = new List<Guid>(incoming.Keys);
                foreach (Guid id in ids) { DropIncoming(id); await CancelPeer(id, "接收已取消").ConfigureAwait(false); }
                batches.Clear();
            }
            catch { }
            finally { receiveGate.Release(); }
        }

        async void CleanupExpired()
        {
            if (disposed || !await receiveGate.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                DateTime now = DateTime.UtcNow;
                List<Guid> ids = new List<Guid>();
                foreach (KeyValuePair<Guid, Incoming> p in incoming) if ((now - p.Value.LastActivity).TotalMinutes > 5) ids.Add(p.Key);
                foreach (Guid id in ids) { DropIncoming(id); await CancelPeer(id, "传输超时").ConfigureAwait(false); }
                ids.Clear();
                foreach (KeyValuePair<Guid, Batch> p in batches) if ((now - p.Value.LastActivity).TotalMinutes > 30) ids.Add(p.Key);
                foreach (Guid id in ids) batches.Remove(id);
            }
            catch { }
            finally { receiveGate.Release(); }
        }

        void DropIncoming(Guid id)
        {
            Incoming state;
            if (incoming.TryGetValue(id, out state))
            {
                incoming.Remove(id); state.Dispose();
                CleanPartialsDirectory();
                bool otherActive = false;
                foreach (Incoming other in incoming.Values) if (other.BatchId == state.BatchId) { otherActive = true; break; }
                if (!otherActive) batches.Remove(state.BatchId);
            }
        }
        void CleanPartialsDirectory()
        {
            // Only remove this application's empty staging directory, never recurse.
            string partials = Path.Combine(root, ".portal-partials");
            try { EnsureNoReparse(root, partials); if (Directory.Exists(partials)) Directory.Delete(partials, false); } catch { }
        }
        async Task Respond(byte kind, Guid id, bool ok, string reason)
        {
            try { await send(Packet(kind, id, delegate(BinaryWriter w) { w.Write((byte)(ok ? 1 : 0)); WriteText(w, TrimReason(reason)); })).ConfigureAwait(false); } catch { }
        }
        async Task CancelPeer(Guid id, string reason)
        {
            try { await send(Packet(0x15, id, delegate(BinaryWriter w) { WriteText(w, TrimReason(reason)); })).ConfigureAwait(false); } catch { }
        }
        async void CancelPeerBackground(Guid id, string reason) { await CancelPeer(id, reason).ConfigureAwait(false); }
        static string TrimReason(string text) { if (text == null) return ""; return text.Length > 300 ? text.Substring(0, 300) : text; }
        static async Task WaitFor(Task<bool> task, CancellationToken token)
        {
            Task delay = Task.Delay(TimeSpan.FromSeconds(WaitSeconds), token);
            if (await Task.WhenAny(task, delay).ConfigureAwait(false) != task) { token.ThrowIfCancellationRequested(); throw new TimeoutException("另一台没有及时回应，请确认它在线"); }
            await task.ConfigureAwait(false);
        }
        static byte[] Packet(byte kind, Guid id, Action<BinaryWriter> body)
        {
            using (MemoryStream ms = new MemoryStream()) using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
            { w.Write(kind); w.Write(id.ToByteArray()); body(w); w.Flush(); return ms.ToArray(); }
        }
        static void WriteText(BinaryWriter w, string text) { byte[] b = Encoding.UTF8.GetBytes(text); w.Write(b.Length); w.Write(b); }
        static string ReadText(BinaryReader r, int maximum)
        {
            int size = r.ReadInt32(); if (size < 0 || size > maximum || size > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("文件文字字段过长或不完整");
            return new UTF8Encoding(false, true).GetString(r.ReadBytes(size));
        }
        static Guid ReadGuid(BinaryReader r) { byte[] b = r.ReadBytes(16); if (b.Length != 16) throw new InvalidDataException("文件消息不完整"); return new Guid(b); }
        static void End(BinaryReader r) { if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("文件消息有多余内容"); }
        static bool Equal(byte[] a, byte[] b) { if (a.Length != b.Length) return false; int diff = 0; for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i]; return diff == 0; }
        void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("FileBridge"); }
        void EnsurePeer() { ThrowIfDisposed(); if (PeerReady != null && !PeerReady()) throw new IOException("另一台电脑尚未连接"); }
        void RaiseStatus(string text) { Action<string> h = Status; if (h != null) { try { h(text); } catch { } } }
        void RaiseProgress(double value) { Action<double> h = Progress; if (h != null) { try { h(Math.Max(0, Math.Min(1, value))); } catch { } } }
        void RaiseDetailed(string direction, string name, long completed, long total, Stopwatch clock, ref long lastMs, bool complete, bool force)
        {
            long elapsed = clock.ElapsedMilliseconds;
            if (!force && elapsed - lastMs < 100) return;
            lastMs = elapsed;
            Action<TransferProgress> handler = DetailedProgress;
            if (handler == null) return;
            TransferProgress progress = new TransferProgress {
                Direction = direction, FileName = Path.GetFileName(name), CompletedBytes = completed,
                TotalBytes = total, BytesPerSecond = elapsed > 0 ? completed * 1000.0 / elapsed : 0, Complete = complete
            };
            try { handler(progress); } catch { }
        }

        static string ValidateRelative(string relative)
        {
            if (String.IsNullOrWhiteSpace(relative) || relative.Length > 1024 || Path.IsPathRooted(relative)) throw new InvalidDataException("文件路径无效");
            string[] segments = relative.Replace('/', '\\').Split('\\');
            if (segments[0].Equals(".portal-partials", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件名与传送门临时目录冲突");
            foreach (string s in segments)
            {
                if (s.Length == 0 || s.Length > 255 || s == "." || s == ".." || s != s.TrimEnd(' ', '.') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("文件路径包含非法名称");
                string stem = s.Split('.')[0].ToUpperInvariant();
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem == "CLOCK$" || stem == "CONIN$" || stem == "CONOUT$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '0' && stem[3] <= '9')) throw new InvalidDataException("文件名为 Windows 保留名称");
            }
            return String.Join(Path.DirectorySeparatorChar.ToString(), segments);
        }
        static void EnsureNoReparse(string baseDir, string directory)
        {
            string full = Path.GetFullPath(directory), basis = Path.GetFullPath(baseDir);
            if (!full.Equals(basis, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(basis + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("接收路径越界");
            string cur = full;
            while (true)
            {
                if (Directory.Exists(cur) && (File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) throw new IOException("接收目录不能包含目录链接");
                if (cur.Equals(basis, StringComparison.OrdinalIgnoreCase)) break;
                cur = Path.GetDirectoryName(cur); if (cur == null) throw new IOException("接收目录无效");
            }
        }
        static string UniquePath(string path, bool directory)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string parent = Path.GetDirectoryName(path), leaf = Path.GetFileName(path);
            string extension = directory ? "" : Path.GetExtension(leaf), stem = directory ? leaf : Path.GetFileNameWithoutExtension(leaf);
            for (int i = 2; i < 10000; i++)
            {
                string candidate = Path.Combine(parent, stem + " (" + i + ")" + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            throw new IOException("同名文件过多");
        }
        static List<Item> Collect(string[] paths)
        {
            if (paths == null || paths.Length == 0 || paths.Length > MaximumBatchFiles) throw new ArgumentException("请选择要发送的文件");
            List<Item> items = new List<Item>(); HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string full = Path.GetFullPath(path);
                if (full.TrimEnd('\\', '/') == Path.GetPathRoot(full).TrimEnd('\\', '/')) throw new IOException("不能一次发送整个磁盘，请选择文件或文件夹");
                full = full.TrimEnd(Path.DirectorySeparatorChar);
                if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("找不到要发送的文件", full);
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
                string leaf = Path.GetFileName(full); ValidateRelative(leaf);
                string candidate = leaf; int suffix = 2;
                while (!names.Add(candidate)) { candidate = Path.GetFileNameWithoutExtension(leaf) + " (" + suffix++ + ")" + Path.GetExtension(leaf); }
                AddItem(full, candidate, items, 0);
            }
            return items;
        }
        static void AddItem(string full, string relative, List<Item> items, int depth)
        {
            if (depth > 32) throw new IOException("文件夹层级过深");
            FileAttributes attr = File.GetAttributes(full);
            if ((attr & FileAttributes.ReparsePoint) != 0) return;
            ValidateRelative(relative);
            if ((attr & FileAttributes.Directory) != 0)
            {
                foreach (string child in Directory.EnumerateFileSystemEntries(full)) AddItem(child, Path.Combine(relative, Path.GetFileName(child)), items, depth + 1);
            }
            else
            {
                if (items.Count >= MaximumBatchFiles) throw new IOException("一次最多传送 4096 个文件");
                long length = new FileInfo(full).Length;
                if (length > MaximumFileBytes) throw new IOException("单个文件最大支持 20 GiB");
                items.Add(new Item { Full = full, Relative = relative, Length = length });
            }
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true; timer.Dispose(); lifetime.Cancel(); CancelAll();
            // Gates are intentionally left alive for already-running callbacks to drain safely.
        }
    }
}


