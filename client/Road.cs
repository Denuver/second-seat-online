using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;

// A second copy of this program with one small job: it carries sealed packets between the first one and the host. Mullvad lets a program past the tunnel
// by its file, so only this file goes past it. It cannot read what it carries, and the program with the ID and the password stays inside the VPN.
static class Relay
{
    // relay <port of the first program> <STUN servers by address>
    public static void Run(string[] a)
    {
        var main = new IPEndPoint(IPAddress.Loopback, int.Parse(a[1])); Line.StayAwake(); try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; } catch (System.ComponentModel.Win32Exception) { /* Linux gives that only to the administrator */ } var outer = Line.Outer(0); var inner = Line.Open(IPAddress.Loopback, 0);
        var seen = Stun.Ask(outer, a.Skip(2), 1500); Console.Out.WriteLine("at " + (seen == null ? "none" : seen.ToString()) + " " + ((IPEndPoint)inner.LocalEndPoint).Port); Console.Out.Flush(); IPEndPoint to = null; var line = Console.In.ReadLine(); if (line == null || !line.StartsWith("to ") || (to = Road.Place(line.Substring(3))) == null) return;
        Carry(inner, f => f.Equals(main), outer, to); Carry(outer, f => f.Address.Equals(to.Address), inner, main); while (Console.In.ReadLine() != null) { } // the first program has gone
    }

    static void Carry(Socket from, Func<IPEndPoint, bool> known, Socket by, IPEndPoint to)
    {
        new Thread(() => { var b = new byte[2048]; while (true) { EndPoint who = new IPEndPoint(IPAddress.Any, 0); try { int n = from.ReceiveFrom(b, ref who); if (known((IPEndPoint)who)) by.SendTo(b, 0, n, SocketFlags.None, to); } catch (SocketException) { } catch (ObjectDisposedException) { return; } } }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }
}

// The VPN on the friend's PC. Everything goes through its own command line program, and only what the friend has agreed to.
static class Mullvad
{
#if NETCOREAPP
    public static string Cli = "/usr/bin/mullvad";
#else
    public static string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Mullvad VPN\resources\mullvad.exe");
#endif
    public static bool Here { get { return File.Exists(Cli); } }
#if NETCOREAPP
    // On Linux Mullvad has a program of its own that starts others past the tunnel, so nothing has to be written into its settings.
    public const string Starter = "/usr/bin/mullvad-exclude"; public static string Words { get { return "\"" + Environment.ProcessPath + "\" "; } }
#else
    public const string Words = "";
#endif

    static string Say(string arguments, out int code)
    {
        using (var p = Process.Start(new ProcessStartInfo(Cli, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })) { var text = p.StandardOutput.ReadToEndAsync(); var bad = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(8000)) { p.Kill(); code = -1; return ""; } code = p.ExitCode; return text.Result + bad.Result; }
    }

    public static bool Connected { get { int code; return Here && Say("status", out code).TrimStart().StartsWith("Connected", StringComparison.OrdinalIgnoreCase); } }

    public static bool Read(string answer, out bool on, out List<string> apps)
    {
        on = Regex.IsMatch(answer, @"state:\s*on\b", RegexOptions.IgnoreCase); apps = answer.Split('\n').Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"\A[A-Za-z]:\\")).ToList(); return on || Regex.IsMatch(answer, @"state:\s*off\b", RegexOptions.IgnoreCase);
    }

    // null: this one program now goes past the tunnel. Otherwise why not
    public static string Exclude(string file)
    {
        int code; bool on; List<string> apps; if (!Read(Say("split-tunnel get", out code), out on, out apps)) return "Mullvad не ответил, какие программы идут мимо него."; var ours = apps.Any(a => a.Equals(file, StringComparison.OrdinalIgnoreCase)); if (on && ours) return null; var others = apps.Where(a => !a.Equals(file, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!on && others.Count > 0) return "В Mullvad записаны программы для обхода VPN, но сам обход выключен. Если включить его ради игры, мимо VPN пойдут и они: " + string.Join(", ", others.Select(Path.GetFileName)) + ". Включите «Раздельное туннелирование» в Mullvad сами или очистите этот список.";
        if (!ours) { var said = Say("split-tunnel app add \"" + file + "\"", out code); if (code != 0) return "Mullvad не принял программу: " + said.Trim(); } if (!on) { var said = Say("split-tunnel set on", out code); if (code != 0) return "Mullvad не включил обход: " + said.Trim(); } return null;
    }

    public static void Include(string file) { int code; bool on; List<string> apps; if (!Here || !Read(Say("split-tunnel get", out code), out on, out apps) || !apps.Any(a => a.Equals(file, StringComparison.OrdinalIgnoreCase))) return; Say("split-tunnel app remove \"" + file + "\"", out code); if (on && apps.Count == 1) Say("split-tunnel set off", out code); }
}

