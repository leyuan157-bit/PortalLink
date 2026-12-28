using System;
using System.Collections.Generic;
using Portal;

// Pure wire/action tests. Never calls the native lock API or opens a connection.
internal static class PairedLockTests {
    static int checks;
    static void Check(bool value,string name) { if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name); }
    static int Main() {
        try {
            int locks=0;bool ready=true;var sent=new List<byte[]>();
            var pair=new PairedLock(delegate{return ready;},delegate(byte[] b){sent.Add(b);},delegate{locks++;});
            pair.LocalShortcut();
            Check(locks==1&&sent.Count==1,"local shortcut locks locally and sends one request");
            Check(sent[0].Length==3&&sent[0][0]==0x23&&sent[0][1]==1&&sent[0][2]==1,"only versioned fixed lock action is sent");
            Check(pair.Receive(sent[0])&&locks==2&&sent.Count==1,"received lock executes without echoing to peer");
            byte[][] invalid={null,new byte[0],new byte[]{0x23},new byte[]{0x23,1},new byte[]{0x23,1,1,0},new byte[]{0x20,1,1},new byte[]{0x23,2,1},new byte[]{0x23,1,0},new byte[]{0x23,1,2}};
            foreach(byte[] b in invalid)Check(!pair.Receive(b)&&locks==2&&sent.Count==1,"malformed or unsupported action does not lock");
            ready=false;
            Check(!pair.Receive(sent[0])&&locks==2,"disabled or disconnected state rejects remote lock");
            pair.LocalShortcut();
            Check(locks==3&&sent.Count==1,"disconnected shortcut still locks local computer");
            var failedSend=new PairedLock(delegate{return true;},delegate{throw new InvalidOperationException();},delegate{locks++;});
            failedSend.LocalShortcut();Check(locks==4,"send failure cannot swallow local lock");
            var failedState=new PairedLock(delegate{throw new InvalidOperationException();},delegate{sent.Add(null);},delegate{locks++;});
            failedState.LocalShortcut();Check(locks==5&&sent.Count==1,"state failure cannot swallow local lock");
            sent.Clear();ready=true;int now=1000;
            pair=new PairedLock(delegate{return ready;},delegate(byte[] b){sent.Add(b);},delegate{locks++;},delegate{return now;});
            pair.SessionChanged(true);
            Check(sent.Count==1,"OS-first lock notification sends when shortcut hook was skipped");
            pair.SessionChanged(true);Check(sent.Count==1,"duplicate system lock notification is ignored");
            pair.LocalShortcut();Check(sent.Count==1,"OS-first lock followed by delayed shortcut sends only once");
            pair.SessionChanged(false);pair.LocalShortcut();pair.SessionChanged(true);
            Check(sent.Count==2,"shortcut followed by OS lock sends only one request");
            pair.SessionChanged(false);pair.Receive(new byte[]{0x23,1,1});pair.SessionChanged(true);
            Check(sent.Count==2,"remote-triggered OS lock never echoes back");
            pair.LocalShortcut();Check(sent.Count==2,"already locked session never forwards a stale shortcut");
            pair.SessionChanged(false);pair.Receive(new byte[]{0x23,1,1});now+=10001;pair.SessionChanged(true);
            Check(sent.Count==3,"failed stale remote lock does not suppress a later independent lock");
            pair.InitializeSession(true);pair.SessionChanged(true);Check(sent.Count==3,"reconnect while locked does not initiate another lock");
            pair.SessionChanged(false);ready=false;pair.SessionChanged(true);Check(sent.Count==3,"disabled system lock does not propagate");
            Console.WriteLine("TOTAL PASS "+checks+"; fake lock actions only.");return 0;
        }catch(Exception e){Console.Error.WriteLine("FAIL "+e.Message);return 1;}
    }
}
