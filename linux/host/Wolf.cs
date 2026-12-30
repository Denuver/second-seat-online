using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

// The friend's desktop: Wolf in a container of its own makes the picture, and for each visit it starts another container with the desktop and the games.
// Wolf's ports are published on 127.0.0.1 only. From outside there is no way to it but through our door, see Gates.
// The friend's container gets the folders of the games and nothing else of this PC, and each game as a layer: what the friend changes lands beside the owner's
// files, never in them. It joins the network of a third, tiny container, in which the ways to this PC and to the other devices at home end in nothing; the
// friend's own container has no right to change that.
// Wolf itself holds the key to Docker, and that is the key to this PC, so nothing of the friend's may get a grip on Wolf. A sound server lets its clients load modules,
// that is run code: it lives in a container of its own that can do nothing else. And a folder Wolf hands to Docker must not be a link the friend has made.
class Wolf
{
    public const string Engine = "second-seat-wolf", Wire = "second-seat-net", Sound = "second-seat-sound", Network = "second-seat", Visit = "SecondSeat", App = "Second seat", Layer = "second-seat-game-"; public const int Shift = 10000;
    public const string Image = "ghcr.io/games-on-whales/wolf@sha256:1e90e85a0527ea399e239efc9a1331d7fd702045c8540ec8cf0c816fdf090aa8", Desktop = "ghcr.io/games-on-whales/xfce@sha256:910eadd4a4a571a07afc198c8738de78753627af035d09019f41ab8bc58f6202", Steam = "ghcr.io/games-on-whales/steam@sha256:4744c17188fabe28dde61a844a0dabd83f6687e2a253c56328e7c689a01e324f", Tiny = "busybox@sha256:5b0da975d434fb4475a57a353c505122dffbe8b066b7414a3a4391e20bc41028";
    static readonly string Run = Path.Combine(Lang.Data, "run"), Keep = Path.Combine(Lang.Data, "wolf"), Changes = Path.Combine(Lang.Data, "changes"), Live = Path.Combine(Run, "live"), Voice = Path.Combine(Run, "sound"); static readonly string Given = Environment.GetEnvironmentVariable("SECOND_SEAT_WOLF"), Socket = Given ?? Path.Combine(Run, "api", "wolf.sock");
    readonly int port; readonly Action<string> note; HttpClient http; public string Warning = "";
    [DllImport("libc")] static extern uint getuid(); [DllImport("libc")] static extern uint getgid(); [DllImport("libc", SetLastError = true)] static extern int link(string from, string to);

    public Wolf(int port, Action<string> note) { this.port = port; this.note = note; }

