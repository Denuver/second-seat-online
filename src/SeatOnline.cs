using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// writes: the friend may also change files in this folder, for example a copy of Steam of their own.
// origin: this is a copy made for the friend, and here lies the owner's own one.
class Game { public string name, exe, args, folder, origin; public bool writes; [ScriptIgnore] public string Root { get { return Fence.Clean(string.IsNullOrEmpty(folder) ? Path.GetDirectoryName(exe) : folder); } } }

// limit: the friend's games draw no more frames than the friend can see.
// direct: look for a shorter way to the friend than the common network; both learn the address of the other's internet.
// cpu: the share of processor threads the friend's games may use, percent. gpu: the owner's game goes first on the graphics card. lan: the friend may reach other devices at home.
class RemoteConfig
{
    public const string Guest = "SeatGuest";
    public int door = Handshake.Door, port = 47989, mbps = 30, fps = 60, cpu = 50; public bool gpu = true, lan, gamepad, direct = true, limit = true; public Game[] games;
    [ScriptIgnore] public Game[] Games { get { return games ?? new Game[0]; } }
}

// Windows Firewall. All rules carry one group name, exist only while the seat is open and are found again by it after a crash.
static class Wall
{
    const string Group = "Second seat online", Nobody = "127.0.0.1", Near6 = "fc00::/7,fe80::/10,ff00::/8"; const int Tcp = 6, Udp = 17, Any = 256, In = 1, Out = 2, Block = 0, Allow = 1, Everywhere = int.MaxValue;
    static readonly string[] Usual = { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "100.64.0.0/10", "224.0.0.0/3" }; // the last one is what devices at home are looked for with

    // Radmin VPN, for example, lives in 26.0.0.0/8, which looks like the internet.
    static string Six() { return string.Join(",", new[] { Near6 }.Concat(Net.Networks6())); }
    static List<string> Near() { return Usual.Concat(Net.Networks()).Distinct().ToList(); }

    static dynamic Policy() { return Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")); }

    public static dynamic Rule(string name, int way, int action, int protocol, string ports, string program, string from)
    {
        dynamic r = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule")); r.Name = Group + ": " + name; r.Grouping = Group; r.Direction = way; r.Action = action; r.Protocol = protocol;
        if (ports != null) r.LocalPorts = ports; if (program != null) r.ApplicationName = program; r.RemoteAddresses = from; r.Profiles = Everywhere; r.Enabled = true; return r;
    }

    // Everything here relies on the firewall refusing what nobody allowed.
    public static void Check()
    {
        dynamic p = Policy(); int now = p.CurrentProfileTypes;
        foreach (var profile in new[] { 1, 2, 4 }) if ((now & profile) != 0 && (!(bool)p.FirewallEnabled[profile] || (int)p.DefaultInboundAction[profile] != Block)) throw new Exception("Брандмауэр Windows выключен или пропускает всех. Без него пускать друга нельзя");
    }

    static string Doorstep() { return Net.Addresses().Any(a => a.Key == "Tailscale") ? "LocalSubnet,100.64.0.0/10" : "LocalSubnet"; }

    public static List<object> Rules(RemoteConfig c, string service, string stream, SecurityIdentifier guest)
    {
        int p = c.port; var rules = new List<object> {
            Rule("door", In, Allow, Tcp, c.door.ToString(), service, Doorstep()),
            // Until somebody has passed the door these let nobody in, but they must exist: otherwise Windows asks about the program and blocks it by itself.
            Rule("stream tcp", In, Allow, Tcp, (p - 5) + "," + p + "," + (p + 21), stream, Nobody), Rule("stream udp", In, Allow, Udp, (p + 9) + "-" + (p + 11), stream, Nobody), Rule("line", In, Allow, Udp, null, service, Nobody) };
        if (!c.lan) { dynamic home = Rule("home network", Out, Block, Any, null, null, Net.Without(Near(), null) + "," + Six()); home.LocalUserAuthorizedList = "D:(A;;CC;;;" + guest.Value + ")"; rules.Add(home); }
        return rules;
    }

    public static void Up(RemoteConfig c, string service, string stream, SecurityIdentifier guest)
    {
        Down(); dynamic all = Policy().Rules; var strangers = new List<string>();
        foreach (dynamic r in all) { string program = r.ApplicationName; if (program != null && program.Equals(stream, StringComparison.OrdinalIgnoreCase)) strangers.Add((string)r.Name); }
        foreach (var name in strangers) all.Remove(name);
        foreach (dynamic r in Rules(c, service, stream, guest)) { all.Add(r); if (all.Item(r.Name) == null) throw new Exception("Брандмауэр Windows не принял правило " + r.Name); }
    }

    // null: nobody
    // more: where else the guest's sealed line may come from
    public static void Let(IPAddress guest, IEnumerable<IPAddress> more = null)
    {
        foreach (dynamic r in Policy().Rules)
        {
            if ((string)r.Grouping != Group) continue; string name = r.Name;
            if (name.EndsWith("line")) r.RemoteAddresses = guest == null ? Nobody : string.Join(",", new[] { guest }.Concat(more ?? new IPAddress[0]).Distinct()); else if (name.Contains("stream")) r.RemoteAddresses = guest == null ? Nobody : guest.ToString(); else if (name.Contains("home")) r.RemoteAddresses = Net.Without(Near(), guest) + "," + Six();
        }
    }

    public static void Down()
    {
        dynamic all = Policy().Rules; var ours = new List<string>(); foreach (dynamic r in all) if ((string)r.Grouping == Group) ours.Add((string)r.Name);
        foreach (var name in ours) all.Remove(name);
    }
}

// Before anything else Sunshine asks the service of a gamepad driver that we do not use, and under the friend's account it cannot see that there is no such service: it
// waits eight seconds for the pipe to appear. So the pipe is there while the seat is open. Sunshine looks who has made it, sees that it is not that service and goes on.
sealed class NoDriver : IDisposable
{
    readonly string name; readonly PipeSecurity rights = new PipeSecurity(); NamedPipeServerStream now; bool over; public int Asked;

