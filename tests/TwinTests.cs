using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;

// The friend's own copy of a game, in the temp folder, and which ports of the owner's games are left open to them.
static class TwinTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static string Why(Action work) { try { work(); return null; } catch (IOException e) { return e.Message; } catch (OperationCanceledException) { return "stopped"; } }
    static void Cmd(string line) { using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + line) { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(); if (p.ExitCode != 0) throw new Exception(line); } }

    public static void Copies()
    {
        var root = Path.Combine(Item.RealPath(Path.GetTempPath()), "seat-twin-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Func<string, string> at = f => Path.Combine(root, f); Action<string, string> put = (f, t) => { Directory.CreateDirectory(Path.GetDirectoryName(at(f))); File.WriteAllText(at(f), t); }; Func<string, string> get = f => File.Exists(at(f)) ? File.ReadAllText(at(f)) : null; Twin.Lists = at("lists");
        try
        {
            var deep = string.Join("\\", Enumerable.Repeat("a rather long name of a folder in a game", 7)); put(@"game\bin\game.exe", "program"); put(@"game\data\level.pak", new string('x', 3000000)); put(@"game\settings.ini", "sound=1"); put(@"game\readme.txt", "read"); File.SetAttributes(at(@"game\readme.txt"), FileAttributes.ReadOnly); put(@"private\diary.txt", "secret"); Directory.CreateDirectory(at(@"game\empty"));
            Cmd("mklink /J \"" + at(@"game\link") + "\" \"" + at("private") + "\" >nul"); Cmd("mkdir \"\\\\?\\" + at(@"game\" + deep) + "\" 2>nul & exit 0"); string from = at("game"), to = at(@"FriendGames\Game"); Directory.CreateDirectory(at("FriendGames")); put(@"FriendGames\Game.part\left.txt", "from a copy that was cut short");
            var all = Walk.All(from); long came = 0, size = all.Sum(t => t.Size); Is(all.Any(t => t.Path.Length > 240) && all.All(t => !t.Path.StartsWith("link")), "the whole game is seen, also very long paths, but not what a link leads to");
            Twin.Make(from, to, all, n => Interlocked.Add(ref came, n), () => false); Is(get(@"FriendGames\Game\bin\game.exe") == "program" && get(@"FriendGames\Game\data\level.pak").Length == 3000000 && Directory.Exists(at(@"FriendGames\Game\empty")) && came == size, "a copy of the game is made, " + came + " bytes counted");
            Is(Walk.All(to).Select(t => t.Path + t.Size).OrderBy(x => x).SequenceEqual(all.Select(t => t.Path + t.Size).OrderBy(x => x)) && !Directory.Exists(to + ".part"), "it has everything and nothing else"); Is(Why(() => Twin.Make(from, to, all, n => { }, () => false)) != null && get(@"FriendGames\Game\bin\game.exe") == "program" && File.Exists(Twin.List(to)), "an existing copy is not overwritten and stays known");
            int asked = 0; Is(Why(() => Twin.Make(from, at(@"FriendGames\Other"), all, n => { }, () => Interlocked.Increment(ref asked) > 3)) == "stopped" && Directory.GetDirectories(at("FriendGames")).Length == 1 && Directory.GetFiles(Twin.Lists).Length == 1, "a copy that is stopped leaves nothing behind");

            put(@"FriendGames\Game\settings.ini", "sound=0, set by the friend"); put(@"FriendGames\Game\save.dat", "their game"); Is(Twin.Renew(from, to, n => { }, () => false) == 0 && get(@"FriendGames\Game\settings.ini").Contains("friend"), "nothing new in the original: nothing is touched");
            var old = File.GetLastWriteTimeUtc(at(@"game\bin\game.exe")).AddYears(-3); put(@"game\bin\game.exe", "program 2"); File.SetLastWriteTimeUtc(at(@"game\bin\game.exe"), old); put(@"game\new\more.pak", "more"); File.SetAttributes(at(@"game\readme.txt"), FileAttributes.Normal); put(@"game\readme.txt", "read more"); File.Delete(at(@"FriendGames\Game\data\level.pak"));
            Is(Twin.Renew(from, to, n => { }, () => false) == 4 && get(@"FriendGames\Game\bin\game.exe") == "program 2" && get(@"FriendGames\Game\new\more.pak") == "more" && get(@"FriendGames\Game\readme.txt") == "read more" && get(@"FriendGames\Game\data\level.pak") != null, "after an update of the game the copy gets what is new, even with an older date, and what was missing"); Is(get(@"FriendGames\Game\settings.ini").Contains("friend") && get(@"FriendGames\Game\save.dat") == "their game", "the friend's settings and saves stay");

            // The friend puts a link to the owner's things in the place of a folder of the copy.
            File.Delete(at(@"FriendGames\Game\new\more.pak")); Directory.Delete(at(@"FriendGames\Game\new")); Cmd("mklink /J \"" + at(@"FriendGames\Game\new") + "\" \"" + at("private") + "\" >nul"); put(@"game\new\diary.txt", "overwritten"); var why = Why(() => Twin.Renew(from, to, n => { }, () => false)); Is(why != null && why.Contains("ведёт в другое место") && get(@"private\diary.txt") == "secret", "a link in the copy leads nowhere: " + (why ?? ""));
            Twin.Remove(to); Is(!Directory.Exists(to) && get(@"private\diary.txt") == "secret" && Directory.GetFiles(Twin.Lists).Length == 0, "the copy is removed, what the link leads to is not"); Is(Why(() => Twin.Remove(at("private"))) != null && get(@"private\diary.txt") == "secret", "only copies can be removed");

            const long G = 1L << 30; Func<long, long, string> place = (c, d) => Twin.Place(@"C:\Games\One", "One: two?", 20 * G, new Dictionary<string, long> { { @"C:\", c * G }, { @"D:\", d * G }, { @"Q:\", 26 * G } }); Is(place(30, 300) == @"C:\FriendGames\One  two" && place(24, 300) == @"D:\FriendGames\One  two" && place(24, 24) == @"Q:\FriendGames\One  two" && Twin.Place(@"C:\Games\One", "x", 100 * G, new Dictionary<string, long> { { @"C:\", 104 * G } }) == null, "the copy goes to the same disk, or where there is room, or nowhere");
        }
        finally { Cmd("rmdir /s /q \"\\\\?\\" + root + "\""); }
    }

    public static void Together()
    {
        // Which folders of the owner are open to the friend's game.
        var mine = Assembly.GetExecutingAssembly().Location; var root = Path.Combine(Item.RealPath(Path.GetTempPath()), "seat-together-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Process one = null, two = null; Action<string> with = d => { Directory.CreateDirectory(Path.Combine(root, d)); File.Copy(mine, Path.Combine(root, d, "game.exe")); };
        try
        {
            with("mine"); with("copy"); with("steam"); with("lent"); Func<string, string> at = f => Path.Combine(root, f); Func<string, bool, string, Game> g = (d, writes, origin) => new Game { name = d, exe = Path.Combine(root, d, "game.exe"), folder = at(d), writes = writes, origin = origin };
            Func<Game[], string[]> common = a => (string[])typeof(Seat).GetMethod("Common", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { new RemoteConfig { games = a } });
            Is(common(new[] { g("copy", true, at("mine")), g("steam", true, null), g("lent", false, null) }).SequenceEqual(new[] { at("mine"), at("lent") }), "the friend may join the owner in the games they share, not in what they can change themselves");
            Is(common(new[] { g("copy", true, @"C:\"), g("copy", true, @"C:\Windows"), g("steam", true, at("copy")), g("copy", true, root) }).Length == 0, "whole disks, Windows and the friend's own folders are never opened that way");

            var moat = Path.Combine(Environment.GetEnvironmentVariable("SEAT_ROOT") ?? ".", @"dist\seatmoat.exe"); if (!File.Exists(moat)) { Console.WriteLine("    seatmoat.exe is not built, its test is left out"); return; }
            Func<string, Process> play = d => { var p = Process.Start(new ProcessStartInfo(Path.Combine(root, d, "game.exe"), "listen") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true }); return p; }; one = play("mine"); two = play("copy"); string a1 = one.StandardOutput.ReadLine(), b1 = two.StandardOutput.ReadLine(); int session; using (var me = Process.GetCurrentProcess()) session = me.SessionId;
            Func<string, string[]> closed = s => { using (var p = Process.Start(new ProcessStartInfo(moat, "list " + s) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) { var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return o.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries); } }; Func<string[], string, bool> has = (l, ports) => ports.Split(' ').All(x => l.Contains(x.Replace(':', ' ').Replace('=', ' ')));
            var before = closed("9999"); Is(has(before, a1) && has(before, b1), "without a word from the owner every game is closed: " + a1); var after = closed("9999 " + session + " \"" + at("mine") + "\""); Is(a1.Split(' ').All(x => !after.Contains(x.Replace(':', ' ').Replace('=', ' '))) && has(after, b1), "the owner's copy of the shared game is open, a program from another folder stays closed");
            Is(has(closed("9999 " + (session + 1) + " \"" + at("mine") + "\""), a1) && has(closed("9999 " + session + " \"" + at("min") + "\""), a1), "not for another person's session and not for a folder with a similar name");

            // The friend listens on the same port of another inner address. That must not open the owner's port.
            var real = new TcpListener(IPAddress.Loopback, 0); real.Start(); var port = ((IPEndPoint)real.LocalEndpoint).Port; var trick = new TcpListener(IPAddress.Parse("127.0.0.2"), port); trick.Start(); var seen = closed("9999"); real.Stop(); trick.Stop(); Is(seen.Contains("tcp 127.0.0.1 " + port) && seen.Contains("tcp 127.0.0.2 " + port), "ports are told apart by their address, so a second one with the same number opens nothing");
        }
        finally { foreach (var x in new[] { one, two }) if (x != null) { if (!x.HasExited) x.Kill(); x.WaitForExit(); } Directory.Delete(root, true); }
    }

    // A game that waits for others: one port for everybody on every address, one only inside this PC.
    public static void Listen() { var t = new TcpListener(IPAddress.Loopback, 0); t.Start(); using (var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) { Console.WriteLine("tcp=127.0.0.1:" + ((IPEndPoint)t.LocalEndpoint).Port + " udp=127.0.0.1:" + ((IPEndPoint)u.Client.LocalEndPoint).Port); Console.Out.Flush(); Thread.Sleep(20000); } }
}