// What was found out last time about the way to this host: the internet does not change from one evening to the next as a rule.
class Memo
{
    public string Seal = "", Way = ""; public int Through, Ping; public DateTime When;
    public static Memo Load(string file, string seal) { try { var l = File.ReadAllLines(file); long t; var m = new Memo { Seal = l[0], Way = l[1], Through = int.Parse(l[2]), Ping = int.Parse(l[3]) }; if (long.TryParse(l[4], out t)) m.When = new DateTime(t, DateTimeKind.Utc); return m.Seal == seal && m.Through > 0 ? m : null; } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (FormatException) { } catch (OverflowException) { } catch (IndexOutOfRangeException) { } catch (ArgumentException) { } return null; }
    public void Save(string file) { try { File.WriteAllLines(file, new[] { Seal, Way, Through.ToString(), Ping.ToString(), When.Ticks.ToString() }); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    // The same way, about as long as then, and not too long ago: no need to measure again.
    public bool Holds(string way, double ping) { var age = DateTime.UtcNow - When; return Way == way && age > TimeSpan.Zero && age < TimeSpan.FromHours(12) && ping <= Ping * 1.4 + 10; }
}

// The friend's end of the line: finds the ways to the host, takes the best and makes the host's Sunshine appear on this PC for Moonlight.
class Road : IDisposable
{
    public Line Line; public int Through; Process relay; readonly List<TcpListener> doors = new List<TcpListener>(); volatile bool over;

    public static IPEndPoint Place(string text) { var m = Regex.Match(text ?? "", @"\A(\d{1,3}(?:\.\d{1,3}){3}):(\d{1,5})\z"); IPAddress a; int port; return m.Success && IPAddress.TryParse(m.Groups[1].Value, out a) && int.TryParse(m.Groups[2].Value, out port) && port > 0 && port < 65536 ? new IPEndPoint(a, port) : null; }

    // ask: a question to the host over the line that is already there. direct: the file that goes past the VPN, or null. null: there is no way but the old one
    public static Road Find(IPAddress host, Welcome h, Func<string, string> ask, string direct, bool vpn, Action<string> note, string memory = null)
    {
        var road = new Road(); Socket outer = null, side = null; try
        {
            outer = Line.Outer(0); var servers = Stun.Servers; var mine = new List<IPEndPoint>(); Func<IPEndPoint> past = () => null; if (direct != null) side = Line.Open(IPAddress.Loopback, 0);
            // Outside the tunnel names are not looked up reliably, so the second program gets addresses.
            IPEndPoint door = null, there = null; Thread second = null; if (direct != null) { second = new Thread(() => { try { var known = servers.AsParallel().Select(s => { try { var two = s.Split(':'); var a = Dns.GetHostAddresses(two[0]).FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetwork); return a == null ? null : a + ":" + two[1]; } catch (SocketException) { return null; } }).Where(s => s != null).ToList(); road.relay = Process.Start(new ProcessStartInfo(direct, Mullvad.Words + "relay " + ((IPEndPoint)side.LocalEndPoint).Port + " " + string.Join(" ", known)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true }); var said = road.relay.StandardOutput.ReadLineAsync(); if (!said.Wait(6000) || said.Result == null) return; var m = Regex.Match(said.Result, @"\Aat (\S+) (\d+)\z"); if (!m.Success) return; there = Place(m.Groups[1].Value); door = new IPEndPoint(IPAddress.Loopback, int.Parse(m.Groups[2].Value)); } catch (System.ComponentModel.Win32Exception e) { note("past the VPN: " + e.Message); } catch (AggregateException e) { note("past the VPN: " + e.InnerException.Message); } }); second.Start(); }
            var seen = Stun.Ask(outer, servers, 1500); if (seen != null) mine.Add(seen); if (second != null) second.Join(8000); if (there != null) mine.Add(there); note("seen from outside " + mine.Count + " times"); var answer = ask("line " + string.Join(",", mine)); var a1 = Regex.Match(answer ?? "", @"\Aline ([A-Za-z0-9+/=]{44}) (\d{1,5}) (\S+)\z"); if (!a1.Success) { note("the host has no line: " + answer); road.Dispose(); outer.Dispose(); if (side != null) side.Dispose(); return null; }
            var secret = Convert.FromBase64String(a1.Groups[1].Value); var port = int.Parse(a1.Groups[2].Value); var outside = Place(a1.Groups[3].Value); road.Line = new Line(false, secret, outer, h.Port, note); outer = null; road.Line.Add("через общую сеть", null, new IPEndPoint(host, port)); if (outside != null) road.Line.Add(vpn ? "напрямую через VPN" : "напрямую", null, outside);
            if (door != null && outside != null) { road.relay.StandardInput.WriteLine("to " + outside); road.relay.StandardInput.Flush(); road.Line.Add("напрямую, мимо VPN", side, door); side = null; } else if (side != null) { side.Dispose(); side = null; }
            var last = memory == null ? null : Memo.Load(memory, h.Seal); if (!road.Line.Choose(1600, last == null ? null : last.Way)) { road.Dispose(); return null; } double middle, slow, lost; road.Line.Best.Known(out middle, out slow, out lost); if (last != null && last.Holds(road.Line.Best.Name, middle)) { road.Through = last.Through; note("as last time: " + last.Through + " kbit/s"); } else { road.Through = road.Line.Measure(h.Kbps); if (memory != null) new Memo { Seal = h.Seal, Way = road.Line.Best.Name, Through = road.Through, Ping = (int)middle, When = DateTime.UtcNow }.Save(memory); } foreach (var p in new[] { h.Port - 5, h.Port, h.Port + 21 }) road.Open(host, p); return road;
        }
        catch (Exception e) { if (!(e is SocketException || e is IOException || e is FormatException || e is ObjectDisposedException || e is System.Security.Cryptography.CryptographicException)) throw; note("no line: " + e.Message); road.Dispose(); if (outer != null) outer.Dispose(); if (side != null) side.Dispose(); return null; }
    }

    // Pairing and the start of the game are ordinary connections; a few milliseconds do not matter there, so they go the old way.
    void Open(IPAddress host, int port)
    {
        var l = new TcpListener(IPAddress.Loopback, port); l.Server.ExclusiveAddressUse = true; l.Start(); doors.Add(l); new Thread(() =>
        {
            while (!over) { TcpClient near; try { near = l.AcceptTcpClient(); } catch (SocketException) { if (over) return; continue; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; }
                new Thread(() => { using (near) using (var far = new TcpClient()) try { far.Connect(host, port); near.NoDelay = far.NoDelay = true; var back = new Thread(() => Copy(far, near)) { IsBackground = true }; back.Start(); Copy(near, far); back.Join(); } catch (SocketException) { } catch (ObjectDisposedException) { } }) { IsBackground = true }.Start(); }
        }) { IsBackground = true }.Start();
    }

    static void Copy(TcpClient from, TcpClient to) { try { from.GetStream().CopyTo(to.GetStream()); } catch (IOException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } try { to.Client.Shutdown(SocketShutdown.Send); } catch (SocketException) { } catch (ObjectDisposedException) { } catch (NullReferenceException) { } }

    public void Dispose() { over = true; foreach (var d in doors) d.Stop(); if (Line != null) Line.Dispose(); if (relay != null) { try { relay.StandardInput.Close(); if (!relay.WaitForExit(500)) relay.Kill(); } catch (InvalidOperationException) { } catch (IOException) { } catch (System.ComponentModel.Win32Exception) { } relay.Dispose(); relay = null; } }
}
