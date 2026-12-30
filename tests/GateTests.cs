using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;

// Run tests\online.cmd. Everything happens on 127.0.0.1, nothing in Windows is changed.
static class GateTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static string Refusal(Action work) { try { work(); return null; } catch (Refused e) { return e.Message; } }

    static void Ids()
    {
        var r = new Random(1); for (int i = 0; i < 20000; i++) { var b = new byte[4]; r.NextBytes(b); var a = new IPAddress(b); if (!a.Equals(SeatId.Address(SeatId.Of(a)))) throw new Exception("FAILED: id of " + a); }
        var id = SeatId.Of(IPAddress.Parse("192.168.1.34")); Is(id.Length == 14, "20000 addresses survive the ID, for example 192.168.1.34 = " + id); Is(SeatId.Address(id.Replace(" ", "")).ToString() == "192.168.1.34", "ID without spaces");
        int caught = 0, all = 0; var digits = id.Replace(" ", ""); for (int i = 0; i < 11; i++) for (char c = '0'; c <= '9'; c++) if (c != digits[i]) { all++; if (SeatId.Address(digits.Substring(0, i) + c + digits.Substring(i + 1)) == null) caught++; }
        Is(caught == all, "every wrong digit is noticed (" + all + ")"); Is(SeatId.Address("") == null && SeatId.Address(null) == null && SeatId.Address("99999999999") == null && SeatId.Address("192.168.1.34") == null, "nonsense is not an ID");
    }

    static void Passwords()
    {
        var some = Enumerable.Range(0, 2000).Select(_ => Handshake.NewPassword()).ToList(); Is(some.Distinct().Count() == 2000 && some.All(p => p.Length == 14), "passwords look like " + some[0]);
        var salt = new byte[32]; Is(Handshake.Same(Handshake.Key("ab2d-EF GH", salt), Handshake.Key("AB2DEFGH", salt)), "case, dashes and spaces do not matter");
    }

    // Stands between the friend and the host with a certificate of its own and passes everything on.
    static void Middle(int port, int host, System.Security.Cryptography.X509Certificates.X509Certificate2 paper)
    {
        var l = new TcpListener(IPAddress.Loopback, port); l.Start();
        new Thread(() =>
        {
            try
            {
                using (var a = l.AcceptTcpClient()) using (var b = new TcpClient("127.0.0.1", host)) using (var left = new SslStream(a.GetStream())) using (var right = new SslStream(b.GetStream(), false, (s, c, ch, e) => true))
                {
                    left.AuthenticateAsServer(paper, false, SslProtocols.Tls12, false); right.AuthenticateAsClient("x", null, SslProtocols.Tls12, false);
                    right.Write(Handshake.Take(left, 32)); left.Write(Handshake.Take(right, 64)); right.Write(Handshake.Take(left, 32)); Handshake.Say(left, Handshake.Hear(right));
                }
            }
            catch (Exception) { }
            l.Stop();
        }) { IsBackground = true }.Start();
    }

    static void Door()
    {
        const int Port = 47911; var said = new List<string>(); var moves = new List<string>(); var pins = new List<string>(); var password = Handshake.NewPassword();
        Func<SeatGate> open = () => new SeatGate(Port, password, () => "{\"port\":1}", (who, pin, name) => { pins.Add(who + "|" + pin + "|" + name); return pin == "1234"; }, (who, came) => { lock (moves) moves.Add((came ? "+" : "-") + who); }, t => { lock (said) said.Add(t); });
        using (var gate = open())
        {
            using (var c = new Caller(IPAddress.Loopback, Port, password.ToLowerInvariant().Replace("-", "")))
            {
                Is(c.Welcome == "{\"port\":1}", "the right password opens the door"); Is(gate.Guest.Equals(IPAddress.Loopback) && moves.SequenceEqual(new[] { "+127.0.0.1" }), "the guest is known");
                Is(c.Ask(".") == ".", "the line is alive"); Is(c.Ask("pair 1234 My PC") == "paired" && c.Ask("pair 9999 My PC") == "unpaired" && pins[0] == "127.0.0.1|1234|My PC", "the PIN is passed on");
                using (var again = new Caller(IPAddress.Loopback, Port, password)) { Is(again.Ask(".") == ".", "the same friend may come again"); Thread.Sleep(300); Is(gate.Guest != null && moves.Last() == "+127.0.0.1", "and the dropped line does not close the door behind them"); }
            }
            for (int i = 0; i < 50 && gate.Guest != null; i++) Thread.Sleep(50); Is(gate.Guest == null && moves.Last() == "-127.0.0.1", "the guest has left, the door is closed behind them");
            using (var c = new Caller(IPAddress.Loopback, Port, password)) { gate.Kick(); string left = "x"; try { left = c.Ask("."); } catch (IOException) { left = null; } catch (ObjectDisposedException) { left = null; } Is(left == null, "kicked out"); }

            using (var foreign = (System.Security.Cryptography.X509Certificates.X509Certificate2)typeof(SeatGate).GetMethod("Paper", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null))
            { Middle(47912, Port, foreign); Is(Refusal(() => new Caller(IPAddress.Loopback, 47912, password)) == "Неверный пароль.", "somebody in the middle gets nothing, even when the password is right"); }

            for (int i = 0; i < SeatGate.Tries; i++) Refusal(() => new Caller(IPAddress.Loopback, Port, "AAAA-BBBB-CCCC").Dispose());
            Is(said.Count(s => s.StartsWith("wrong password")) == SeatGate.Tries, "wrong passwords are refused"); Is(Refusal(() => new Caller(IPAddress.Loopback, Port, password).Dispose()) != null, "after " + SeatGate.Tries + " of them the door stays shut, even for the right one");
        }
        using (var gate = open())
        {
            for (int i = 0; i < 30; i++) using (var c = new TcpClient("127.0.0.1", Port)) { var junk = Handshake.Random(300); c.GetStream().Write(junk, 0, junk.Length); }
            Thread.Sleep(500); using (var c = new Caller(IPAddress.Loopback, Port, password)) Is(c.Ask(".") == ".", "garbage does not break the door");
            // Holds the door busy with a byte now and then. Each byte used to buy another ten seconds.
            SeatGate.Hurry = 1500; var slow = Enumerable.Range(0, 3).Select(_ => new TcpClient("127.0.0.1", Port)).ToList(); var clock = System.Diagnostics.Stopwatch.StartNew(); var feeder = new Thread(() => { for (int i = 0; i < 20; i++) { foreach (var s in slow) try { s.GetStream().WriteByte(22); } catch (Exception) { } Thread.Sleep(200); } }) { IsBackground = true }; feeder.Start(); Thread.Sleep(300);
            Is(Refusal(() => new Caller(IPAddress.Loopback, Port, password).Dispose()) != null, "three at a time from one address, not more"); Thread.Sleep(1800); using (var c = new Caller(IPAddress.Loopback, Port, password)) Is(c.Ask(".") == ".", "those who dawdle are shown out after " + SeatGate.Hurry + " ms and the door is free again"); slow.ForEach(s => s.Close()); SeatGate.Hurry = 10000;
        }
    }

    public static void Run() { Ids(); Passwords(); Door(); }
}