    public NoDriver(SecurityIdentifier who, string name = "libvirtualhid-broker")
    {
        this.name = name; rights.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow)); if (!who.Equals(WindowsIdentity.GetCurrent().User)) rights.AddAccessRule(new PipeAccessRule(who, PipeAccessRights.ReadWrite, AccessControlType.Allow)); Next();
    }

    // Somebody else has this pipe: then the driver is really there and answers for itself.
    void Next()
    {
        lock (rights) for (now = null; !over; )
            {
                NamedPipeServerStream p; try { p = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Message, PipeOptions.Asynchronous, 0, 0, rights); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
                try { p.BeginWaitForConnection(Come, p); now = p; return; } catch (IOException) { p.Dispose(); Interlocked.Increment(ref Asked); } // came and went before we could look
            }
    }

    // Nothing is read and nothing is said.
    void Come(IAsyncResult r) { var p = (NamedPipeServerStream)r.AsyncState; try { p.EndWaitForConnection(r); Interlocked.Increment(ref Asked); } catch (IOException) { } catch (ObjectDisposedException) { return; } catch (OperationCanceledException) { return; } Next(); Thread.Sleep(300); p.Dispose(); }
    public void Dispose() { lock (rights) { over = true; if (now != null) now.Dispose(); now = null; } }
}

// Sunshine captures the screen and the sound inside the friend's session and sends them out encrypted.
class Sunshine
{
    public static readonly string Exe = Path.Combine(Files.Bin, @"sunshine\sunshine.exe"); static readonly string Conf = Path.Combine(Files.Data, "online.conf"), Apps = Path.Combine(Files.Data, "online.apps.json");
    public const string App = "Second seat"; readonly RemoteConfig c; readonly string name = "seat", password = Handshake.NewPassword(); readonly JavaScriptSerializer json = new JavaScriptSerializer();

    public Sunshine(RemoteConfig c, string state, SecurityIdentifier guest) { this.c = c; Files.Hand(Conf, Text(c, state, Apps), guest); Files.Hand(Apps, "{\"env\":{},\"apps\":[{\"name\":\"" + App + "\",\"image-path\":\"desktop.png\"}]}", guest); }

    // Sunshine counts home addresses as safe: it would not encrypt for them and would show them its settings page. Both are turned off here.
    public static string Text(RemoteConfig c, string state, string apps)
    {
        Func<string, string> path = p => p.Replace('\\', '/');
        var lines = new Dictionary<string, object> { { "sunshine_name", "Second seat" }, { "port", c.port }, { "address_family", "ipv4" }, { "upnp", "disabled" }, { "origin_web_ui_allowed", "pc" }, { "lan_encryption_mode", 2 }, { "wan_encryption_mode", 2 },
            { "capture", "ddx" }, { "packetsize", 1104 }, { "fec_percentage", 30 }, { "max_bitrate", c.mbps * 1000 }, { "install_steam_audio_drivers", "disabled" }, { "system_tray", "disabled" }, { "notify_pre_releases", "disabled" },
            { "controller", c.gamepad ? "enabled" : "disabled" }, { "gamepad", "x360" }, { "gamepad_driver", c.gamepad ? "vigembus" : "none" },
            { "nvenc_opengl_vulkan_on_dxgi", "disabled" }, { "nvenc_latency_over_power", "disabled" }, // these two would change the settings of the graphics driver for the owner too
            { "file_apps", path(apps) } };
        foreach (var f in new[] { "file_state:state.json", "credentials_file:login.json", "log_path:sunshine.log", "pkey:key.pem", "cert:cert.pem" }) lines[f.Split(':')[0]] = path(Path.Combine(state, f.Split(':')[1]));
        return string.Join("\n", lines.Select(l => l.Key + " = " + l.Value)) + "\n";
    }

