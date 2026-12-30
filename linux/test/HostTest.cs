using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

// The host for Linux with everything of ours real: its door, ports, line and panel, and the friend's program that comes in. Docker and Wolf are stand-ins here;
// with the real ones it is tried by linux/test/real.sh.
static class HostTest
{
    const int Door = 47962, Port = 48300, Shift = 10000; static readonly IPAddress There = IPAddress.Parse("127.0.0.3"); static string root, host, friend, box, home, sock; static readonly List<string> bad = new List<string>();
    static void Is(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAILED ") + what); if (!ok) bad.Add(what); }
    static bool Until(Func<bool> f, int ms) { var c = Stopwatch.StartNew(); while (c.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(40); } return f(); }

    // ---- What docker does, as far as the host can see. It keeps a file for each container and volume.
    public static int Docker(string at, string[] a)
    {
        lock (typeof(HostTest)) for (int i = 0; ; i++) try { File.AppendAllText(Path.Combine(at, "log.txt"), JsonSerializer.Serialize(a) + "\n"); break; } catch (IOException) when (i < 50) { Thread.Sleep(10); }
        string boxes = Path.Combine(at, "boxes"), volumes = Path.Combine(at, "volumes"); Directory.CreateDirectory(boxes); Directory.CreateDirectory(volumes); Func<string, string> after = n => { int i = Array.IndexOf(a, n); return i < 0 || i + 1 >= a.Length ? null : a[i + 1]; }; Func<string, IEnumerable<string>> like = f => { var r = new Regex(after("--filter").Substring(5)); return Directory.GetFiles(f).Select(Path.GetFileName).Where(n => r.IsMatch(n)); };
        switch (a[0])
        {
            case "version": if (File.Exists(Path.Combine(at, "closed"))) { Console.Error.WriteLine("permission denied while trying to connect to the Docker daemon socket"); return 1; } Console.WriteLine("29.1.3"); return 0;
            case "ps": foreach (var n in like(boxes)) Console.WriteLine(n); return 0;
            case "rm": foreach (var n in a.Skip(1).Where(x => !x.StartsWith("-"))) File.Delete(Path.Combine(boxes, n)); return 0;
            case "image": return File.Exists(Path.Combine(at, "images")) ? 0 : 1;
            case "pull": Console.WriteLine("a1: Pull complete\nb2: Pull complete"); return 0;
            case "network": return a[1] == "inspect" ? 1 : 0;
            case "volume": if (a[1] == "ls") foreach (var n in like(volumes)) Console.WriteLine(n); else if (a[1] == "create") File.WriteAllText(Path.Combine(volumes, a[a.Length - 1]), ""); else foreach (var n in a.Skip(2).Where(x => !x.StartsWith("-"))) File.Delete(Path.Combine(volumes, n)); return 0;
            case "run": var voice = a.FirstOrDefault(x => x.EndsWith(":/sound:rw")); if (voice != null) File.WriteAllText(Path.Combine(voice.Substring(0, voice.Length - 10), "pulse-socket"), ""); if (after("--name") != null) File.WriteAllText(Path.Combine(boxes, after("--name")), ""); return a.Contains("--rm") && a.Any(x => x.StartsWith("second-seat-game-2:")) ? 1 : 0; // the second game lies on a disk that cannot be the lower half
            case "logs": Console.WriteLine("blackhole 10.0.0.0/8\nclosed"); return 0;
            case "exec": if (a[2] == "cat") Console.WriteLine(File.ReadAllText(Path.Combine(at, "cert.pem"))); return 0;
            case "inspect": Console.WriteLine(File.Exists(Path.Combine(boxes, a[a.Length - 1])) ? "true" : "false"); return 0;
            case "stats": Console.WriteLine((Environment.ProcessorCount * 25) + ".00% 1.5GiB / 31GiB"); return 0;
            case "pause": case "unpause": case "info": return 0;
        }
        Console.Error.WriteLine("unknown: " + a[0]); return 1;
    }
    static List<string[]> Asked { get { for (int i = 0; ; i++) try { return File.ReadAllLines(Path.Combine(box, "log.txt")).Select(l => JsonSerializer.Deserialize<string[]>(l)).ToList(); } catch (IOException) when (i < 50) { Thread.Sleep(10); } } }
    static bool There1(string name) { return File.Exists(Path.Combine(box, "boxes", name)); }

    // ---- What Wolf answers at its socket.
    static readonly List<string> heard = new List<string>(); static JsonObject given; static volatile bool pending, visiting;
    static void Socket1()
    {
        File.Delete(sock); var l = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); l.Bind(new UnixDomainSocketEndPoint(sock)); l.Listen(16);
        new Thread(() =>
        {
            while (true)
            {
                Socket c; try { c = l.Accept(); } catch (SocketException) { return; } catch (ObjectDisposedException) { return; } using (var s = new NetworkStream(c, true)) try
                    {
                        var head = new StringBuilder(); while (!head.ToString().EndsWith("\r\n\r\n")) { int b = s.ReadByte(); if (b < 0) break; head.Append((char)b); } var first = head.ToString().Split("\r\n")[0].Split(' '); if (first.Length < 3) continue; var size = Regex.Match(head.ToString(), @"Content-Length: (\d+)", RegexOptions.IgnoreCase); var body = new byte[size.Success ? int.Parse(size.Groups[1].Value) : 0]; s.ReadExactly(body); var said = Encoding.UTF8.GetString(body); var what = first[0] + " " + first[1].Replace("/api/v1/", ""); lock (heard) heard.Add(what + " " + said); string back = "{\"success\":true}";
                        if (what == "GET apps") back = "{\"success\":true,\"apps\":[{\"title\":\"Wolf UI\",\"id\":\"1\",\"start_virtual_compositor\":true,\"start_audio_server\":true,\"support_hdr\":true,\"icon_png_path\":\"x\",\"render_node\":\"/dev/dri/renderD128\",\"h264_gst_pipeline\":\"source !\\n !\\nx264enc !\\nsink\",\"hevc_gst_pipeline\":\"p2\",\"av1_gst_pipeline\":\"p3\",\"opus_gst_pipeline\":\"p4\",\"runner\":{\"type\":\"docker\"}},{\"title\":\"Test ball\",\"id\":\"2\",\"start_virtual_compositor\":false}]}";
                        else if (what == "POST apps/add") given = JsonNode.Parse(said).AsObject(); else if (what == "GET pair/pending") back = "{\"success\":true,\"requests\":" + (pending ? "[{\"pair_secret\":\"s1\",\"pin\":\"\"}]" : "[]") + "}"; else if (what == "POST pair/client") pending = false; else if (what == "GET sessions") back = "{\"success\":true,\"sessions\":" + (visiting ? "[{\"client_id\":\"77\",\"app_id\":\"777\"}]" : "[]") + "}"; else if (what == "POST sessions/stop") visiting = false;
                        s.Write(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(back) + "\r\nConnection: close\r\n\r\n" + back));
                    }
                    catch (IOException) { }
            }
        }) { IsBackground = true }.Start();
    }

    static ProcessStartInfo Program(string exe, params string[] a)
    {
        var dll = exe.EndsWith(".dll"); var p = new ProcessStartInfo(dll ? "dotnet" : exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 }; if (dll) p.ArgumentList.Add(exe); foreach (var x in a) p.ArgumentList.Add(x); var e = p.Environment;
        e["SECOND_SEAT_HOME"] = home; e["SECOND_SEAT_DOOR"] = Door.ToString(); e["SECOND_SEAT_PORT"] = Port.ToString(); e["SECOND_SEAT_LISTEN"] = There.ToString(); e["SECOND_SEAT_NO_BROWSER"] = "1"; e["DISPLAY"] = ":0"; e["SECOND_SEAT_DOCKER"] = Environment.ProcessPath; e["FAKE_DOCKER"] = box; e["SECOND_SEAT_WOLF"] = sock; return p;
    }
    static string Said(out int code, params string[] a) { using (var p = Process.Start(Program(host, a))) { var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(30000)) p.Kill(true); code = p.HasExited ? p.ExitCode : -1; return o.Result + e.Result; } }

    static bool Reaches(int port) { using (var c = new TcpClient()) try { c.ReceiveTimeout = 1500; c.Connect(There, port); var s = c.GetStream(); s.Write(new byte[] { 1, 2, 3 }); return s.ReadByte() == 1; } catch (SocketException) { return false; } catch (IOException) { return false; } }

    static void Parts()
    {
        Is(global::Wolf.Threads(50, 12) == "6-11" && global::Wolf.Threads(25, 4) == "2-3" && global::Wolf.Threads(100, 8) == "" && global::Wolf.Threads(25, 2) == "", "the friend's game gets the last threads, at least two"); var ways = global::Wolf.Ways(new[] { "203.0.113.0/24", "10.0.0.0/8" }); Is(ways.Contains("203.0.113.0/24") && Regex.Matches(ways, "10\\.0\\.0\\.0/8").Count == 1 && ways.IndexOf("ip route add blackhole") < ways.IndexOf("echo closed"), "the networks near this PC are closed before the friend comes");
        var r = JsonNode.Parse(global::Wolf.Rights("desktop", "6-11"))["HostConfig"]; Is((string)r["NetworkMode"] == "container:second-seat-net" && r["SecurityOpt"].ToJsonString().Contains("no-new-privileges") && r["CapAdd"] == null && r["CapDrop"].ToJsonString().Contains("MKNOD") && (string)r["CpusetCpus"] == "6-11" && !(bool)r["Privileged"], "the friend's desktop gets no more rights than it needs");
        Is(Desk.Shortcut(new Game { Name = "It's 100% \"fun\"", Folder = "/home/me/games/x", Run = "/home/me/games/x/bin/run $1.sh" }, 3).Contains("Exec=\"/games/3/bin/run \\\\$1.sh\"\nPath=/games/3/bin\n"), "a shortcut starts the game whatever its name, and shows nothing of the owner's folders");
    }

    public static int Run(string hostExe, string friendExe)
    {
        // On Linux not in /tmp: from there the host gives nothing away.
        host = Path.GetFullPath(hostExe); friend = Path.GetFullPath(friendExe); root = Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "seat-host-" + Guid.NewGuid().ToString("N").Substring(0, 6)); box = Path.Combine(root, "docker"); home = Path.Combine(root, "home"); sock = Path.Combine(root, "w.sock"); var moon = Path.Combine(root, "moon"); foreach (var d in new[] { box, home, moon }) Directory.CreateDirectory(d); try { Parts(); Whole(moon); }
        finally { for (int i = 0; i < 10; i++) try { Directory.Delete(root, true); break; } catch (IOException) { Thread.Sleep(200); } catch (UnauthorizedAccessException) { Thread.Sleep(200); } }
        Console.WriteLine(bad.Count == 0 ? "Host tests passed." : "Host tests FAILED: " + bad.Count); Environment.Exit(bad.Count == 0 ? 0 : 1); return 0;
    }

    static string Game(string name, string file, bool runs = true) { var f = Path.Combine(root, "games", name); Directory.CreateDirectory(f); var p = Path.Combine(f, file); File.WriteAllText(p, "#!/bin/sh\n"); if (!OperatingSystem.IsWindows() && runs) File.SetUnixFileMode(p, (UnixFileMode)493); return p; }

    static void Whole(string moon)
    {
        X509Certificate2 paper; using (var rsa = RSA.Create(2048)) paper = new CertificateRequest("CN=Wolf", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(9)); File.WriteAllText(Path.Combine(box, "cert.pem"), paper.ExportCertificatePem()); Socket1(); int code;
        // Wolf's own ports: whatever comes is sent back.
        foreach (var p in new[] { Port - 5, Port, Port + 21 }) { var l = new TcpListener(IPAddress.Loopback, p + Shift); l.Start(); new Thread(() => { while (true) { var c = l.AcceptTcpClient(); new Thread(() => { try { using (c) { var s = c.GetStream(); s.CopyTo(s); } } catch (IOException) { } }) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start(); }
        for (int i = 9; i < 12; i++) { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 }; s.Bind(new IPEndPoint(IPAddress.Loopback, Port + Shift + i)); new Thread(() => { var b = new byte[2048]; EndPoint f = new IPEndPoint(IPAddress.Any, 0); while (true) try { int n = s.ReceiveFrom(b, ref f); s.SendTo(b, n, SocketFlags.None, f); } catch (SocketException) { } }) { IsBackground = true }.Start(); }

        var said = Said(out code, "--text"); Is(code == 1 && said.Contains("First give your friend at least one game"), "without a game nothing is opened"); var good = Game("Racer", "racer.x86_64"); said = Said(out code, "--add", Path.Combine(root, "games", "none", "x")); Is(code == 1, "a game that is not there cannot be given: " + said.Trim());
        said = Said(out code, "--add", Game("Win", "win.exe")); Is(code == 1 && said.Contains("game for Windows"), "a Windows game is refused, with the reason"); if (!OperatingSystem.IsWindows()) { said = Said(out code, "--add", "/usr/bin/env"); Is(code == 1 && said.Contains("system or personal folder"), "a system folder is refused"); said = Said(out code, "--add", good, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)); Is(code == 1, "the whole home folder is refused"); said = Said(out code, "--add", Game("Plain", "notes.txt", false)); Is(code == 1 && said.Contains("not allowed to run"), "a file that cannot be started is refused"); var way = Path.Combine(root, "games", "Link"); File.CreateSymbolicLink(way, "/etc"); said = Said(out code, "--add", "/etc/passwd", way); Is(code == 1, "a link to a system folder is seen through"); }
        Said(out code, "--add", good, Path.GetDirectoryName(good), "Racer"); Is(code == 0, "a game is given"); Said(out code, "--add", Game("Second", "go.sh")); Is(code == 0 && File.ReadAllText(Path.Combine(home, "SecondSeat", "host.json")).Contains("go"), "and another one"); if (!OperatingSystem.IsWindows()) Is((int)File.GetUnixFileMode(Path.Combine(home, "SecondSeat")) == 448 && (int)File.GetUnixFileMode(Path.Combine(home, "SecondSeat", "host.json")) == 384, "the settings with the password are for this account only");
        File.WriteAllText(Path.Combine(box, "closed"), ""); said = Said(out code, "--text"); Is(code == 1 && said.Contains("usermod -aG docker"), "Docker that does not let this account in: it says what to do"); File.Delete(Path.Combine(box, "closed")); foreach (var left in new[] { "second-seat-wolf", "SecondSeat_12", "WolfSteam_9", "my-second-seat-net" }) File.WriteAllText(Path.Combine(box, "boxes", left), "");

        using (var p = Process.Start(Program(host))) using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })) try
            {
                var first = p.StandardOutput.ReadLine() ?? p.StandardError.ReadToEnd(); p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Console.WriteLine("     host: " + e.Data); }; p.BeginErrorReadLine(); var link = first.Substring(first.IndexOf("http")); var at = link.Substring(0, link.IndexOf("/open/")); string cookie = null;
                Func<string, string, object, string> ask = (how, where, body) => { var m = new HttpRequestMessage(new HttpMethod(how), at + where); if (cookie != null) m.Headers.Add("Cookie", cookie); if (how == "POST") { m.Headers.Add("X-Seat", "1"); m.Content = new StringContent(JsonSerializer.Serialize(body ?? new { }), Encoding.UTF8, "application/json"); } using (var r = http.Send(m)) { if (r.Headers.TryGetValues("Set-Cookie", out var c)) cookie = c.First().Split(';')[0]; return (int)r.StatusCode == 200 ? r.Content.ReadAsStringAsync().Result : "" + (int)r.StatusCode; } };
                Is(ask("GET", "/state", null) == "403" && ask("POST", "/open", null) == "403", "the panel is closed to everybody without the key"); ask("GET", link.Substring(at.Length), null); var page = ask("GET", "/", null); Is(page.Contains("id=\"games\"") && !page.Contains("NONCE"), "the panel opens"); Func<JsonNode> state = () => JsonNode.Parse(ask("GET", "/state", null)); var now = state(); Is((string)now["state"] == "Closed" && (string)now["go"] == "Open for a friend" && (bool)now["can"] && now["games"].AsArray().Count == 2, "it shows the two games and that the place is closed");
                var around = JsonNode.Parse(ask("POST", "/browse", new { at = Path.Combine(root, "games", "Racer") })); Is(((string)around["at"]).EndsWith("Racer") && around["files"].AsArray().Any(f => (string)f == "racer.x86_64") && ((string)around["up"]).EndsWith("games"), "the folders can be looked through"); Is(((string)JsonNode.Parse(ask("POST", "/add", new { name = "racer", folder = Path.GetDirectoryName(good), run = good }))["wrong"]).Contains("already is"), "the same name twice is refused"); ask("POST", "/set", new { what = "direct", value = "0" }); ask("POST", "/set", new { what = "size", value = "1280x720" }); ask("POST", "/set", new { what = "size", value = "9x9" }); ask("POST", "/set", new { what = "cpu", value = "50" }); Is(state()["picks"]["size"].AsArray().Single(x => (bool)x[2])[1].ToString() == "720p" && !(bool)state()["direct"], "what is chosen is kept, nonsense is not");

                ask("POST", "/open", null); var opened = Until(() => (string)state()["dot"] == "good", 25000); now = state(); Is(opened && (string)now["state"] == "Open, waiting for your friend", "the place opens: " + now["state"] + " " + now["about"]); if (!opened) return; var docker = Asked; Is(!There1("SecondSeat_12") && There1("WolfSteam_9") && There1("my-second-seat-net"), "what was left of an earlier evening is gone, containers of others are not touched"); Is(docker.Count(d => d[0] == "pull") == 3 && docker.Where(d => d[0] == "pull").All(d => d[1].Contains("@sha256:")), "three images are fetched, each by its checksum");
                var engine = docker.Last(d => d[0] == "run" && d.Contains("second-seat-wolf")); var ports = engine.Where((x, i) => i > 0 && engine[i - 1] == "-p").ToList(); Is(ports.Count == 6 && ports.All(x => x.StartsWith("127.0.0.1:")) && !engine.Contains("--privileged") && !engine.Contains("host"), "Wolf's six ports are open to this PC only"); var wire = docker.Last(d => d[0] == "run" && d.Contains("second-seat-net")); Is(docker.IndexOf(wire) < docker.IndexOf(engine) && wire.Contains("--read-only") && wire.Contains("no-new-privileges:true") && wire.Contains("net.ipv4.ip_forward=0"), "the friend's network is closed off before Wolf starts"); var sound = docker.Last(d => d[0] == "run" && d.Contains("second-seat-sound")); Is(docker.IndexOf(sound) < docker.IndexOf(engine) && sound.Contains("none") && sound.Contains("ALL") && sound.Contains("--read-only") && !sound.Any(x => x.Contains("docker.sock") || x.Contains(":/run/user/wolf")) && engine.Contains("PULSE_SERVER=/run/user/wolf/pulse-socket"), "the sound server is a container of its own that can do nothing else"); var swept = docker.FindLastIndex(d => d[0] == "run" && d.Contains("udev")); Is(swept >= 0 && swept < docker.IndexOf(engine), "links the friend may have left for Wolf are gone before it starts");
                var runner = given["runner"]; var mounts = runner["mounts"].AsArray().Select(m => (string)m).ToList(); Is((string)given["title"] == "Second seat" && (string)given["hevc_gst_pipeline"] == "p2" && heard.Count(h => h.StartsWith("POST apps/delete")) == 2 && (string)runner["name"] == "SecondSeat", "the friend is offered one thing only"); var video = (string)given["h264_gst_pipeline"]; Is(!Regex.IsMatch(video, @"!\s*!") && video.StartsWith("source !\nvideoconvertscale !") && video.EndsWith("!\nx264enc !\nsink"), "the hole Wolf leaves without a graphics card is filled"); Is(mounts.Contains("second-seat-game-1:/games/1") && mounts.Any(m => m.EndsWith("Second:/games/2:ro")) && mounts.All(m => m.StartsWith("second-seat-game-") || m.EndsWith(":ro")) && !mounts.Any(m => m.Contains("docker.sock")), "each game as a layer of their own, or read only: nothing of the owner's can be changed"); Is(((string)now["warning"]).Contains("go: your friend cannot change"), "and the panel says so"); var layer = docker.First(d => d[0] == "volume" && d[1] == "create"); Is(layer.Any(x => x.StartsWith("o=lowerdir=" + Path.GetDirectoryName(good) + ",upperdir=")), "the owner's files are the lower half");
                Is(!Reaches(Port) && !Reaches(Port - 5) && !Reaches(Port + 21), "Moonlight's ports do not answer before the password"); Is(ask("POST", "/drop", new { name = "Racer" }) == "{}" && state()["games"].AsArray().Count == 2, "while it is open the games stay as they are");

                // The friend comes, with the real program and a stand-in for Moonlight.
                var password = (string)now["password"]; File.WriteAllText(Path.Combine(moon, "shows.txt"), "-----BEGIN CERTIFICATE-----\\n" + Convert.ToBase64String(paper.RawData) + "\\n-----END CERTIFICATE-----\\n"); File.WriteAllText(Path.Combine(moon, "long"), ""); var log = Path.Combine(moon, "log.txt"); Func<string[]> told = () => { try { return File.Exists(log) ? File.ReadAllLines(log) : new string[0]; } catch (IOException) { return new string[0]; } }; pending = true; var f = Program(friend, "--text", SeatId.Of(There)); f.Environment["SECOND_SEAT_HOME"] = Path.Combine(root, "friend"); f.Environment["SECOND_SEAT_MOONLIGHT"] = Environment.ProcessPath; f.Environment["FAKE_MOONLIGHT"] = moon; f.Environment["FAKE_PORT"] = Port.ToString(); f.Environment.Remove("FAKE_DOCKER"); Directory.CreateDirectory(Path.Combine(root, "friend", "SecondSeat", "moonlight"));
                using (var g = Process.Start(f))
                {
                    var o = g.StandardOutput.ReadToEndAsync(); var e = g.StandardError.ReadToEndAsync(); g.StandardInput.WriteLine(password); var came = Until(() => told().Any(l => l.StartsWith("echo")) || g.HasExited, 40000) && !g.HasExited; Is(came, "the friend's program gets in with the password: " + string.Join(" / ", told())); if (!came) { Console.WriteLine(o.Result + e.Result); return; } var pin = Regex.Match(told()[0], @"--pin (\d{4})").Groups[1].Value; lock (heard) Is(heard.Any(h => h == "POST pair/client {\"pair_secret\":\"s1\",\"pin\":\"" + pin + "\"}"), "Wolf is told the digits, nobody has to type them"); Is(told().Any(l => l.StartsWith("stream") && l.Contains("\"Second seat\" --resolution 1280x720 --fps 60")), "the picture is as the owner has chosen"); var back = int.Parse(told().First(l => l.StartsWith("echo")).Split(' ')[1]); Is(back >= 1190, "picture, input and sound reach Wolf and come back: " + back + " of 1200");
                    visiting = true; File.WriteAllText(Path.Combine(box, "boxes", "SecondSeat_77"), ""); Is(Until(() => { now = state(); return (bool)now["plays"] && (int)now["cpu"] == 25 && ((string)now["guest"]).StartsWith("Through the shared network: delay"); }, 16000), "the panel shows the friend: " + now["guest"] + ", " + now["cpu"] + "%, " + now["memory"]); ask("POST", "/pause", null); Is(Until(() => (string)state()["state"] == "The friend's game is paused", 5000) && Asked.Any(d => d[0] == "pause" && d[1] == "SecondSeat_77"), "their game can be paused"); ask("POST", "/pause", null); Is(Until(() => (string)state()["state"] == "Your friend is here", 5000), "and goes on");
                    ask("POST", "/end", null); Is(Until(() => !(bool)state()["plays"], 12000), "and can be ended"); ask("POST", "/fresh", null); var out1 = g.WaitForExit(20000); if (!out1) g.Kill(true); Is(out1 && (o.Result + e.Result).Contains("host has disconnected you") && (string)state()["password"] != password, "shown out, the friend is gone and the old password with them");
                }
                using (var g = Process.Start(f)) { g.StandardInput.WriteLine(password); var e = g.StandardError.ReadToEndAsync(); Is(g.WaitForExit(20000) && g.ExitCode == 1 && e.Result.Contains("Wrong password"), "the old password does not let them back in"); if (!g.HasExited) g.Kill(true); }

                File.Delete(Path.Combine(box, "boxes", "second-seat-wolf")); Is(Until(() => (string)state()["dot"] == "bad", 15000) && !There1("second-seat-net"), "Wolf has fallen over: the place is closed, and it says so"); ask("POST", "/language", new { to = "ru" }); Is((string)state()["state"] == "Не получилось открыть", "in Russian, too"); File.WriteAllText(Path.Combine(box, "images"), ""); ask("POST", "/open", null); Is(Until(() => (string)state()["dot"] == "good", 25000) && Asked.Count(d => d[0] == "pull") == 3, "it opens again, and nothing is fetched twice");
                ask("POST", "/quit", null); Is(p.WaitForExit(20000) && p.ExitCode == 0 && !There1("second-seat-wolf") && !There1("second-seat-net") && !There1("second-seat-sound") && Directory.GetFiles(Path.Combine(box, "volumes")).Length == 0 && There1("WolfSteam_9"), "closing the program closes the place and leaves nothing running"); Said(out code, "--remove"); Is(code == 0 && !File.Exists(Path.Combine(home, "SecondSeat", "host.json")) && Asked.Last()[0] == "run" && Asked.Last().Contains("/data/changes"), "and it can take away everything it has made");
            }
            finally { if (!p.HasExited) p.Kill(true); var journal = Path.Combine(home, "SecondSeat", "host.log"); if (bad.Count > 0 && File.Exists(journal)) Console.WriteLine(File.ReadAllText(journal)); }
    }
}
