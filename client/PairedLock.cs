using System;

namespace Portal {
    // Only this fixed lock action is accepted, over the existing authenticated
    // channel. Receiving it never broadcasts it again; there is no unlock action.
    internal sealed class PairedLock {
        readonly Func<bool> canSync;
        readonly Action<byte[]> send;
        readonly Action lockLocal;
        readonly Func<int> clock;
        bool sessionLocked, suppressNextLock;
        int suppressionStarted;
        internal PairedLock(Func<bool> canSync,Action<byte[]> send,Action lockLocal) {
            if(canSync==null||send==null||lockLocal==null)throw new ArgumentNullException();
            this.canSync=canSync;this.send=send;this.lockLocal=lockLocal;clock=delegate{return Environment.TickCount;};
        }
        internal PairedLock(Func<bool> canSync,Action<byte[]> send,Action lockLocal,Func<int> clock) {
            if(canSync==null||send==null||lockLocal==null)throw new ArgumentNullException();
            if(clock==null)throw new ArgumentNullException("clock");
            this.canSync=canSync;this.send=send;this.lockLocal=lockLocal;this.clock=clock;
        }
        internal void LocalShortcut() {
            // An OS-first SessionLock may have overtaken the queued hook callback.
            // A locked session has already propagated this cycle; never relock a
            // peer because that old callback arrived late.
            if(sessionLocked)return;
            bool pending=suppressNextLock&&unchecked(clock()-suppressionStarted)>=0&&unchecked(clock()-suppressionStarted)<10000;
            SuppressNextLock();
            try { if(!pending)SendLock(); }
            finally { lockLocal(); }
        }
        // Win+L is reserved by Windows: the OS may lock before the keyboard hook
        // observes L. Session notifications therefore provide a second path.
        // Remote-triggered and already-forwarded locks are not echoed.
        internal void SessionChanged(bool locked) {
            if(!locked) { sessionLocked=false;suppressNextLock=false;return; }
            if(sessionLocked)return;
            sessionLocked=true;
            bool suppressed=suppressNextLock&&unchecked(clock()-suppressionStarted)>=0&&unchecked(clock()-suppressionStarted)<10000;
            suppressNextLock=false;
            if(!suppressed)SendLock();
        }
        internal void InitializeSession(bool locked) { sessionLocked=locked;suppressNextLock=false; }
        void SuppressNextLock() { if(!sessionLocked){suppressNextLock=true;suppressionStarted=clock();} }
        void SendLock() {
            try { if(canSync())send(new byte[]{0x23,1,1}); }
            catch { /* A disconnected peer must never swallow the local Win+L. */ }
        }
        internal bool Receive(byte[] packet) {
            if(packet==null||packet.Length!=3||packet[0]!=0x23||packet[1]!=1||packet[2]!=1||!canSync())return false;
            SuppressNextLock();
            lockLocal();return true;
        }
    }
}