    public string Arguments { get { return "\"" + Conf + "\""; } }

    // The settings page is locked with a password that nobody needs to know: the service uses it to pass the PIN on.
    public string Login { get { return Arguments + " --creds " + name + " " + password; } }

    object Call(string way, string body)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; // the compiler inside Windows builds for .NET 4.0, which starts with TLS 1.0
        var ask = (HttpWebRequest)WebRequest.Create("https://" + Line.Sunshine + ":" + (c.port + 1) + way); ask.ServerCertificateValidationCallback = (s, cert, chain, e) => true; ask.Proxy = null; ask.AllowAutoRedirect = false; ask.MaximumResponseHeadersLength = 16; ask.Timeout = ask.ReadWriteTimeout = 20000;
        ask.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(name + ":" + password));
        if (body != null) { ask.Method = "POST"; ask.ContentType = "application/json"; var b = Encoding.UTF8.GetBytes(body); using (var to = ask.GetRequestStream()) to.Write(b, 0, b.Length); }
        using (var answer = ask.GetResponse()) using (var from = answer.GetResponseStream()) return json.DeserializeObject(Some(from));
    }

    // Runs under the friend's account, so its answers are not to be trusted: no more than this many bytes.
    static string Some(Stream from) { const int Most = 1 << 16; var b = new byte[Most]; int at = 0, n; while (at < Most && (n = from.Read(b, at, Most - at)) > 0) at += n; if (at == Most) throw new IOException("the answer is too long"); return Encoding.UTF8.GetString(b, 0, at); }

    // The certificate Sunshine shows on the network. The friend's program compares it with the one Moonlight has met, so nobody can stand between them.
    // Asked on the settings page: it shows the same certificate, while the port of the stream first wants one from us.
    public string Seal()
    {
        using (var wire = new TcpClient()) { wire.ReceiveTimeout = wire.SendTimeout = 10000; wire.Connect(Line.Sunshine, c.port + 1); using (var line = new SslStream(wire.GetStream(), false, (s, cert, chain, e) => true)) { line.AuthenticateAsClient("sunshine", null, SslProtocols.Tls12, false); return Handshake.Seal(line.RemoteCertificate.GetRawCertData()); } }
    }

    static object Of(object o, string key) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(key, out v) ? v : null; }

    // The request must come from the address that has just proved the password.
    public static string Pending(object answer, IPAddress who)
    {
        var all = Of(answer, "pairings") as object[]; if (all == null) return null;
        return all.Where(p => { IPAddress a; return IPAddress.TryParse(Of(p, "address") as string ?? "", out a) && (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(who); }).Select(p => Of(p, "id") as string).FirstOrDefault();
    }

    public bool Pair(IPAddress who, string pin, string client)
    {
        if (pin.Length != 4 || pin.Any(x => x < '0' || x > '9')) return false; client = new string(client.Where(x => !char.IsControl(x)).Take(40).ToArray()); if (client.Trim() == "") client = "Friend";
        for (var end = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < end; Thread.Sleep(300))
            try
            {
                var id = Pending(Call("/api/pin", null), who); if (id == null) continue;
                return true.Equals(Of(Call("/api/pin", json.Serialize(new Dictionary<string, string> { { "pairing_id", id }, { "pin", pin }, { "name", client } })), "status"));
            }
            catch (Exception e) { if (!(e is WebException || e is IOException || e is ArgumentException || e is InvalidOperationException)) throw; Files.Note("pairing: " + e.Message); }
        return false;
    }

    public void Forget() { try { Call("/api/clients/unpair-all", "{}"); } catch (Exception e) { if (!(e is WebException || e is IOException || e is ArgumentException || e is InvalidOperationException)) throw; Files.Note("unpairing: " + e.Message); } }
}
