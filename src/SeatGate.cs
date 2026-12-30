using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

// The door for the friend: checks the password, lets one guest in and holds the line while they play.
// The ports of the video stream are opened only for the address that has passed here, and closed when the line drops.
class SeatGate : IDisposable
{
    public const int Tries = 5; static readonly TimeSpan Pause = TimeSpan.FromMinutes(5), Silence = TimeSpan.FromSeconds(45); public static int Hurry = 10000; const int Room = 32, Each = 3;
    class Knocks { public int Bad; public DateTime Until; }

    readonly TcpListener door; readonly X509Certificate2 paper; readonly byte[] salt = Handshake.Random(Handshake.Size), key; readonly Func<string> welcome; readonly Func<IPAddress, string, string, bool> pair; readonly Func<IPAddress, string, string> other; public Func<byte[][]> Program; public Action<string> Speaks;
    readonly Action<IPAddress, bool> passed; readonly Action<string> note; readonly Dictionary<IPAddress, Knocks> knocks = new Dictionary<IPAddress, Knocks>(); readonly Dictionary<IPAddress, int> waiting = new Dictionary<IPAddress, int>(); int inside;
    TcpClient guest; volatile bool over;

    // other(address, words): anything else the guest says, for example about the line; its answer goes back, null is just a nod.
    // welcome: what the friend's program needs to know. pair(address, pin, name). passed(address, came or left).
    public SeatGate(int port, string password, Func<string> welcome, Func<IPAddress, string, string, bool> pair, Action<IPAddress, bool> passed, Action<string> note, Func<IPAddress, string, string> other = null)
    {
        this.welcome = welcome; this.pair = pair; this.passed = passed; this.note = note; this.other = other; key = Handshake.Key(password, salt); paper = Paper();
        door = Open(port); new Thread(Listen) { IsBackground = true }.Start();
    }

    // After a change of the password the old lines may hold the port for a moment.
    static TcpListener Open(int port)
    {
        for (int i = 0; ; i++) { var l = new TcpListener(IPAddress.Any, port); l.Server.ExclusiveAddressUse = true; try { l.Start(8); return l; } catch (SocketException) { l.Stop(); if (i == 25) throw; Thread.Sleep(200); } }
    }

    public IPAddress Guest { get { lock (knocks) return guest == null ? null : Of(guest); } }
    public void Kick() { lock (knocks) if (guest != null) guest.Close(); }
    public void Dispose() { over = true; door.Stop(); Kick(); paper.Dispose(); }

    static IPAddress Of(TcpClient c) { try { return ((IPEndPoint)c.Client.RemoteEndPoint).Address; } catch (Exception) { return null; } }

    static X509Certificate2 Paper()
    {
#if NETCOREAPP // only for the tests of the friend's program on Linux
        using (var rsa = RSA.Create(2048))
#else
        using (var rsa = new RSACng(2048))
#endif
        {
            var ask = new CertificateRequest("CN=second-seat", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using (var made = ask.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1))) return new X509Certificate2(made.Export(X509ContentType.Pfx, "x"), "x");
        }
    }

    void Listen()
    {
        while (!over)
        {
            TcpClient c; try { c = door.AcceptTcpClient(); } catch (SocketException) { if (over) return; Thread.Sleep(200); continue; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; }
            var who = Of(c); if (who == null || Tired(who) || !Enter(who)) { c.Close(); continue; }
            new Thread(() => { try { Meet(c, who); } finally { c.Close(); } }) { IsBackground = true }.Start();
        }
    }

    // Those who have not shown the password yet: a few from one address, and not for long. The guest does not take a place here.
    bool Enter(IPAddress who) { lock (waiting) { int n; waiting.TryGetValue(who, out n); if (n >= Each || inside >= Room) return false; waiting[who] = n + 1; inside++; return true; } }
    void Leave(IPAddress who) { lock (waiting) { if (--waiting[who] == 0) waiting.Remove(who); inside--; } }

    bool Tired(IPAddress who) { lock (knocks) { Knocks k; return knocks.TryGetValue(who, out k) && k.Bad >= Tries && DateTime.UtcNow < k.Until; } }

    void Count(IPAddress who, bool good)
    {
        lock (knocks)
        {
            if (good) { knocks.Remove(who); return; }
            Knocks k; if (!knocks.TryGetValue(who, out k)) { if (knocks.Count > 1000) foreach (var old in knocks.Where(x => DateTime.UtcNow >= x.Value.Until).Select(x => x.Key).ToList()) knocks.Remove(old); knocks[who] = k = new Knocks(); }
            if (k.Bad >= Tries && DateTime.UtcNow >= k.Until) k.Bad = 0;
            k.Bad++; k.Until = DateTime.UtcNow + Pause;
        }
    }

    void Meet(TcpClient c, IPAddress who)
    {
        // One clock for the whole greeting: otherwise a byte every nine seconds would hold a place for ever.
        bool mine = false, left = false; var clock = new Timer(_ => c.Close(), null, Hurry, Timeout.Infinite); Action pass = () => { if (left) return; left = true; clock.Dispose(); Leave(who); };
        try
        {
            c.NoDelay = true; c.ReceiveTimeout = c.SendTimeout = 10000;
            using (var line = new SslStream(c.GetStream(), false))
            {
                line.AuthenticateAsServer(paper, false, SslProtocols.Tls12, false);
                var theirs = Handshake.Take(line, Handshake.Size); var ours = Handshake.Random(Handshake.Size); line.Write(salt); line.Write(ours); line.Flush();
                var proof = Handshake.Take(line, Handshake.Size); var raw = paper.RawData;
                if (!Handshake.Same(proof, Handshake.Proof(key, "guest", theirs, ours, raw))) { Count(who, false); note("wrong password from " + who); Handshake.Say(line, "no"); return; }
                Count(who, true); pass();
                lock (knocks) { if (over) return; if (guest != null && !who.Equals(Of(guest))) { Handshake.Say(line, "busy"); return; } var old = guest; guest = c; mine = true; if (old != null) old.Close(); }
                Handshake.Say(line, "yes"); line.Write(Handshake.Proof(key, "host", theirs, ours, raw)); line.Flush();
                passed(who, true); note("guest came from " + who); Handshake.Say(line, welcome());
                c.ReceiveTimeout = (int)Silence.TotalMilliseconds; string said;
                while ((said = Handshake.Hear(line)) != null)
                {
                    if (said.StartsWith(".") || said.StartsWith("line ")) { var back = other == null || said == "." ? null : other(who, said); Handshake.Say(line, back ?? "."); continue; }
                    if (said == "language en" || said == "language ru") { if (Speaks != null) Speaks(said.Substring(9)); Handshake.Say(line, "."); continue; }
                    if (said == "program") { var p = Program == null ? null : Program(); if (p == null) { Handshake.Say(line, "none"); continue; } Handshake.Say(line, "program " + p[0].Length + " " + Convert.ToBase64String(p[1])); line.Write(p[0]); line.Flush(); note("the friend takes the new version"); continue; }
                    var word = said.Split(new[] { ' ' }, 3); if (word[0] == "pair" && word.Length == 3) Handshake.Say(line, pair(who, word[1], word[2]) ? "paired" : "unpaired");
                }
            }
        }
        catch (Exception e) { if (!(e is IOException || e is AuthenticationException || e is ObjectDisposedException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) note("gate: " + e); }
        finally
        {
            pass(); if (mine) { bool last; lock (knocks) { last = guest == c; if (last) guest = null; } if (last) { note("guest left"); try { passed(who, false); } catch (Exception e) { note("gate: " + e.Message); } } }
        }
    }
}
