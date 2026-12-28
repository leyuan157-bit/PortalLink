using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Portal;

// C# 5 / .NET Framework 4.8. Anonymous, transient IPv4 loopback sockets only.
// No application bootstrap, stored profiles, system input or clipboard access.
internal static class PairingTests
{
    private static int checks;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        ++checks;
    }

    private sealed class Pair : IDisposable
    {
        internal readonly Socket A, B;

        internal Pair()
        {
            using (Socket listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                listener.ExclusiveAddressUse = true;
                listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                listener.Listen(1);
                A = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    A.Connect(listener.LocalEndPoint);
                    B = listener.Accept();
                    A.NoDelay = B.NoDelay = true;
                    Check(A.LocalEndPoint.Equals(B.RemoteEndPoint) && B.LocalEndPoint.Equals(A.RemoteEndPoint),
                        "Loopback endpoints must match");
                }
                catch { Dispose(); throw; }
            }
        }

        public void Dispose()
        {
            if (A != null) A.Dispose();
            if (B != null) B.Dispose();
        }
    }

    private sealed class Choice
    {
        internal readonly bool Accepted;
        internal int Visits;
        internal string Digits;

        internal Choice(bool accepted) { Accepted = accepted; }

        internal async Task<bool> Ask(string digits)
        {
            Interlocked.Increment(ref Visits);
            Digits = digits;
            await Task.Delay(18).ConfigureAwait(false);
            return Accepted;
        }
    }

    private sealed class Outcome
    {
        internal string Key;
        internal bool Failed;
    }

    private static Task<Outcome> Start(Socket socket, bool left, Choice choice, CancellationToken token, bool vertical=false)
    {
        // Start both roles independently even if a handshake performs synchronous setup.
        return Task.Run(async delegate
        {
            try
            {
                string result = await LinkPair.ExchangeAsync(socket, left, choice.Ask, token, vertical).ConfigureAwait(false);
                return new Outcome { Key = result };
            }
            catch (Exception) { return new Outcome { Failed = true }; }
        });
    }

    private static async Task<T> Bounded<T>(Task<T> task, int timeoutMs, string label)
    {
        if (await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false) != task)
            throw new TimeoutException(label);
        return await task.ConfigureAwait(false);
    }

    private static bool EightDigits(string value)
    {
        if (value == null || value.Length != 8) return false;
        foreach (char c in value) if (c < '0' || c > '9') return false;
        return true;
    }

    private static async Task<string> Exchange(bool firstLeft, bool secondLeft, bool firstYes, bool secondYes, bool verticalA=false, bool verticalB=false)
    {
        using (Pair p = new Pair())
        using (CancellationTokenSource deadline = new CancellationTokenSource(8000))
        {
            Choice a = new Choice(firstYes), b = new Choice(secondYes);
            Task<Outcome> one = Start(p.A, firstLeft, a, deadline.Token, verticalA);
            Task<Outcome> two = Start(p.B, secondLeft, b, deadline.Token, verticalB);
            Outcome[] outcomes = await Bounded(Task.WhenAll(one, two), 11000, "Pairing did not finish");
            bool sameSide = firstLeft == secondLeft || verticalA!=verticalB;
            if(sameSide)Check(a.Visits==0 && b.Visits==0 && !deadline.IsCancellationRequested,"Incompatible positions must fail before confirmation");
            if (sameSide || !firstYes || !secondYes)
            {
                Check(outcomes[0].Failed && outcomes[1].Failed, "Rejected exchange must fail on both sides");
                if (!sameSide)
                {
                    Check((!firstYes && a.Visits > 0) || (!secondYes && b.Visits > 0),
                        "A user's refusal must actually be exercised");
                    Check(!deadline.IsCancellationRequested, "Refusal must propagate before the deadline");
                }
                return null;
            }
            Check(!outcomes[0].Failed && !outcomes[1].Failed, "Two correct approvals must complete");
            Check(!deadline.IsCancellationRequested, "Successful exchange must finish before the deadline");
            Check(a.Visits == 1 && b.Visits == 1, "Each party must confirm once");
            Check(EightDigits(a.Digits) && a.Digits == b.Digits, "Both displays must show the same eight digits");
            string key = outcomes[0].Key;
            Check(key != null && key.Length == 46 && key.StartsWith("P1.", StringComparison.Ordinal), "Returned key format");
            Check(key == outcomes[1].Key, "Approved pair must agree on its new key");
            return key;
        }
    }

    private static async Task CancelPending(bool left)
    {
        using (Pair p = new Pair())
        using (CancellationTokenSource stop = new CancellationTokenSource())
        {
            Choice prompt = new Choice(true);
            Task<Outcome> waiting = Start(p.A, left, prompt, stop.Token);
            // B is connected but sends nothing. Cancellation must unblock the pending exchange.
            await Task.Delay(180);
            Check(!waiting.IsCompleted, "Silent peer must leave a pending handshake");
            stop.CancelAfter(60);
            Outcome outcome = await Bounded(waiting, 3500, "Socket read ignored cancellation");
            Check(stop.IsCancellationRequested && outcome.Failed, "Cancelled handshake must throw");
            Check(prompt.Visits == 0, "Silent peer must not trigger a confirmation");
        }
    }

    private static async Task IncompletePeer(bool left, byte[] bytes)
    {
        using (Pair p = new Pair())
        using (CancellationTokenSource deadline = new CancellationTokenSource(4000))
        {
            // Half-close the writer so the other side may still send its own greeting.
            int sent = 0;
            while (sent < bytes.Length)
            {
                int count = p.B.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
                if (count <= 0) throw new InvalidOperationException("Incomplete fixture write");
                sent += count;
            }
            p.B.Shutdown(SocketShutdown.Send);
            Choice prompt = new Choice(true);
            Outcome outcome = await Bounded(Start(p.A, left, prompt, deadline.Token), 5500, "Peer EOF did not finish");
            Check(outcome.Failed && !deadline.IsCancellationRequested, "Invalid or truncated greeting must fail promptly");
            Check(prompt.Visits == 0, "Incomplete greeting must not authorize or ask for trust");
        }
    }

    private static async Task Run()
    {
        HashSet<string> sessions = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 4; ++i)
        {
            string key = await Exchange(i % 2 == 0, i % 2 != 0, true, true);
            Check(sessions.Add(key), "Every fresh pairing must receive its own key");
        }
        sessions.Clear();
        Console.WriteLine("PASS approved pairings, both connection directions and fresh keys");
        await Exchange(true, false, true, true, true, true);
        await Exchange(false, true, true, true, true, true);
        await Exchange(true, false, true, true, true, false);
        await Exchange(false, true, true, true, false, true);
        await Exchange(true, true, true, true, true, true);
        await Exchange(true, false, false, true);
        await Exchange(true, false, true, false);
        await Exchange(true, false, false, false);
        Console.WriteLine("PASS refusal by either or both parties");
        await Exchange(true, true, true, true);
        await Exchange(false, false, true, true);
        Console.WriteLine("PASS same-side and cross-axis selections rejected; top/bottom supported");
        foreach (bool left in new bool[] { true, false })
        {
            await CancelPending(left);
            await IncompletePeer(left, new byte[0]);
            await IncompletePeer(left, new byte[] { 0x01, 0x02 });
            await IncompletePeer(left, new byte[256]);
        }
        Console.WriteLine("PASS cancellation, EOF, truncation and invalid greeting for both roles");
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            Run().GetAwaiter().GetResult();
            Console.WriteLine("TOTAL PASS " + checks + " pairing checks on loopback only.");
            return 0;
        }
        catch (Exception ex)
        {
            // Do not print keys, comparison values or raw protocol errors.
            Console.Error.WriteLine("FAIL after " + checks + " checks: " + ex.GetType().Name + " " + ex.Message);
            return 1;
        }
    }
}