    static string[] Lines(string said) { return said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l != "").ToArray(); }
    static string[] Mine(string names) { string said; return Docker.Try(30, out said, "ps", "-aq", "--filter", "name=^/?(" + names + ")$") == 0 ? Lines(said) : new string[0]; }
    public static string[] Visitors { get { return Mine(Visit + "_[0-9]+"); } }

    // Also after a crash: whatever is left of an earlier evening goes first. Wolf goes before the others, or it would look after what is being taken away.
    public static void Down()
    {
        string said; foreach (var names in new[] { Engine, Visit + "_[0-9]+", Sound, Wire }) { var ids = Mine(names); if (ids.Length > 0) Docker.Try(90, out said, new[] { "rm", "-f", "-v" }.Concat(ids).ToArray()); }
        if (Docker.Try(30, out said, "volume", "ls", "-q", "--filter", "name=^" + Layer + "[0-9]+$") == 0 && Lines(said).Length > 0) Docker.Try(60, out said, new[] { "volume", "rm" }.Concat(Lines(said)).ToArray());
    }

    // Everything the program has ever made with Docker. The folders belong to root in part, so a container takes them away. What was downloaded stays: other programs may use it.
    public static void Remove() { Down(); string said; Docker.Try(30, out said, "network", "rm", Network); if (Directory.Exists(Lang.Data)) Docker.Must(300, "run", "--rm", "--network", "none", "--security-opt", "label=disable", "-v", Lang.Data + ":/data", Tiny, "rm", "-rf", "/data/wolf", "/data/run", "/data/desk", "/data/changes"); }

    // The last threads of the processor, as on Windows.
    public static string Threads(int percent, int all) { int n = Math.Max(Math.Min(2, all), all * percent / 100); return n >= all ? "" : (all - n) + "-" + (all - 1); }

    // The shell script of the tiny container. Whatever the friend's programs send to these networks is dropped inside their own network, before it reaches this PC.
    // The gateway carries everything, but nobody may talk to it: it is this very PC. So it is asked for its hardware address like any neighbour, and as a
    // destination it leads back into the container. A plain "blackhole" would also refuse its questions for our address, and the connection would die after a minute.
    public static string Ways(IEnumerable<string> near)
    {
        var closed = new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "100.64.0.0/10" }.Concat(near).Distinct(); return "set -e; gw=$(ip route | sed -n 's/^default via \\([0-9.]*\\).*/\\1/p'); dev=$(ip route | sed -n 's/^default.* dev \\([^ ]*\\).*/\\1/p'); own=$(ip route | sed -n \"s/^\\([0-9./]*\\) dev $dev .*/\\1/p\"); test -n \"$gw\"; test -n \"$own\"; " +
            "ip route del default; ip route add $gw/32 dev $dev; ip route add default via $gw dev $dev; ip route del $own dev $dev; ip route del $gw/32 dev $dev; ip route add $gw/32 dev lo; for n in $own " + string.Join(" ", closed) + "; do if [ $n = $gw/32 ]; then continue; fi; ip route add blackhole $n 2>/dev/null || ip route show | grep -q \"^blackhole ${n%/32}\"; done; " +
            "ip route; echo closed; trap 'exit 0' TERM; while :; do sleep 3600 & wait $!; done";
    }

    // The friend's programs run under the owner's number, so that they may read the games. Root is never handed on.
    static string Person(Func<uint> who) { var n = OperatingSystem.IsWindows() ? 0 : who(); return (n == 0 ? 1000 : n).ToString(); }

    static string Vendor(string node) { try { return File.ReadAllText("/sys/class/drm/" + Path.GetFileName(node) + "/device/vendor").Trim(); } catch (IOException) { return ""; } catch (UnauthorizedAccessException) { return ""; } }

    // The owner's files below, the friend's changes above. Some file systems cannot be the lower half; then the friend gets the game without the right to change it.
    List<string> Layers(IList<Game> games)
    {
        var mounts = new List<string>(); for (int i = 0; i < games.Count; i++)
        {
            var g = games[i]; var above = Path.Combine(Changes, g.Key, "files"); var work = Path.Combine(Changes, g.Key, "work"); Directory.CreateDirectory(above); Directory.CreateDirectory(work); var name = Layer + (i + 1); string said; var inside = "/games/" + (i + 1);
            if (Docker.Try(30, out said, "volume", "create", "--driver", "local", "--opt", "type=overlay", "--opt", "device=overlay", "--opt", "o=lowerdir=" + g.Folder + ",upperdir=" + above + ",workdir=" + work, name) == 0 && Docker.Try(60, out said, "run", "--rm", "--network", "none", "--security-opt", "label=disable", "-v", name + ":" + inside, Tiny, "test", "-x", Desk.Run(g, i + 1)) == 0) mounts.Add(name + ":" + inside);
            else { note("no layer for " + g.Name + ": " + said); Docker.Try(30, out said, "volume", "rm", "-f", name); Warn(g.Name + ": друг не сможет ничего менять в папке игры, даже для себя. Если игра не запустится, перенесите её на обычный диск Linux."); mounts.Add(g.Folder + ":" + inside + ":ro"); }
        }
        return mounts;
    }

    // The sound server, for Wolf and for the friend. Its socket lies in a folder where only it can write, and is linked into Wolf's from here: were Wolf's folder
    // open to it, it could put a link there in place of the socket, and Docker would follow that link anywhere on this PC.
    void Hear()
    {
        string said; var from = Path.Combine(Voice, "pulse-socket"); var to = Path.Combine(Live, "pulse-socket"); foreach (var old in Directory.GetFiles(Live).Concat(Directory.GetFiles(Voice))) File.Delete(old);
        Docker.Must(60, "run", "-d", "--name", Sound, "--network", "none", "--user", Person(getuid) + ":" + Person(getgid), "--cap-drop", "ALL", "--read-only", "--tmpfs", "/tmp:mode=700,uid=" + Person(getuid) + ",gid=" + Person(getgid), "--pids-limit", "64", "--memory", "512m", "--security-opt", "no-new-privileges:true", "--security-opt", "label=disable", "-e", "HOME=/tmp", "-e", "XDG_RUNTIME_DIR=/tmp", "-v", Voice + ":/sound:rw", "--entrypoint", "pulseaudio", Image,
            "-n", "--daemonize=false", "--fail=false", "--exit-idle-time=-1", "--load=module-native-protocol-unix auth-anonymous=1 socket=/sound/pulse-socket", "--load=module-always-sink", "--log-target=stderr");
        for (int i = 0; !File.Exists(from); i++) { if (i == 60) { Docker.Try(10, out said, "logs", Sound); note("sound: " + said); throw new Trouble("Не получилось включить звук для друга: " + Lines(said).LastOrDefault()); } Thread.Sleep(250); }
        if (!OperatingSystem.IsWindows() && link(from, to) != 0) throw new Trouble("Не получилось включить звук для друга: " + Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
    }

    void Warn(string text) { Warning = Warning == "" ? text : Warning + "\n" + text; }

    // What the friend's container may do. The desktop gets less than Docker gives by default; Steam brings a sandbox of its own and needs more to build it.
    public static string Rights(string kind, string threads)
    {
        var h = new JsonObject { ["NetworkMode"] = "container:" + Wire, ["IpcMode"] = "private", ["ShmSize"] = 1073741824, ["Privileged"] = false, ["PidsLimit"] = 8192, ["CpuShares"] = 512 }; if (threads != "") h["CpusetCpus"] = threads;
        if (kind == "steam") { h["CapDrop"] = new JsonArray("MKNOD", "NET_RAW", "AUDIT_WRITE"); h["CapAdd"] = new JsonArray("SYS_ADMIN", "SYS_NICE", "SYS_PTRACE"); h["SecurityOpt"] = new JsonArray("seccomp=unconfined", "apparmor=unconfined", "label=disable"); } else { h["CapDrop"] = new JsonArray("MKNOD", "NET_RAW", "AUDIT_WRITE", "SETFCAP", "SETPCAP", "SYS_CHROOT", "NET_BIND_SERVICE"); h["SecurityOpt"] = new JsonArray("no-new-privileges:true", "label=disable"); }
        return new JsonObject { ["HostConfig"] = h }.ToJsonString();
    }

    public void Up(Settings s, Action<string> tell, Func<bool> stop)
    {
        foreach (var d in new[] { Run, Path.Combine(Run, "api"), Live, Voice, Keep, Changes }) Directory.CreateDirectory(d); Warning = ""; if (Docker.Old) Warn("Обновите Docker до версии 28 или новее: в старых другие компьютеры вашей сети могут постучаться к Wolf в обход нашей двери."); var look = s.Kind == "steam" ? Steam : Desktop; Docker.Bring(Tiny, "busybox", tell, stop); Docker.Bring(Image, "Wolf", tell, stop); Docker.Bring(look, s.Kind == "steam" ? "Steam" : "рабочий стол друга", tell, stop);
        tell("Запускаю рабочий стол друга"); string said; if (Docker.Try(20, out said, "network", "inspect", Network) != 0) Docker.Must(30, "network", "create", "--driver", "bridge", Network);
        Docker.Must(60, new[] { "run", "-d", "--name", Wire, "--network", Network, "--cap-drop", "ALL", "--cap-add", "NET_ADMIN", "--read-only", "--security-opt", "no-new-privileges:true", "--dns", "1.1.1.1", "--dns", "9.9.9.9", "--sysctl", "net.ipv4.ip_forward=0", "--sysctl", "net.ipv4.conf.all.rp_filter=2" }.Concat(Directory.Exists("/proc/sys/net/ipv6") ? new[] { "--sysctl", "net.ipv6.conf.all.disable_ipv6=1" } : new string[0]).Concat(new[] { Tiny, "sh", "-c", Ways(Net.Networks().Concat(Net.Own())) }).ToArray());
        for (int i = 0; ; i++) { if (Docker.Try(10, out said, "logs", Wire) == 0 && Lines(said).Contains("closed")) break; if (i == 40) throw new Trouble("Не получилось закрыть от друга домашнюю сеть, поэтому пускать его нельзя. " + Lines(said).LastOrDefault()); Thread.Sleep(250); }

        // What an evening that ended abruptly may have left: see above about links.
        Docker.Must(60, "run", "--rm", "--network", "none", "--security-opt", "label=disable", "-v", Keep + ":/wolf", Tiny, "find", "/wolf", "-maxdepth", "4", "-name", "udev", "-prune", "-exec", "rm", "-rf", "{}", ";"); Hear();

        var a = new List<string> { "run", "-d", "--name", Engine, "--network", Network, "--security-opt", "label=disable" }; foreach (var p in new[] { 47984, 47989, 48010 }) { a.Add("-p"); a.Add("127.0.0.1:" + (port + Shift + p - 47989) + ":" + p); } foreach (var p in new[] { 47998, 47999, 48000 }) { a.Add("-p"); a.Add("127.0.0.1:" + (port + Shift + p - 47989) + ":" + p + "/udp"); }
        var env = new Dictionary<string, string> { { "WOLF_VIDEO_PING_PORT", "47998" }, { "WOLF_CONTROL_PORT", "47999" }, { "WOLF_AUDIO_PING_PORT", "48000" }, { "WOLF_SOCKET_PATH", "/var/run/wolf/wolf.sock" }, { "PULSE_SERVER", "/run/user/wolf/pulse-socket" }, { "WOLF_DEFAULT_RUN_UID", Person(getuid) }, { "WOLF_DEFAULT_RUN_GID", Person(getgid) }, { "WOLF_LOG_LEVEL", Environment.GetEnvironmentVariable("SECOND_SEAT_LOG") ?? "INFO" } }; var node = Directory.Exists("/dev/dri") ? Directory.GetFiles("/dev/dri", "renderD*").OrderBy(x => x).FirstOrDefault() : null;
        if (node == null) { env["WOLF_RENDER_NODE"] = "software"; env["WOLF_USE_ZERO_COPY"] = "FALSE"; Warn("Видеокарта не найдена. Картинку рисует процессор, играм этого не хватит."); } else { env["WOLF_RENDER_NODE"] = node; a.Add("--device"); a.Add("/dev/dri"); if (Vendor(node) == "0x10de") { env["NVIDIA_DRIVER_CAPABILITIES"] = "all"; env["NVIDIA_VISIBLE_DEVICES"] = "all"; a.Add("--gpus"); a.Add("all"); } }
        foreach (var e in env) { a.Add("-e"); a.Add(e.Key + "=" + e.Value); } a.AddRange(new[] { "-v", Keep + ":/etc/wolf:rw", "-v", Path.Combine(Run, "api") + ":/var/run/wolf:rw", "-v", Live + ":/run/user/wolf:rw", "-v", "/var/run/docker.sock:/var/run/docker.sock:rw", Image }); if (Given == null) File.Delete(Socket);
        if (Docker.Try(120, out said, a.ToArray()) != 0) throw new Trouble(said.Contains("nvidia") || said.Contains("gpu") ? "Docker не видит видеокарту NVIDIA. Установите NVIDIA Container Toolkit: https://docs.nvidia.com/datacenter/cloud-native/container-toolkit" : "Wolf не запустился: " + Lines(said).LastOrDefault());

        // Its control socket belongs to root; ours is the only account that can reach the folder it lies in.
        http = new HttpClient(new SocketsHttpHandler { ConnectCallback = async (c, t) => { var k = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); try { await k.ConnectAsync(new UnixDomainSocketEndPoint(Socket), t); return new NetworkStream(k, true); } catch { k.Dispose(); throw; } }, PooledConnectionLifetime = TimeSpan.Zero }) { Timeout = TimeSpan.FromSeconds(10) }; JsonNode apps = null;
        for (int i = 0; apps == null; i++) { if (stop()) throw new OperationCanceledException(); if (i == 120 || i % 10 == 9 && !Alive) throw new Trouble("Wolf не ответил. Подробности: docker logs " + Engine); Docker.Try(10, out said, "exec", Engine, "chmod", "666", "/var/run/wolf/wolf.sock"); try { apps = Ask("GET", "apps", null); } catch (Trouble) { Thread.Sleep(500); } }

        // Our one app instead of Wolf's own ones. How the picture is made is taken over from what Wolf has found out about this PC.
        var all = apps["apps"].AsArray(); var like = all.FirstOrDefault(x => (bool)x["start_virtual_compositor"]) ?? throw new Trouble("Wolf ответил не так, как ожидалось"); var app = JsonNode.Parse(like.ToJsonString()); foreach (var old in all) Ask("POST", "apps/delete", new JsonObject { ["id"] = (string)old["id"] });
        foreach (var video in new[] { "h264_gst_pipeline", "hevc_gst_pipeline", "av1_gst_pipeline" }) app[video] = Whole((string)app[video]); app["title"] = App; app["id"] = "777"; app["icon_png_path"] = null; app["support_hdr"] = false; app["start_audio_server"] = true; var envs = new JsonArray("GOW_REQUIRED_DEVICES=/dev/dri/* /dev/nvidia*"); if (s.Kind == "steam") envs.Add((JsonNode)"RUN_SWAY=true"); if (node == null) envs.Add((JsonNode)"LIBGL_ALWAYS_SOFTWARE=1"); var mounts = new JsonArray(); if (s.Kind != "steam") foreach (var m in Desk.Make(s.Games).Concat(Layers(s.Games))) mounts.Add((JsonNode)m);
        app["runner"] = new JsonObject { ["type"] = "docker", ["name"] = Visit, ["image"] = look, ["mounts"] = mounts, ["env"] = envs, ["devices"] = new JsonArray(), ["ports"] = new JsonArray(), ["base_create_json"] = Rights(s.Kind, Threads(s.Cpu, Environment.ProcessorCount)) }; Ask("POST", "apps/add", app); note("the friend's desktop is ready, " + s.Kind + ", picture by " + (node ?? "the processor"));
    }

    // Without a graphics card Wolf has nothing to put between the desktop and its H.264 encoder and leaves a hole there: the friend would sit before a black screen.
    public static string Whole(string video) { return video == null ? "" : System.Text.RegularExpressions.Regex.Replace(video, @"!\s*!", "!\nvideoconvertscale !\nvideorate !\nvideo/x-raw, width={width}, height={height}, framerate={fps}/1, format=I420, chroma-site={color_range}, colorimetry={color_space} !"); }

    JsonNode Ask(string how, string what, JsonNode body)
    {
        try { using (var m = new HttpRequestMessage(new HttpMethod(how), "http://localhost/api/v1/" + what)) { if (body != null) m.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"); using (var r = http.Send(m)) { var text = new StreamReader(r.Content.ReadAsStream()).ReadToEnd(); var j = JsonNode.Parse(text); if (j == null || !(bool)j["success"]) throw new Trouble("Wolf отказал: " + what + " " + (string)j?["error"]); return j; } } }
        catch (Exception e) when (e is HttpRequestException || e is IOException || e is JsonException || e is InvalidOperationException || e is SocketException || e is OperationCanceledException) { throw new Trouble("Wolf не ответил: " + e.Message); }
    }

    // By this the friend's program knows that it talks to this PC and to nobody else.
    public string Seal() { using (var c = X509Certificate2.CreateFromPem(Docker.Must(20, "exec", Engine, "cat", "/etc/wolf/cfg/cert.pem"))) return Handshake.Seal(c.RawData); }

    // Moonlight has asked to be let in and waits for its four digits; the friend's program has told them to us behind the password.
    public bool Pair(string pin)
    {
        for (int i = 0; i < 80; i++) { JsonArray all; try { all = Ask("GET", "pair/pending", null)["requests"].AsArray(); } catch (Trouble) { all = new JsonArray(); } if (all.Count > 0) { Ask("POST", "pair/client", new JsonObject { ["pair_secret"] = (string)all[all.Count - 1]["pair_secret"], ["pin"] = pin }); return true; } Thread.Sleep(250); } return false;
    }

    // How many visits there are, or -1 when Wolf does not say.
    public int Visits() { try { return Ask("GET", "sessions", null)["sessions"].AsArray().Count; } catch (Trouble) { return -1; } }
    public void EndVisits() { Freeze(false); try { foreach (var s in Ask("GET", "sessions", null)["sessions"].AsArray()) Ask("POST", "sessions/stop", new JsonObject { ["session_id"] = (string)s["client_id"] }); } catch (Trouble e) { note(e.Message); } }

    // Stops everything the friend runs in the middle of a step, or lets it go on.
    public static bool Freeze(bool still) { string said; var ids = Visitors; return ids.Length > 0 && Docker.Try(20, out said, new[] { still ? "pause" : "unpause" }.Concat(ids).ToArray()) == 0; }

    // Share of the whole processor and megabytes of memory.
    public static bool Load(out int cpu, out int memory)
    {
        cpu = memory = 0; string said; var ids = Visitors; if (ids.Length == 0 || Docker.Try(20, out said, new[] { "stats", "--no-stream", "--format", "{{.CPUPerc}} {{.MemUsage}}" }.Concat(ids).ToArray()) != 0) return false; double c = 0, m = 0;
        foreach (var l in Lines(said)) { var x = System.Text.RegularExpressions.Regex.Match(l, @"^([\d.]+)% ([\d.]+)([KMG]?)i?B"); if (!x.Success) continue; c += double.Parse(x.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); m += double.Parse(x.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * (x.Groups[3].Value == "G" ? 1024 : x.Groups[3].Value == "M" ? 1 : 0); }
        cpu = (int)Math.Min(100, Math.Round(c / Environment.ProcessorCount)); memory = (int)m; return true;
    }

    public bool Alive { get { string said; return Docker.Try(10, out said, "inspect", "--format", "{{.State.Running}}", Engine) == 0 && said == "true"; } }
}
