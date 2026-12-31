using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// The line over a bad internet: a stand-in on 127.0.0.1 that delays, shakes, loses and squeezes the packets.
class BadNet : IDisposable
{
    readonly Socket a, b; IPEndPoint left; readonly IPEndPoint right; readonly Random random = new Random(7); readonly List<KeyValuePair<double, Action>> flying = new List<KeyValuePair<double, Action>>(); readonly Stopwatch clock = Stopwatch.StartNew(); public volatile bool Dead; bool over; readonly double[] busy = new double[2];
    public int Delay, Shake, Kbps, Room = 200; public double Loss; public long Carried; public IPEndPoint Place { get { return new IPEndPoint(IPAddress.Loopback, ((IPEndPoint)a.LocalEndPoint).Port); } }

    static Socket Udp() { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 4 << 20, SendBufferSize = 4 << 20 }; s.IOControl(-1744830452, new byte[4], null); s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); return s; }

    // delay: one way, ms. kbps: 0 is as much as you like; what does not fit waits up to 200 ms and is then dropped
    public BadNet(IPEndPoint right, int delay, int shake, double loss, int kbps)
    {
        this.right = right; Delay = delay; Shake = shake; Loss = loss; Kbps = kbps; a = Udp(); b = Udp(); Carry(a, 0, () => b, () => this.right); Carry(b, 1, () => a, () => left);
        new Thread(() => { while (!over) { List<Action> due; lock (flying) { var now = clock.Elapsed.TotalMilliseconds; due = flying.Where(f => f.Key <= now).OrderBy(f => f.Key).Select(f => f.Value).ToList(); flying.RemoveAll(f => f.Key <= now); } foreach (var d in due) d(); Thread.Sleep(1); } }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }

    void Carry(Socket from, int way, Func<Socket> by, Func<IPEndPoint> to)
    {
        new Thread(() =>
        {
            var room = new byte[2048]; while (!over)
            {
                EndPoint who = new IPEndPoint(IPAddress.Any, 0); int n; try { n = from.ReceiveFrom(room, ref who); } catch (SocketException) { continue; } catch (ObjectDisposedException) { return; } if (way == 0) left = (IPEndPoint)who; if (Dead) continue; var copy = room.Take(n).ToArray();
                lock (flying) { if (random.NextDouble() < Loss) continue; var now = clock.Elapsed.TotalMilliseconds; if (Kbps > 0) { busy[way] = Math.Max(busy[way], now); if (busy[way] - now > Room) continue; busy[way] += (n + 28) * 8.0 / Kbps; } Carried += n; flying.Add(new KeyValuePair<double, Action>((Kbps > 0 ? busy[way] : now) + Delay + random.NextDouble() * Shake, () => { var t = to(); if (t != null) try { by().SendTo(copy, t); } catch (SocketException) { } catch (ObjectDisposedException) { } })); }
            }
        }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }
    public void Dispose() { over = true; a.Dispose(); b.Dispose(); }
}

static class LineTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static byte[] Hex(string s) { return Enumerable.Range(0, s.Length / 2).Select(i => Convert.ToByte(s.Substring(i * 2, 2), 16)).ToArray(); }

    static void Seals()
    {
        var secret = Handshake.Random(32); using (var s = new Sealer(secret, "host")) using (var o = new Sealer(secret, "host")) using (var wrong = new Sealer(secret, "guest")) using (var other = new Sealer(Handshake.Random(32), "host"))
        {
            var random = new Random(1); int good = 0, bad = 0; for (int i = 1; i <= 3000; i++)
            {
                var text = new byte[random.Next(0, 1400)]; random.NextBytes(text); Buffer.BlockCopy(text, 0, s.B, Sealer.Head, text.Length); int n = s.Close((ulong)i, text.Length); var sent = s.B.Take(n).ToArray(); ulong no; Buffer.BlockCopy(sent, 0, o.B, 0, n); if (o.Open(n, out no) == text.Length && no == (ulong)i && o.B.Skip(Sealer.Head).Take(text.Length).SequenceEqual(text)) good++;
                var hurt = (byte[])sent.Clone(); hurt[random.Next(n)] ^= (byte)(1 << random.Next(8)); foreach (var x in new[] { new { by = o, what = hurt }, new { by = wrong, what = sent }, new { by = other, what = sent } }) { Buffer.BlockCopy(x.what, 0, x.by.B, 0, n); if (x.by.Open(n, out no) < 0) bad++; }
            }
            Is(good == 3000 && bad == 9000, "3000 packets come out as they went in; changed, reflected and foreign ones never do"); ulong z; Is(o.Open(5, out z) < 0 && o.Open(0, out z) < 0 && o.Open(3000, out z) < 0, "stumps are refused");
            var heads = Enumerable.Range(1, 500).Select(i => { s.Close((ulong)(10000 + i), 100); return s.B.Take(4).ToArray(); }).ToList(); Is(Enumerable.Range(0, 4).All(c => heads.Select(h => h[c]).Distinct().Count() > 150), "nothing in the packets stays the same");
        }
        var once = new Once(); Is(once.New(1) && !once.New(1) && once.New(5000) && !once.New(1) && once.New(4999) && !once.New(4999) && once.New(910) && !once.New(900) && !once.New(0) && once.New(ulong.MaxValue) && !once.New(5001), "a recorded packet does not pass a second time");
    }

    static void Outside()
    {
        var mark = Hex("0102030405060708090a0b0c"); var answer = Hex("0101000c2112a4420102030405060708090a0b0c0020000800019e4be1baa543"); var a = Stun.Answer(answer, answer.Length, mark); Is(a != null && a.Port == (0x9e4b ^ 0x2112) && a.Address.GetAddressBytes()[0] == (0xe1 ^ 0x21), "the answer of a STUN server is read");
        var random = new Random(3); int taken = 0; for (int i = 0; i < 20000; i++) { var b = (byte[])answer.Clone(); for (int k = 0; k < 3; k++) b[random.Next(b.Length)] = (byte)random.Next(256); var n = random.Next(b.Length + 1); try { if (Stun.Answer(b, n, mark) != null) taken++; } catch (Exception e) { throw new Exception("FAILED: garbage " + BitConverter.ToString(b, 0, n) + " " + e.Message); } } Is(true, "20000 damaged answers do no harm (" + taken + " still made sense)"); Is(Stun.Answer(answer, answer.Length, Hex("ffffffffffffffffffffffff")) == null, "an answer to somebody else's question is not taken");
    }

    class Pair : IDisposable
    {
        public Line Host, Guest; public readonly Socket[] Sunshine = new Socket[3], Moonlight = new Socket[3]; public readonly List<string> Said = new List<string>(); public readonly Socket HostOuter = Line.Outer(0);
        static Socket Udp(int port) { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 4 << 20, ReceiveTimeout = 700 }; s.IOControl(-1744830452, new byte[4], null); s.Bind(new IPEndPoint(IPAddress.Loopback, port)); return s; }
        // Two different sets of ports, because here both ends live on one PC.
        public Pair(int stream) { var secret = Handshake.Random(32); for (int i = 0; i < 3; i++) { Sunshine[i] = Udp(stream + 9 + i); Moonlight[i] = Udp(0); } Host = new Line(true, secret, HostOuter, stream, x => { lock (Said) Said.Add("host " + x); }); Guest = new Line(false, secret, Line.Outer(0), stream + 100, x => { lock (Said) Said.Add(x); }); To = Enumerable.Range(0, 3).Select(i => new IPEndPoint(IPAddress.Loopback, stream + 109 + i)).ToArray(); }
        public readonly IPEndPoint[] To; public IPEndPoint Place { get { return new IPEndPoint(IPAddress.Loopback, ((IPEndPoint)HostOuter.LocalEndPoint).Port); } }
        public void Dispose() { Guest.Dispose(); Host.Dispose(); foreach (var s in Sunshine.Concat(Moonlight)) s.Dispose(); }
    }

    public static readonly List<string> Why = new List<string>(); static int Count(Socket s, int ms, List<double> late) { var seen = new HashSet<int>(); var b = new byte[2048]; var clock = Stopwatch.StartNew(); while (clock.ElapsedMilliseconds < ms) { EndPoint f = new IPEndPoint(IPAddress.Any, 0); try { int n = s.ReceiveFrom(b, ref f); if (n >= 12) { if (seen.Add(BitConverter.ToInt32(b, 0)) && late != null) lock (late) late.Add((Stopwatch.GetTimestamp() - BitConverter.ToInt64(b, 4)) * 1000.0 / Stopwatch.Frequency); } } catch (SocketException x) { lock (Why) Why.Add(seen.Count + " then " + x.SocketErrorCode + " at " + clock.ElapsedMilliseconds + " ms, missing " + string.Join(",", Enumerable.Range(0, seen.Count == 0 ? 0 : seen.Max()).Where(i => !seen.Contains(i)).Take(12))); break; } } return seen.Count; }
    static void Send(Socket s, EndPoint to, int count, int size, int everyMs) { for (int i = 0; i < count; i++) { var b = new byte[size]; Buffer.BlockCopy(BitConverter.GetBytes(i), 0, b, 0, 4); Buffer.BlockCopy(BitConverter.GetBytes(Stopwatch.GetTimestamp()), 0, b, 4, 8); s.SendTo(b, to); if (everyMs > 0) Thread.Sleep(everyMs); } }

    public static void Way()
    {
        Seals(); Outside();
        using (var p = new Pair(48300)) using (var far = new BadNet(p.Place, 70, 5, 0.01, 0)) using (var shaky = new BadNet(p.Place, 15, 160, 0.08, 0)) using (var near = new BadNet(p.Place, 22, 4, 0.03, 0))
        {
            near.Dead = true; new Thread(() => { Thread.Sleep(600); near.Dead = false; }).Start(); p.Guest.Add("far", null, far.Place); p.Guest.Add("shaky", null, shaky.Place); p.Guest.Add("near", null, near.Place); p.Guest.Add("nowhere", null, new IPEndPoint(IPAddress.Loopback, 9)); Is(p.Guest.Choose(1500), "the host is found"); lock (p.Said) foreach (var s in p.Said) Console.WriteLine("    " + s); Is(p.Said.Last() == "taken: near", "of four ways the short steady one is taken, although it opened later than the others");
            var from = new EndPoint[3]; for (int c = 0; c < 3; c++) { int ch = c; p.Moonlight[c].SendTo(new byte[] { 1, 2, 3 }, p.To[c]); var b = new byte[99]; EndPoint f = new IPEndPoint(IPAddress.Any, 0); for (int i = 0; ; i++) try { p.Sunshine[ch].ReceiveFrom(b, ref f); break; } catch (SocketException) { if (i == 5) throw; p.Moonlight[ch].SendTo(new byte[] { 1, 2, 3 }, p.To[ch]); } from[c] = f; }
            var late = new List<double>(); int input = 0, sound = 0, video = 0; var t = new[] { new Thread(() => input = Count(p.Sunshine[1], 9000, late)), new Thread(() => sound = Count(p.Moonlight[2], 9000, null)), new Thread(() => video = Count(p.Moonlight[0], 9000, null)), new Thread(() => Send(p.Moonlight[1], p.To[1], 1000, 60, 2)), new Thread(() => Send(p.Sunshine[2], from[2], 600, 200, 3)), new Thread(() => { for (int i = 0; i < 100; i++) { Send(p.Sunshine[0], from[0], 0, 0, 0); for (int k = 0; k < 20; k++) { var b = new byte[1100]; Buffer.BlockCopy(BitConverter.GetBytes(i * 20 + k), 0, b, 0, 4); p.Sunshine[0].SendTo(b, from[0]); } Thread.Sleep(16); } }) }; foreach (var x in t) x.Start(); foreach (var x in t) x.Join();
            lock (p.Said) foreach (var s in p.Said.SkipWhile(x => !x.StartsWith("taken")).Skip(1)) Console.WriteLine("    while playing: " + s); late.Sort(); Console.WriteLine("    late " + string.Join(" ", new[] { 0, 10, 50, 90, 99 }.Select(q => late[Math.Min(late.Count - 1, late.Count * q / 100)].ToString("0")))); lock (Why) foreach (var y in Why) Console.WriteLine("    count: " + y); Console.WriteLine("    input " + input + "/1000, sound " + sound + "/600, video " + video + "/2000, input late by " + late[late.Count / 2].ToString("0.0") + " ms of 22 to 26"); /* sent once, some 35 and 21 would be missing; sent twice, one or two, on a bad day a few more */ Is(input >= 990 && sound >= 592, "with 3% lost on the way, input and sound come through whole"); Is(video > 1880 && video < 1990, "video comes once, its own repair does the rest"); Is(late[late.Count / 2] < 30, "the line itself adds next to nothing");
            near.Dead = true; var clock = Stopwatch.StartNew(); while (p.Guest.Now.Way == "near" && clock.ElapsedMilliseconds < 6000) Thread.Sleep(50); p.Moonlight[1].SendTo(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9 }, p.To[1]); Is(Count(p.Sunshine[1], 1200, null) == 1 && p.Guest.Now.Way == "far", "when the way dies in the middle of the game, the line goes on another in " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s"); Is(p.Guest.Alive, "and is alive");
            far.Dead = shaky.Dead = true; Thread.Sleep(6500); Is(!p.Guest.Alive, "when all ways are gone, it says so");
        }
    }

    public static void Speed()
    {
        foreach (var net in new[] { new { kbps = 5000, delay = 60, loss = 0.0, least = 3000, most = 6500 }, new { kbps = 14000, delay = 45, loss = 0.01, least = 9000, most = 16500 }, new { kbps = 14000, delay = 45, loss = 0.06, least = 9000, most = 20000 }, new { kbps = 0, delay = 20, loss = 0.0, least = 35000, most = 60000 } })
            using (var p = new Pair(48500)) using (var n = new BadNet(p.Place, net.delay, 3, net.loss, net.kbps)) { p.Guest.Add("the only one", null, n.Place); Is(p.Guest.Choose(1200), "found"); var clock = Stopwatch.StartNew(); int through = p.Guest.Measure(30000); foreach (var s in p.Said.Where(x => x.StartsWith("poured"))) Console.WriteLine("    " + s); int rate = Tune.Bitrate(through, 50000), w = 1920, h = 1080, f = 60; Tune.Picture(rate, ref w, ref h, ref f); Is(through >= net.least && through <= net.most, "internet of " + (net.kbps == 0 ? "plenty" : net.kbps + " kbit/s") + ", " + net.loss * 100 + "% lost at any speed: measured " + through + " in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s, so " + rate + " kbit/s, " + w + "x" + h + ", " + f + " fps"); Is(net.kbps == 0 || rate < net.kbps * 0.9, "and there is room left for bad moments"); }
        int a = 2560, b = 1440, c = 60; Tune.Picture(2000, ref a, ref b, ref c); Is(a == 854 && b == 480 && c == 30, "the worst internet gets 854x480"); a = 1280; b = 720; c = 60; Tune.Picture(50000, ref a, ref b, ref c); Is(a == 1280 && c == 60, "a picture is never made bigger than the owner chose");
        Is(Tune.Enough(80000, 1080, 60, 100) == 30000 && Tune.Enough(80000, 1080, 60, 2) == 80000 && Tune.Enough(9000, 720, 60, 100) == 9000, "far away no more is sent than anybody can see, in the same home as much as the owner likes"); Is(Tune.Bad(8, 60, 50) == 2 && Tune.Bad(4, 60, 50) == 1 && Tune.Bad(1, 60, 50) == -1 && Tune.Bad(0, 300, 50) == 2, "steady small losses count, too"); Smooth();
    }

    // A way with room enough for the picture, but with a short queue, as in many routers: a frame thrown at it in one piece does not get through whole.
    static void Smooth()
    {
        var got = new int[2]; var late = new double[2]; const int Frames = 240, Each = 45; for (int round = 0; round < 2; round++) using (var p = new Pair(48600)) using (var n = new BadNet(p.Place, 20, 0, 0, 150000) { Room = 2 })
            {
                p.Guest.Add("the only one", null, n.Place); Is(p.Guest.Choose(1200), "found"); p.Host.Picture = round == 0 ? 0 : 24000; p.Moonlight[0].SendTo(new byte[] { 1, 2, 3 }, p.To[0]); EndPoint from = new IPEndPoint(IPAddress.Any, 0); p.Sunshine[0].ReceiveFrom(new byte[99], ref from); var when = new List<double>(); int came = 0; var t = new Thread(() => came = Count(p.Moonlight[0], 7000, when)); t.Start();
                var clock = Stopwatch.StartNew(); for (int i = 0; i < Frames; i++) { while (clock.Elapsed.TotalMilliseconds < i * 16.6) Thread.Sleep(1); for (int k = 0; k < Each; k++) { var b = new byte[1100]; Buffer.BlockCopy(BitConverter.GetBytes(i * Each + k), 0, b, 0, 4); Buffer.BlockCopy(BitConverter.GetBytes(Stopwatch.GetTimestamp()), 0, b, 4, 8); p.Sunshine[0].SendTo(b, from); } }
                t.Join(); got[round] = came; when.Sort(); late[round] = when.Count == 0 ? 0 : when[when.Count * 95 / 100];
            }
        Console.WriteLine("    of " + Frames * Each + " packets: thrown out at once " + got[0] + ", spread " + got[1] + "; the slow ones came after " + late[0].ToString("0") + " and " + late[1].ToString("0") + " ms"); Is(Frames * Each - got[0] > 150 && Frames * Each - got[1] < (Frames * Each - got[0]) / 5, "spread over a few milliseconds a frame gets through a short queue"); Is(late[1] - late[0] < 12, "and is hardly later for it");
    }

    // Remembers in a file what it was told, like the real one does.
    public static int FakeMullvad(string[] a)
    {
        var file = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.txt"); var s = System.IO.File.ReadAllLines(file).ToList(); var line = string.Join(" ", a); if (line == "status") Console.WriteLine("Connected\r\n    Relay: de-fra-wg-001"); else if (line == "split-tunnel get") Console.WriteLine("Split tunneling state: " + s[0] + "\r\nExcluded applications:\r\n" + string.Join("\r\n", s.Skip(1)));
        else if (line.StartsWith("split-tunnel set ")) s[0] = a[2]; else if (line.StartsWith("split-tunnel app add ")) s.Add(a[3]); else if (line.StartsWith("split-tunnel app remove ")) s.Remove(a[3]); else return 1; System.IO.File.WriteAllLines(file, s); return 0;
    }

    static void Vpn()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "seat-vpn-" + Guid.NewGuid().ToString("N").Substring(0, 8)); System.IO.Directory.CreateDirectory(folder); var cli = System.IO.Path.Combine(folder, "mullvad.exe"); var state = System.IO.Path.Combine(folder, "state.txt"); System.IO.File.Copy(System.Reflection.Assembly.GetExecutingAssembly().Location, cli); var was = Mullvad.Cli; Mullvad.Cli = cli; var ours = @"C:\Users\Friend\AppData\Local\SecondSeat\SecondSeatDirect.exe"; Action<string[]> set = l => System.IO.File.WriteAllLines(state, l); Func<string> now = () => string.Join("|", System.IO.File.ReadAllLines(state));
        try
        {
            set(new[] { "off" }); Is(Mullvad.Connected && Mullvad.Exclude(ours) == null && now() == "on|" + ours, "only our small program is let past Mullvad"); Is(Mullvad.Exclude(ours) == null && now() == "on|" + ours, "the second time nothing changes"); Mullvad.Include(ours); Is(now() == "off", "and it is put back as it was");
            set(new[] { "off", @"C:\Program Files\Browser\browser.exe" }); var why = Mullvad.Exclude(ours); Is(why != null && why.Contains("browser.exe") && now() == @"off|C:\Program Files\Browser\browser.exe", "other programs are never let out of the VPN by us"); set(new[] { "on", @"C:\a\b.exe" }); Is(Mullvad.Exclude(ours) == null && now().StartsWith(@"on|C:\a\b.exe|")); Mullvad.Include(ours); Is(now() == @"on|C:\a\b.exe", "a list of the friend's own stays as it is");
        }
        finally { Mullvad.Cli = was; for (int i = 0; i < 20; i++) try { System.IO.Directory.Delete(folder, true); break; } catch (Exception) { Thread.Sleep(100); } }
    }
    static void Is(bool ok) { Is(ok, "the friend's own list is only added to"); }

    // Everything at once: two programs of the friend, the host's end, a bad internet in between and a Sunshine that only echoes.
    // The friend's program for Linux, built with .NET, against the host as it runs on Windows. SEAT_LINUX: second-seat-connect.dll, SEAT_LINUX_MOON: second-seat-test.exe, see linux\\test.
    public static void Linux()
    {
        string dll = Environment.GetEnvironmentVariable("SEAT_LINUX"), moon = Environment.GetEnvironmentVariable("SEAT_LINUX_MOON"); if (dll == null || moon == null) { Console.WriteLine("    the program for Linux is not built, its test is left out"); return; }
        const int Port = 48900, Door = 47971; var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "seat-linux-" + Guid.NewGuid().ToString("N").Substring(0, 8)); System.IO.Directory.CreateDirectory(root + @"\moon"); System.IO.Directory.CreateDirectory(root + @"\home\SecondSeat\moonlight"); Line.Sunshine = IPAddress.Parse("127.0.0.2"); var echo = new List<Socket>(); LineHost host = null;
        try
        {
            foreach (var p in new[] { Port + 9, Port + 10, Port + 11 }) { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 }; s.IOControl(-1744830452, new byte[4], null); s.Bind(new IPEndPoint(Line.Sunshine, p)); echo.Add(s); new Thread(() => { var b = new byte[2048]; while (true) { EndPoint f = new IPEndPoint(IPAddress.Any, 0); try { int n = s.ReceiveFrom(b, ref f); s.SendTo(b, n, SocketFlags.None, f); } catch (SocketException) { } catch (ObjectDisposedException) { return; } } }) { IsBackground = true }.Start(); }
            using (var paper = (System.Security.Cryptography.X509Certificates.X509Certificate2)typeof(SeatGate).GetMethod("Paper", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null))
            {
                System.IO.File.WriteAllText(root + @"\moon\shows.txt", @"-----BEGIN CERTIFICATE-----\n" + Convert.ToBase64String(paper.RawData) + @"\n-----END CERTIFICATE-----\n"); var password = Handshake.NewPassword(); string tongue = null; host = new LineHost(new RemoteConfig { port = Port }, (w, m) => { }, x => { }) { Port = 0, Outside = s => null };
                var welcome = "{\"port\":" + Port + ",\"app\":\"Second seat\",\"size\":\"1280x720\",\"fps\":60,\"kbps\":8000,\"seal\":\"" + Handshake.Seal(paper.RawData) + "\",\"line\":1,\"program\":\"0.9.0.0\"}";
                using (new SeatGate(Door, password, () => welcome, (w, pin, name) => true, (w, came) => { }, x => { }, host.Answer) { Speaks = l => tongue = l })
                {
                    var go = new ProcessStartInfo("dotnet", "\"" + dll + "\" --text " + SeatId.Of(IPAddress.Loopback).Replace(" ", "")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 }; go.EnvironmentVariables["SECOND_SEAT_HOME"] = root + @"\home"; go.EnvironmentVariables["SECOND_SEAT_DOOR"] = Door.ToString(); go.EnvironmentVariables["SECOND_SEAT_MOONLIGHT"] = moon; go.EnvironmentVariables["FAKE_MOONLIGHT"] = root + @"\moon";
                    using (var p = Process.Start(go)) { p.StandardInput.WriteLine(password); var said = p.StandardOutput.ReadToEndAsync(); var bad = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(40000)) p.Kill(); var log = System.IO.File.Exists(root + @"\moon\log.txt") ? System.IO.File.ReadAllLines(root + @"\moon\log.txt") : new string[0]; Is(p.ExitCode == 0 && log.Length == 3 && log[1].StartsWith("stream 127.0.0.1:" + Port), "the program for Linux gets in at the host on Windows" + (p.ExitCode == 0 ? "" : ": " + said.Result + bad.Result)); var came = int.Parse(log[2].Split(' ')[1]); Is(came >= 1190, "and both read each other's sealed packets: " + came + " of 1200"); Is(tongue == "en" && said.Result.Contains("picture 720p"), "the rest is understood as well"); }
                }
            }
        }
        finally { if (host != null) host.Cut(); foreach (var s in echo) s.Dispose(); Line.Sunshine = IPAddress.Loopback; System.IO.Directory.Delete(root, true); }
    }

    public static void Road()
    {
        Vpn(); Is(Net.Outside("8.8.8.8:5000,192.168.1.1:80,10.0.0.1:5000").Count == 1 && Net.Outside("127.0.0.1:5000,224.0.0.1:5000,8.8.8.8:53").Count == 0 && Net.Outside("x,1.2.3:5,999.1.1.1:5000,,8.8.8.8:99999").Count == 0 && Net.Outside(null).Count == 0 && Net.Outside("26.1.2.3:5000").Count == (Net.Networks().Any(n => n.StartsWith("26.")) ? 0 : 1), "the host does not knock on doors at home on the guest's word");
        const int Port = 48800; Line.Sunshine = IPAddress.Parse("127.0.0.2"); var echo = new List<Socket>(); foreach (var p in new[] { Port + 9, Port + 10, Port + 11 }) { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); s.IOControl(-1744830452, new byte[4], null); s.Bind(new IPEndPoint(Line.Sunshine, p)); echo.Add(s); new Thread(() => { var b = new byte[2048]; while (true) { EndPoint f = new IPEndPoint(IPAddress.Any, 0); try { int n = s.ReceiveFrom(b, ref f); s.SendTo(b, n, SocketFlags.None, f); } catch (SocketException) { } catch (ObjectDisposedException) { return; } } }) { IsBackground = true }.Start(); }
        var web = new TcpListener(Line.Sunshine, Port); web.Start(); new Thread(() => { while (true) try { using (var c = web.AcceptTcpClient()) { var s = c.GetStream(); var l = Handshake.Hear(s); Handshake.Say(s, "echo " + l); } } catch (SocketException) { return; } catch (Exception) { } }) { IsBackground = true }.Start();
        // STUN is here too, so nothing leaves this PC.
        var stun = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); stun.Bind(new IPEndPoint(IPAddress.Loopback, 0)); new Thread(() => { var b = new byte[2048]; while (true) { EndPoint f = new IPEndPoint(IPAddress.Any, 0); try { int n = stun.ReceiveFrom(b, ref f); var e = (IPEndPoint)f; var ip = e.Address.GetAddressBytes(); stun.SendTo(new byte[] { 1, 1, 0, 12, 0x21, 0x12, 0xa4, 0x42 }.Concat(b.Skip(8).Take(12)).Concat(new byte[] { 0, 0x20, 0, 8, 0, 1, (byte)(e.Port >> 8 ^ 0x21), (byte)(e.Port ^ 0x12), (byte)(ip[0] ^ 0x21), (byte)(ip[1] ^ 0x12), (byte)(ip[2] ^ 0xa4), (byte)(ip[3] ^ 0x42) }).ToArray(), f); } catch (SocketException) { } catch (ObjectDisposedException) { return; } } }) { IsBackground = true }.Start(); var known = Stun.Servers.ToArray(); for (int i = 0; i < Stun.Servers.Length; i++) Stun.Servers[i] = "127.0.0.1:" + ((IPEndPoint)stun.LocalEndPoint).Port;
        var memory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "seat-road-" + Guid.NewGuid().ToString("N") + ".txt"); BadNet slow = null, quick = null; var said = new List<string>(); var c1 = new RemoteConfig { port = Port }; var host = new LineHost(c1, (w, m) => { }, x => { lock (said) said.Add("host: " + x); }) { Port = 0, Places = t => t.Split(',').Select(global::Road.Place).ToList() }; var h = new Welcome { Port = Port, Kbps = 30000, Fps = 60, Width = 1920, Height = 1080, HasLine = true, Seal = new string('a', 64) }; global::Road road = null;
        try
        {
            // The common network is far, the way past the VPN is short. The host's address, as the friend learns it, is the short way.
            Func<string, string> ask = q => { var a = host.Answer(IPAddress.Loopback, q); var m = System.Text.RegularExpressions.Regex.Match(a, @"\Aline (\S+) (\d+) (\S+)\z"); var real = new IPEndPoint(IPAddress.Loopback, int.Parse(m.Groups[2].Value)); slow = new BadNet(real, 80, 10, 0.02, 0); quick = new BadNet(real, 18, 3, 0.02, 15000); if (road == null) Is(q.Split(',').Length == 2, "the host learns both places of the friend"); return "line " + m.Groups[1].Value + " " + slow.Place.Port + " " + quick.Place; };
            road = global::Road.Find(IPAddress.Parse("127.0.0.1"), h, ask, System.Reflection.Assembly.GetExecutingAssembly().Location, true, x => { lock (said) said.Add(x); }, memory); lock (said) foreach (var s in said) Console.WriteLine("    " + s); Is(road != null, "a road is found"); Thread.Sleep(1300); Is(road.Line.Now.Way.StartsWith("напрямую") && road.Line.Now.Ping < 60, "it is the short one: " + road.Line.Now.Way + ", " + road.Line.Now.Ping + " ms"); Is(said.Any(s => s.StartsWith("напрямую, мимо VPN: ") && !s.Contains("no way")), "the second program carries packets past the VPN"); Is(road.Through > 9000 && road.Through < 17500, "its speed is known: " + road.Through + " kbit/s of 15000");
            Func<int, int, int> talk = (ch, n) => { using (var game = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 900 }) { game.Bind(new IPEndPoint(IPAddress.Loopback, 0)); var to = new IPEndPoint(IPAddress.Loopback, Port + 9 + ch); var t = new Thread(() => Send(game, to, n, 200, 3)); t.Start(); int got = Count(game, 6000, null); t.Join(); return got; } }; int input = talk(1, 500); Is(input >= 495, "input goes to Sunshine and its answers come back: " + input + " of 500, with 2% lost each way");
            var first = road.Through; road.Dispose(); slow.Dispose(); quick.Dispose(); lock (said) said.Clear(); var clock = Stopwatch.StartNew(); road = global::Road.Find(IPAddress.Parse("127.0.0.1"), h, ask, System.Reflection.Assembly.GetExecutingAssembly().Location, true, x => { lock (said) said.Add(x); }, memory); lock (said) foreach (var s in said.Where(x => !x.StartsWith("host"))) Console.WriteLine("    again: " + s); Is(road != null && road.Through == first && clock.ElapsedMilliseconds < 1500, "the next time the same road is found in " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s, without measuring");
            host.Answer(IPAddress.Loopback, ". 48 1 8000 напрямую, мимо VPN"); Is(host.How.Ping == 48 && host.How.Way == "напрямую, мимо VPN", "the owner sees how the friend is doing"); host.Answer(IPAddress.Loopback, ". 48 1 8000 <script>"); host.Answer(IPAddress.Loopback, ". -1 x"); Is(host.How.Way == "напрямую, мимо VPN", "and only that");
        }
        finally { System.IO.File.Delete(memory); if (road != null) road.Dispose(); host.Cut(); if (slow != null) slow.Dispose(); if (quick != null) quick.Dispose(); foreach (var s in echo) s.Dispose(); web.Stop(); stun.Dispose(); Array.Copy(known, Stun.Servers, known.Length); Line.Sunshine = IPAddress.Loopback; }
        Thread.Sleep(700); Is(!Process.GetProcesses().Any(p => { try { return p.ProcessName == Process.GetCurrentProcess().ProcessName && p.StartTime > Process.GetCurrentProcess().StartTime && p.Id != Process.GetCurrentProcess().Id && p.MainModule.FileName == Process.GetCurrentProcess().MainModule.FileName && Parent(p.Id) == Process.GetCurrentProcess().Id; } catch (Exception) { return false; } }), "the second program leaves together with the first");
    }
    static int Parent(int id) { using (var s = new System.Management.ManagementObjectSearcher("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId=" + id)) foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToInt32(o["ParentProcessId"]); return 0; }
}
