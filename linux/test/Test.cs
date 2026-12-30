using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

// The friend's program for Linux against a host on the same PC: the real door and the real line of the host, a stand-in for Sunshine and one for Moonlight.
static class Test
{
    const int Door = 47961, Port = 48900; static string root, exe; static readonly List<string> bad = new List<string>();
    static void Is(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAILED ") + what); if (!ok) bad.Add(what); }

    [DllImport("libc", SetLastError = true)] static extern int kill(int pid, int signal);

    // The test may be reading it at this very moment.
    static void Write(string log, string line) { for (int i = 0; ; i++) try { File.AppendAllText(log, line); return; } catch (IOException) when (i < 100) { Thread.Sleep(10); } }

    // What Moonlight does, as far as the program can see. It lies in the folder that FAKE_MOONLIGHT names.
    static int Moonlight(string folder, string[] a)
    {
        Write(Path.Combine(folder, "log.txt"), string.Join(" ", a.Select(x => x.Contains(' ') ? "\"" + x + "\"" : x)) + "\n"); var ini = Path.Combine(Directory.GetCurrentDirectory(), "Moonlight Game Streaming Project", "Moonlight.ini"); if (a[0] == "list") return File.Exists(ini) ? 0 : 1;
        if (a[0] == "pair" && File.Exists(Path.Combine(folder, "stubborn"))) { File.Delete(Path.Combine(folder, "stubborn")); Thread.Sleep(20000); return 0; } if (a[0] == "pair") { Directory.CreateDirectory(Path.GetDirectoryName(ini)); File.WriteAllText(ini, "[General]\n\n[hosts]\n1\\srvcert=\"@ByteArray(" + File.ReadAllText(Path.Combine(folder, "shows.txt")) + ")\"\nsize=1\n"); Thread.Sleep(20000); return 0; }
        int got = 0; for (int c = 0; c < 3; c++) using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 700, ReceiveBufferSize = 1 << 20 }) { s.Bind(new IPEndPoint(IPAddress.Loopback, 0)); var to = new IPEndPoint(IPAddress.Loopback, (int.TryParse(Environment.GetEnvironmentVariable("FAKE_PORT"), out var other) ? other : Port) + 9 + c); new Thread(() => { for (int i = 0; i < 400; i++) { var b = new byte[c == 0 ? 1100 : 90]; b[0] = (byte)i; b[1] = (byte)(i >> 8); b[2] = (byte)c; s.SendTo(b, to); if (i % 4 == 3) Thread.Sleep(4); } }).Start(); var seen = new HashSet<int>(); var r = new byte[2048]; try { while (seen.Count < 400) { int n = s.Receive(r); if (n == (c == 0 ? 1100 : 90) && r[2] == c) seen.Add(r[0] | r[1] << 8); } } catch (SocketException) { } got += seen.Count; }
        Write(Path.Combine(folder, "log.txt"), "echo " + got + "\n"); if (File.Exists(Path.Combine(folder, "long"))) Thread.Sleep(30000); return 0;
    }

    static ProcessStartInfo Client(string moon, params string[] a)
    {
        var dll = exe.EndsWith(".dll"); var p = new ProcessStartInfo(dll ? "dotnet" : exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 }; if (dll) p.ArgumentList.Add(exe); foreach (var x in a) p.ArgumentList.Add(x);
        p.Environment["SECOND_SEAT_HOME"] = Path.Combine(root, "home"); p.Environment["SECOND_SEAT_DOOR"] = Door.ToString(); p.Environment["SECOND_SEAT_NO_BROWSER"] = "1"; p.Environment["DISPLAY"] = ":0"; if (moon != null) { p.Environment["SECOND_SEAT_MOONLIGHT"] = Environment.ProcessPath; p.Environment["FAKE_MOONLIGHT"] = moon; } return p;
    }

    static string Run(string moon, string password, out int code, string id = null, Action<Process> meanwhile = null)
    {
        using (var p = Process.Start(Client(moon, "--text", id ?? SeatId.Of(IPAddress.Loopback)))) { p.StandardInput.WriteLine(password); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); if (meanwhile != null) meanwhile(p); if (!p.WaitForExit(45000)) { p.Kill(true); code = -1; } else code = p.ExitCode; return o.Result + e.Result; }
    }

    static bool Until(Func<bool> f, int ms) { var c = Stopwatch.StartNew(); while (c.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(30); } return f(); }

    static int Main(string[] a)
    {
        var docker = Environment.GetEnvironmentVariable("FAKE_DOCKER"); if (docker != null) return HostTest.Docker(docker, a); var moon = Environment.GetEnvironmentVariable("FAKE_MOONLIGHT"); if (moon != null) return Moonlight(moon, a); if (a[0] == "--host") return HostTest.Run(a[1], a[2]); Console.OutputEncoding = new UTF8Encoding(false); exe = Path.GetFullPath(a[0]); root = Path.Combine(Path.GetTempPath(), "second-seat-test-" + Guid.NewGuid().ToString("N").Substring(0, 8)); moon = Path.Combine(root, "moon"); Directory.CreateDirectory(moon); Directory.CreateDirectory(Path.Combine(root, "home", "SecondSeat", "moonlight")); var log = Path.Combine(moon, "log.txt");
        Func<string[]> told = () => { for (int i = 0; ; i++) try { return File.Exists(log) ? File.ReadAllLines(log) : new string[0]; } catch (IOException) when (i < 100) { Thread.Sleep(10); } }; Func<X509Certificate2> paper = () => (X509Certificate2)typeof(SeatGate).GetMethod("Paper", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null); Func<X509Certificate2, string> pem = c => "-----BEGIN CERTIFICATE-----\\n" + Convert.ToBase64String(c.RawData) + "\\n-----END CERTIFICATE-----\\n";
        try
        {
            int code; Line.Sunshine = IPAddress.Parse("127.0.0.2"); var echo = Enumerable.Range(0, 3).Select(i => { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 }; s.Bind(new IPEndPoint(Line.Sunshine, Port + 9 + i)); new Thread(() => { var b = new byte[2048]; EndPoint f = new IPEndPoint(IPAddress.Any, 0); while (true) try { int n = s.ReceiveFrom(b, ref f); s.SendTo(b, n, SocketFlags.None, f); } catch (SocketException) { } catch (ObjectDisposedException) { return; } }) { IsBackground = true }.Start(); return s; }).ToList();
            using (var real = paper()) using (var stranger = paper())
            {
                var password = Handshake.NewPassword(); Line line = null; var heard = new List<string>(); var tongues = new List<string>(); var welcome = "{\"port\":" + Port + ",\"app\":\"Second seat\",\"size\":\"1920x1080\",\"fps\":60,\"kbps\":20000,\"seal\":\"" + Handshake.Seal(real.RawData) + "\",\"line\":47901,\"program\":\"0.99.0.0\"}";
                Func<IPAddress, string, string> other = (who, said) => { lock (heard) heard.Add(said); if (!said.StartsWith("line ")) return null; if (line != null) line.Dispose(); var outer = Line.Outer(0); var secret = Handshake.Random(32); line = new Line(true, secret, outer, Port, x => { }); return "line " + Convert.ToBase64String(secret) + " " + ((IPEndPoint)outer.LocalEndPoint).Port + " none"; };
                using (var gate = new SeatGate(Door, password, () => welcome, (who, pin, name) => { lock (heard) heard.Add("pin " + pin); return true; }, (who, came) => { }, x => { }, other) { Speaks = l => tongues.Add(l) })
                {
                    var said = Run(moon, "AAAA-BBBB-CCCC", out code); Is(code == 1 && said.Contains("Wrong password.") && told().Length == 0, "a wrong password is refused, in English at first"); said = Run(moon, password, out code, "111 111 111 11"); Is(code == 1 && said.Contains("ID is not right"), "a mistyped ID is noticed");
                    File.WriteAllText(Path.Combine(moon, "shows.txt"), pem(stranger)); said = Run(moon, password, out code); Is(code == 1 && said.Contains("pretends to be your friend's PC") && told().All(l => !l.StartsWith("stream")), "somebody who pretends to be the host is noticed, and no picture is opened");
                    File.Delete(log); File.WriteAllText(Path.Combine(moon, "shows.txt"), pem(real)); heard.Clear(); said = Run(moon, password, out code); var t = told(); Console.WriteLine("     " + string.Join("\n     ", t)); Is(code == 0 && t.Length == 3 && t[0].StartsWith("pair 127.0.0.1:" + Port + " --pin ") && t[1].StartsWith("stream 127.0.0.1:" + Port + " \"Second seat\" --resolution 1920x1080 --fps 60 --bitrate ") && heard.Contains("pin " + t[0].Substring(t[0].Length - 4)), "the right password: introduced, and the picture is opened"); if (code != 0) Console.WriteLine(said);
                    int came = t.Length == 3 ? int.Parse(t[2].Split(' ')[1]) : 0; Is(came >= 1190, "picture, input and sound go through the encrypted line and back: " + came + " of 1200"); Is(said.Contains("Through the shared network, picture 1080p") && said.Contains("version 0.99.0") && said.Contains("releases/latest"), "it says which way it took and that there is a newer version"); Is(tongues.Last() == "en", "the desktop over there is told the language");
                    File.Delete(log); File.WriteAllText(Path.Combine(moon, "stubborn"), ""); File.Delete(Path.Combine(root, "home", "SecondSeat", "moonlight", "Moonlight Game Streaming Project", "Moonlight.ini")); said = Run(moon, password, out code); t = told().Where(l => !l.StartsWith("list")).ToArray(); Is(code == 0 && t.Length == 4 && t[0].StartsWith("pair") && t[1].StartsWith("pair") && t[2].StartsWith("stream") && t[0] != t[1], "when Moonlight takes the right digits for wrong ones, they are introduced once more, with others");
                    File.Delete(log); File.WriteAllText(Path.Combine(moon, "long"), ""); said = Run(moon, password, out code, null, p => { Until(() => told().Any(l => l.StartsWith("echo")), 20000); Thread.Sleep(4500); gate.Kick(); }); Is(told()[0].StartsWith("list") && told()[1].StartsWith("stream"), "the second time there is nothing to introduce"); Is(code == 1 && said.Contains("host has disconnected you"), "when the host disconnects, the game closes"); lock (heard) Is(heard.Any(h => System.Text.RegularExpressions.Regex.IsMatch(h, @"\A\. \d+ \d+ \d+ через общую сеть\z")), "the host hears how the line is doing");
                    if (!OperatingSystem.IsWindows()) { File.Delete(log); var clock = new Stopwatch(); said = Run(moon, password, out code, null, p => { Until(() => told().Any(l => l.StartsWith("echo")), 20000); clock.Start(); kill(p.Id, 15); }); Is(clock.Elapsed.TotalSeconds < 8 && !Process.GetProcessesByName("second-seat-test").Any(p => p.Id != Environment.ProcessId), "asked to end, it takes the game with it"); }
                    File.Delete(Path.Combine(moon, "long")); Window(moon, password, log, told);
                }
                if (line != null) line.Dispose();
            }
            if (a.Contains("--moonlight")) Real(); foreach (var s in echo) s.Dispose();
        }
        finally { for (int i = 0; i < 10; i++) try { Directory.Delete(root, true); break; } catch (IOException) { Thread.Sleep(200); } catch (UnauthorizedAccessException) { Thread.Sleep(200); } }
        Console.WriteLine(bad.Count == 0 ? "Linux tests passed." : "Linux tests FAILED: " + bad.Count); Environment.Exit(bad.Count == 0 ? 0 : 1); return 0;
    }

    // The page in the browser: who gets in, and what it can do.
    static void Window(string moon, string password, string log, Func<string[]> told)
    {
        File.Delete(log); using (var p = Process.Start(Client(moon))) using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
        {
            var first = p.StandardOutput.ReadLine() ?? p.StandardError.ReadToEnd(); var link = first.Substring(first.IndexOf("http")); var home = link.Substring(0, link.IndexOf("/open/")); string cookie = null;
            Func<string, string, string, Action<HttpRequestMessage>, string> ask = (how, where, body, change) => { var m = new HttpRequestMessage(new HttpMethod(how), home + where); if (cookie != null) m.Headers.Add("Cookie", cookie); if (how == "POST") { m.Headers.Add("X-Seat", "1"); m.Content = new StringContent(body ?? "{}", Encoding.UTF8, "application/json"); } if (change != null) change(m); using (var r = http.Send(m)) { if (r.Headers.TryGetValues("Set-Cookie", out var c)) cookie = c.First().Split(';')[0]; return (int)r.StatusCode + " " + r.Content.ReadAsStringAsync().Result; } };
            Is(ask("GET", "/", null, null).StartsWith("403") && ask("GET", "/state", null, null).StartsWith("403") && ask("POST", "/quit", null, null).StartsWith("403"), "without the key the page is closed"); Is(ask("GET", "/open/" + new string('0', 32), null, null).StartsWith("403") && cookie == null, "a guessed key does not open it"); var key = link.Substring(home.Length);
            Is(ask("GET", key, null, m => m.Headers.Host = "evil.example:80").StartsWith("403") && cookie == null, "another name for this PC is not answered"); Is(ask("GET", key, null, null).StartsWith("303") && cookie != null, "the key opens the page"); var mine = cookie; cookie = null; Is(ask("GET", key, null, null).StartsWith("403") && cookie == null, "but only once"); cookie = mine;
            var page = ask("GET", "/", null, null); Is(page.StartsWith("200") && page.Contains("<input id=\"password\"") && !page.Contains("NONCE"), "the page comes"); Is(ask("POST", "/quit", null, m => m.Headers.Remove("X-Seat")).StartsWith("404") && ask("POST", "/quit", null, m => m.Headers.Add("Origin", "http://evil.example")).StartsWith("403"), "another page in the browser cannot press its buttons"); Is(ask("POST", "/play", new string('x', 9000), null).StartsWith("404") && !p.HasExited, "too much at once is refused");
            Func<string> state = () => ask("GET", "/state?first", null, null); Is(state().Contains("\"lang\":\"en\"") && state().Contains("Join the game") && state().Contains(SeatId.Of(IPAddress.Loopback)), "it knows the last ID"); ask("POST", "/language", "{\"to\":\"ru\"}", null); Is(state().Contains("\"lang\":\"ru\"") && System.Text.RegularExpressions.Regex.Unescape(state()).Contains("Подключиться к игре"), "the language can be changed");
            Is(ask("POST", "/paste", "{\"text\":\"Second seat\\r\\nID: " + SeatId.Of(IPAddress.Loopback) + "  (Home)\\r\\nPassword: " + password + "\"}", null).Contains(password), "the whole message can be pasted"); ask("POST", "/play", "{\"id\":\"" + SeatId.Of(IPAddress.Loopback) + "\",\"password\":\"" + password + "\"}", null); Is(Until(() => told().Any(l => l.StartsWith("echo")), 25000) && Until(() => state().Contains("\"busy\":false"), 8000), "Play starts the game: " + string.Join(" / ", told().Select(l => l.Split(' ')[0]))); Is(System.Text.RegularExpressions.Regex.Unescape(state()).Contains("Игра закончена."), "and says when it is over");
            using (var second = Process.Start(Client(moon))) { Is(second.WaitForExit(8000) && second.ExitCode == 0, "a second start does not open a second program"); } var again = p.StandardOutput.ReadLineAsync(); Is(again.Wait(4000) && again.Result.Contains("/open/") && !again.Result.Contains(key), "but shows the first one again, with a new key"); ask("POST", "/quit", null, null); Is(p.WaitForExit(8000) && p.ExitCode == 0, "it closes from the page"); if (!p.HasExited) p.Kill(true);
        }
    }

    // The real Moonlight: fetched, checked, unpacked and asked something it can answer without a screen. Only where there is internet and Linux.
    static void Real()
    {
        var home = Path.Combine(root, "home", "SecondSeat", "moonlight"); Directory.Delete(home, true); int code; var said = Run(null, "AAAA-BBBB-CCCC", out code, SeatId.Of(IPAddress.Parse("127.0.0.9"))); var run = Path.Combine(home, "squashfs-root", "AppRun"); Is(File.Exists(run) && File.Exists(Path.Combine(home, "portable.dat")) && (said.Contains("Unpacking Moonlight") || said.Contains("Распаковываю Moonlight")), "the real Moonlight is fetched, checked and unpacked"); Is(!said.Contains("will not start") && !said.Contains("не запустится"), "and finds everything it needs in this system"); if (bad.Count > 0) Console.WriteLine(said); if (!File.Exists(run)) return;
        var ask = new ProcessStartInfo(run, "list 127.0.0.1:" + (Port + 200)) { WorkingDirectory = home, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; ask.Environment["DISPLAY"] = Environment.GetEnvironmentVariable("REAL_DISPLAY") ?? ":0"; ask.Environment.Remove("WAYLAND_DISPLAY"); using (var p = Process.Start(ask)) { var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(40000)) p.Kill(true); Console.WriteLine("     " + string.Join("\n     ", (o.Result + e.Result).Split('\n').Where(l => l.Trim() != "").TakeLast(6))); Is(p.HasExited && Directory.Exists(Path.Combine(home, "Moonlight Game Streaming Project")), "it starts and keeps its settings in our folder"); }
    }
}
