using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Portal;

class Tests
{
    static string root;
    static int assertions;
    static void Check(bool ok, string description) { if (!ok) throw new Exception("FAIL: " + description); assertions++; Console.WriteLine("PASS: " + description); }
    static string Dir(string name) { string p = Path.Combine(root, name); Directory.CreateDirectory(p); return p; }
    static byte[] Frame(byte kind, Guid id, Action<BinaryWriter> body)
    {
        using (MemoryStream ms = new MemoryStream()) using (BinaryWriter w = new BinaryWriter(ms)) { w.Write(kind); w.Write(id.ToByteArray()); body(w); return ms.ToArray(); }
    }
    static void Text(BinaryWriter w, string s) { byte[] b = Encoding.UTF8.GetBytes(s); w.Write(b.Length); w.Write(b); }
    static byte[] Offer(Guid id, Guid batch, string path, long size, int count) { return Frame(0x10,id,delegate(BinaryWriter w) { w.Write(batch.ToByteArray()); w.Write(count); Text(w,path); w.Write(size); }); }
    static byte[] Chunk(Guid id, uint seq, byte[] data) { return Frame(0x12,id,delegate(BinaryWriter w) { w.Write(seq); w.Write(data.Length); w.Write(data); }); }
    static byte[] Finish(Guid id, byte[] data) { using (SHA256 sha = SHA256.Create()) { byte[] h=sha.ComputeHash(data); return Frame(0x13,id,delegate(BinaryWriter w){w.Write(h);}); } }
    sealed class Pair : IDisposable
    {
        public FileBridge A, B;
        public List<string> ReceivedA = new List<string>(), ReceivedB = new List<string>();
        readonly BlockingCollection<byte[]> qa = new BlockingCollection<byte[]>(), qb = new BlockingCollection<byte[]>();
        readonly Task workerA, workerB;
        public bool CorruptFinish;
        public Pair(string name)
        {
            A = new FileBridge(delegate(byte[] b) { byte[] copy=(byte[])b.Clone(); if(CorruptFinish && copy[0]==0x13) copy[copy.Length-1]^=1; qb.Add(copy); return Task.FromResult(0); }, Dir(name+"-A"));
            B = new FileBridge(delegate(byte[] b) { qa.Add((byte[])b.Clone()); return Task.FromResult(0); }, Dir(name+"-B"));
            A.PeerReady = B.PeerReady = delegate { return true; };
            A.FileReceived += delegate(string p) { ReceivedA.Add(p); }; B.FileReceived += delegate(string p) { ReceivedB.Add(p); };
            workerA = Task.Run(async delegate { foreach(byte[] b in qa.GetConsumingEnumerable()) await A.ReceiveAsync(b); });
            workerB = Task.Run(async delegate { foreach(byte[] b in qb.GetConsumingEnumerable()) await B.ReceiveAsync(b); });
        }
        public void Dispose() { A.Dispose(); B.Dispose(); qa.CompleteAdding(); qb.CompleteAdding(); Task.WaitAll(new[]{workerA,workerB},3000); }
    }
    static async Task Run()
    {
        string source=Dir("source"), nested=Path.Combine(source,"nested"); Directory.CreateDirectory(nested);
        byte[] data=new byte[FileBridge.ChunkBytes*3+17]; new Random(72).NextBytes(data);
        File.WriteAllBytes(Path.Combine(nested,"中文文件.bin"),data); File.WriteAllBytes(Path.Combine(source,"empty.txt"),new byte[0]);
        string reverse=Path.Combine(Dir("reverse"),"return.txt"); File.WriteAllText(reverse,"bidirectional test");
        using(Pair p=new Pair("normal"))
        {
            int detailedSent=0,detailedReceived=0;
            p.A.DetailedProgress+=delegate(TransferProgress t){if(t.Complete && t.Direction=="send") detailedSent++;};
            p.B.DetailedProgress+=delegate(TransferProgress t){if(t.Complete && t.Direction=="receive") detailedReceived++;};
            await Task.WhenAll(p.A.SendPathsAsync(new[]{source}), p.B.SendPathsAsync(new[]{reverse}));
            Check(p.ReceivedB.Count==2 && p.ReceivedA.Count==1,"simultaneous bidirectional transfer with multiple files");
            Check(Path.GetDirectoryName(p.ReceivedA[0])==p.A.ReceiveDirectory,"standalone file lands directly in destination root");
            Check(p.ReceivedB.Any(x=>new FileInfo(x).Length==0),"zero-byte file acknowledged");
            string received=p.ReceivedB.First(x=>x.EndsWith("中文文件.bin"));
            Check(File.ReadAllBytes(received).SequenceEqual(data),"multi-chunk SHA256 roundtrip");
            Check(received.Contains(Path.Combine("source","nested")),"folder hierarchy preserved");
            Check(received.StartsWith(Path.Combine(p.B.ReceiveDirectory,"source")+Path.DirectorySeparatorChar),"directory drop uses its original top-level folder without a batch folder");
            Check(detailedSent==2 && detailedReceived==2,"detailed progress includes per-file final completion on both sides");
            await p.A.SendPathsAsync(new[]{source});
            Check(p.ReceivedB.Count==4 && p.ReceivedB.Distinct().Count()==4,"subsequent batch does not overwrite files");
            Check(p.ReceivedB.Any(x=>x.StartsWith(Path.Combine(p.B.ReceiveDirectory,"source (2)")+Path.DirectorySeparatorChar)),"repeated directory drop gets a unique original-name folder");
            Check(Directory.GetFiles(p.B.ReceiveDirectory,"*.part",SearchOption.AllDirectories).Length==0,"completed transfers remove partial files");
            Check(!Directory.Exists(Path.Combine(p.B.ReceiveDirectory,".portal-partials")),"empty temporary directory removed after transfer");
        }
        using(Pair p=new Pair("tamper"))
        {
            p.CorruptFinish=true; bool failed=false;
            try { await p.A.SendPathsAsync(new[]{Path.Combine(nested,"中文文件.bin")}); } catch(IOException) { failed=true; }
            Check(failed && p.ReceivedB.Count==0,"tampered digest fails and no final file is delivered");
            Check(Directory.GetFiles(p.B.ReceiveDirectory,"*.part",SearchOption.AllDirectories).Length==0,"tampered transfer removes partial data");
        }
        List<byte[]> responses=new List<byte[]>();
        using(FileBridge b=new FileBridge(delegate(byte[] bytes){responses.Add(bytes); return Task.FromResult(0);},Dir("malformed")))
        {
            string[] bad={"../outside.txt","..\\outside.txt","C:\\outside.txt","/absolute","file.txt:secret","NUL.txt","COM1","dir\\..\\escape","trailing. ","good\\\\bad",".portal-partials\\attack.part"};
            foreach(string path in bad) { int before=responses.Count; await b.ReceiveAsync(Offer(Guid.NewGuid(),Guid.NewGuid(),path,0,1)); Check(responses.Count==before+1 && responses.Last()[0]==0x11 && responses.Last()[17]==0,"reject unsafe path: "+path); }
            await b.ReceiveAsync(Offer(Guid.NewGuid(),Guid.NewGuid(),"large.bin",FileBridge.MaximumFileBytes+1,1)); Check(responses.Last()[17]==0,"reject oversized file");
            await b.ReceiveAsync(Offer(Guid.NewGuid(),Guid.NewGuid(),"many.bin",0,FileBridge.MaximumBatchFiles+1)); Check(responses.Last()[17]==0,"reject excessive batch count");
            Guid id=Guid.NewGuid(); await b.ReceiveAsync(Offer(id,Guid.NewGuid(),"partial.bin",100,1)); await b.ReceiveAsync(Chunk(id,0,new byte[50])); b.CancelAll(); await Task.Delay(100);
            Check(Directory.GetFiles(b.ReceiveDirectory,"*.part",SearchOption.AllDirectories).Length==0,"CancelAll cleans up incomplete files");
            b.AcceptFiles=false; await b.ReceiveAsync(Offer(Guid.NewGuid(),Guid.NewGuid(),"paused.bin",0,1)); Check(responses.Last()[17]==0,"paused receiver rejects offers"); b.AcceptFiles=true;
            id=Guid.NewGuid(); await b.ReceiveAsync(Offer(id,Guid.NewGuid(),"seq.bin",1,1)); await b.ReceiveAsync(Chunk(id,9,new byte[1])); Check(responses.Last()[0]==0x15,"out-of-order chunk rejected");
            Guid batch=Guid.NewGuid(); Guid one=Guid.NewGuid(),two=Guid.NewGuid();
            await b.ReceiveAsync(Offer(one,batch,"same.txt",0,2)); await b.ReceiveAsync(Finish(one,new byte[0]));
            await b.ReceiveAsync(Offer(two,batch,"same.txt",0,2)); await b.ReceiveAsync(Finish(two,new byte[0]));
            Check(Directory.GetFiles(b.ReceiveDirectory,"same*.txt",SearchOption.AllDirectories).Length==2,"duplicate paths within a batch get unique filenames");
            for(int i=0;i<40;i++){Guid transfer=Guid.NewGuid(); await b.ReceiveAsync(Offer(transfer,Guid.NewGuid(),"small.txt",0,1)); await b.ReceiveAsync(Finish(transfer,new byte[0]));}
            Check(Directory.GetFiles(b.ReceiveDirectory,"small*.txt",SearchOption.AllDirectories).Length==40,"completed batches release the bounded active-batch slots");
            await b.ReceiveAsync(new byte[]{0x10}); Check(true,"truncated packet handled without process failure");
        }
        using(Pair p=new Pair("offline"))
        { p.A.PeerReady=delegate{return false;}; bool rejected=false; try{await p.A.SendPathsAsync(new[]{reverse});}catch(IOException){rejected=true;} Check(rejected,"offline peer fails before file upload"); }
        Console.WriteLine("ALL PASS ("+assertions+" assertions)");
    }
    static int Main(string[] args)
    {
        root=Path.GetFullPath(Path.Combine("work","portal-file-tests","runs",Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        try { Run().GetAwaiter().GetResult(); return 0; } catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
