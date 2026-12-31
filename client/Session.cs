using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
#if !NETCOREAPP
using System.Web.Script.Serialization;
#endif

// What the host says about itself. It comes from another PC, so every value is checked before use.
class Welcome
{
    public int Port, Fps, Kbps, Width, Height; public string App, Seal; public bool HasLine; public Version Program;

    public static Welcome Of(string line)
    {
        Dictionary<string, object> d; try { d = Read(line); } catch (ArgumentException) { throw Bad(); } catch (InvalidOperationException) { throw Bad(); } if (d == null) throw Bad();
        Func<string, int, int, int> number = (k, least, most) => { object o; if (!d.TryGetValue(k, out o) || !(o is int) || (int)o < least || (int)o > most) throw Bad(); return (int)o; }; Func<string, string, string> text = (k, form) => { object o; if (!d.TryGetValue(k, out o) || !(o is string) || !Regex.IsMatch((string)o, form)) throw Bad(); return (string)o; };
        var size = text("size", @"\A[1-9]\d{2,3}x[1-9]\d{2,3}\z").Split('x'); return new Welcome { Port = number("port", 1024, 65000), Fps = number("fps", 10, 240), Kbps = number("kbps", 500, 500000), Width = int.Parse(size[0]), Height = int.Parse(size[1]), App = text("app", @"\A[A-Za-z0-9 ]{1,40}\z"), Seal = text("seal", @"\A[0-9a-f]{64}\z"), HasLine = d.ContainsKey("line"), Program = Newer(d) };
    }

#if NETCOREAPP
    // Numbers and words are all that is ever asked for; a number that is too large stays a foreign thing, as on Windows.
    static Dictionary<string, object> Read(string line)
    {
        try { using (var all = System.Text.Json.JsonDocument.Parse(line)) { if (all.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null; var d = new Dictionary<string, object>(); foreach (var p in all.RootElement.EnumerateObject()) { int n; d[p.Name] = p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString() : p.Value.ValueKind == System.Text.Json.JsonValueKind.Number && p.Value.TryGetInt32(out n) ? n : (object)p.Value.ValueKind; } return d; } }
        catch (System.Text.Json.JsonException e) { throw new ArgumentException(e.Message); }
    }
#else
    static Dictionary<string, object> Read(string line) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line); }
#endif

    static Version Newer(Dictionary<string, object> d) { object o; Version v; return d.TryGetValue("program", out o) && o is string && Version.TryParse((string)o, out v) ? v : null; }

    static Refused Bad() { return new Refused("Программы у вас и у друга разных версий. Возьмите у него новую."); }
}

// What happens between the ID and the game. The same for the window on Windows (Connect.cs) and for Linux (..\linux).
partial class Connect
{
#if NETCOREAPP
    static readonly string Home = Lang.Data;
#else
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecondSeat");
#endif
    static string folder = Path.Combine(Home, "moonlight"); static readonly string Last = Path.Combine(Home, "id.txt");
#if NETCOREAPP
    // Its own Moonlight, unpacked, or one the friend has named.
    static readonly string Own = Environment.GetEnvironmentVariable("SECOND_SEAT_MOONLIGHT"); static string Moonlight { get { return string.IsNullOrEmpty(Own) ? Path.Combine(folder, "squashfs-root", "AppRun") : Own; } }
#else
    static string Moonlight { get { return Path.Combine(folder, Package.Moonlight.Main); } }
#endif
    static string Memory { get { return Path.Combine(folder, "Moonlight Game Streaming Project", "Moonlight.ini"); } }
    readonly CancellationTokenSource stop = new CancellationTokenSource();

    // The whole message of the host at once: the first ID and the password are taken out of it. null: it is something else
    public static string[] Message(string text)
    {
        var p = Regex.Match(text, @"(?<![A-Z0-9-])[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}(?![A-Z0-9-])"); var i = Regex.Matches(text, @"(?<!\d)\d{3} ?\d{3} ?\d{3} ?\d{2}(?!\d)").Cast<Match>().Select(m => m.Value).FirstOrDefault(m => SeatId.Address(m) != null); return p.Success && i != null ? new[] { i, p.Value } : null;
    }

    static readonly string Choice = Path.Combine(Home, "past-vpn.txt"), Past = Path.Combine(Home, "SecondSeatDirect.exe");
    static string Chosen { get { try { return File.Exists(Choice) ? File.ReadAllText(Choice).Trim() : ""; } catch (IOException) { return ""; } } }

    // null: nothing goes past the VPN, either because it is not wanted or because Mullvad would not have it
#if !NETCOREAPP
    string Direct(bool vpn)
    {
        if (!vpn || Chosen != "yes") return null; var me = System.Reflection.Assembly.GetExecutingAssembly().Location;
        try { Directory.CreateDirectory(Home); if (!File.Exists(Past) || !File.ReadAllBytes(Past).SequenceEqual(File.ReadAllBytes(me))) File.Copy(me, Past, true); var no = Mullvad.Exclude(Past); if (no == null) return Past; Say(no, true); Thread.Sleep(3500); } catch (IOException e) { Note("past the VPN: " + e.Message); } catch (UnauthorizedAccessException e) { Note("past the VPN: " + e.Message); } catch (System.ComponentModel.Win32Exception e) { Note("past the VPN: " + e.Message); } return null;
    }
#else
    string Direct(bool vpn) { return vpn && Chosen == "yes" && File.Exists(Mullvad.Starter) ? Mullvad.Starter : null; }
#endif

    // What the line did last time, for when something has to be found out.
    static readonly string Journal = Path.Combine(Home, "line.log");
    static void Note(string text) { try { lock (Home) File.AppendAllText(Journal, DateTime.Now.ToString("HH:mm:ss.fff ") + text + "\r\n"); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static Process Start(string arguments) { return Process.Start(new ProcessStartInfo(Moonlight, arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true }); }
    static void End(Process p) { try { if (!p.HasExited) {
#if NETCOREAPP
            p.Kill(true);
#else
            p.Kill();
#endif
            p.WaitForExit(3000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }

    // The certificates of the PCs Moonlight has met. Pairing alone proves only four digits, so they are compared with what the host told us behind the password.
    // Moonlight writes a PC down before it has paired with it, with an empty certificate; such an entry says nothing yet.
    public static List<string> Met(string settings)
    {
        return Regex.Matches(settings, @"srvcert\s*=[^\r\n]*?-----BEGIN CERTIFICATE-----([^\r\n]*?)-----END CERTIFICATE-----").Cast<Match>().Select(m => Regex.Replace(m.Groups[1].Value.Replace(@"\n", "").Replace(@"\r", ""), @"[^A-Za-z0-9+/=]", "")).Where(c => c != "").Select(c => { try { return Handshake.Seal(Convert.FromBase64String(c)); } catch (FormatException) { return "damaged"; } }).Distinct().ToList();
    }

    static List<string> Remembered() { try { return File.Exists(Memory) ? Met(File.ReadAllText(Memory)) : new List<string>(); } catch (IOException) { return new List<string>(); } }
    // Moonlight looks for PCs by itself and tries every address it has ever seen, so it could go past the line. It is given one address and told not to look around.
    public static string Aim(string settings, string at, int port)
    {
        var lines = Regex.Split(settings, "\r?\n").Where(l => !Regex.IsMatch(l, @"\Amdns=", RegexOptions.IgnoreCase)).ToList(); int general = lines.IndexOf("[General]"); if (general < 0) { lines.Insert(0, "[General]"); general = 0; } lines.Insert(general + 1, "mdns=false");
        for (int i = 0; i < lines.Count; i++) { var m = Regex.Match(lines[i], @"\A(\d+\\)(local|remote|ipv6|manual)(address|port)=", RegexOptions.IgnoreCase); if (m.Success) lines[i] = m.Value + (m.Groups[2].Value.ToLowerInvariant() == "manual" ? m.Groups[3].Value.ToLowerInvariant() == "port" ? port.ToString() : at : m.Groups[3].Value.ToLowerInvariant() == "port" ? "0" : ""); } return string.Join("\r\n", lines);
    }
    static void Aim(string at, int port) { try { Directory.CreateDirectory(Path.GetDirectoryName(Memory)); File.WriteAllText(Memory, Aim(File.Exists(Memory) ? File.ReadAllText(Memory) : "", at, port)); } catch (IOException e) { Note("aim: " + e.Message); } catch (UnauthorizedAccessException e) { Note("aim: " + e.Message); } }

    static void Forget() { try { if (File.Exists(Memory)) File.Delete(Memory); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    public static string Stream(string where, Welcome h) { return "stream " + where + " \"" + h.App + "\" --resolution " + h.Width + "x" + h.Height + " --fps " + h.Fps + " --bitrate " + h.Kbps + " --display-mode " + Screen + " --no-vsync --no-frame-pacing --capture-system-keys always --no-absolute-mouse --no-game-optimization --no-audio-on-host --no-quit-after"; }

    // Only for the tests: stops before the picture.
    public bool OnlyMeet = false; public static string Screen = "borderless";

    void Session(IPAddress host, string secret)
    {
        Road road = null; try { using (var line = new Caller(host, Handshake.Door, secret)) Stay(host, line, ref road); } finally { if (road != null) road.Dispose(); }
    }

    void Stay(IPAddress host, Caller line, ref Road shared)
    {
        var h = Welcome.Of(line.Welcome); bool gone = false; Road road = null; int kbps = h.Kbps; var known = Remembered(); if (known.Any(k => k != h.Seal)) { Forget(); known.Clear(); } if (Renew(line, h)) return; if (h.Program != null && h.Program >= new Version(0, 9)) line.Ask("language " + Lang.Now); // the friend's desktop over there speaks the same language
        // The line has to stay alive: when it drops, the host closes the ports behind us. While a question is being answered the other thread waits its turn.
        var beat = new Thread(() => { try { while (!stop.IsCancellationRequested) { Thread.Sleep(4000); var r = Volatile.Read(ref road); var say = "."; if (r != null) lock (r.Line.Now) say = ". " + Math.Min(99999, r.Line.Now.Ping) + " " + Math.Min(100, r.Line.Now.Lost) + " " + Volatile.Read(ref kbps) + " " + r.Line.Now.Way; if (line.Ask(say) == null) break; } } catch (Exception) { } Volatile.Write(ref gone, true); }) { IsBackground = true }; beat.Start(); Func<bool> over = () => Volatile.Read(ref gone) || stop.IsCancellationRequested;

        // Whether the host still knows us is asked in the old way while the short one is being looked for.
        Thread asking = null; bool welcome = false; if (known.Count > 0) { Aim(host.ToString(), h.Port); asking = new Thread(() => { using (var list = Start("list " + host + (h.Port == 47989 ? "" : ":" + h.Port))) { for (int i = 0; i < 200 && !list.WaitForExit(100) && !over(); i++) { } Volatile.Write(ref welcome, list.HasExited && list.ExitCode == 0); End(list); } }) { IsBackground = true }; asking.Start(); }
        if (h.HasLine) { Say("Ищу самую короткую дорогу", false); try { File.Delete(Journal); } catch (IOException) { } catch (UnauthorizedAccessException) { } bool vpn = false; try { vpn = Mullvad.Connected; } catch (System.ComponentModel.Win32Exception) { } var found = Road.Find(host, h, line.Ask, Direct(vpn), vpn, Note, Path.Combine(Home, "road.txt")); shared = found; Volatile.Write(ref road, found); }
        var at = road == null ? host.ToString() : "127.0.0.1"; var where = at + (h.Port == 47989 ? "" : ":" + h.Port);
        if (asking != null) { asking.Join(); if (!Volatile.Read(ref welcome)) known.Clear(); }
        if (known.Count == 0 && !over())
        {
            // Moonlight 6.2 cuts its key short when there happens to be a zero in it, and then takes the right digits for wrong ones: one introduction in sixteen.
            // The next try has other numbers.
            Say("Первый вход, знакомлю компьютеры", false); for (int go = 0; go < 3 && !over(); go++)
            {
                Forget(); Aim(at, h.Port); var pin = (BitConverter.ToUInt32(Handshake.Random(4), 0) % 10000).ToString("D4");
                using (var pair = Start("pair " + where + " --pin " + pin))
                {
                    var answer = line.Ask("pair " + pin + " " + Environment.MachineName); for (int i = 0; answer == "paired" && i < 100 && Remembered().Count == 0 && !over(); i++) Thread.Sleep(100); End(pair); if (answer != "paired") throw new Refused("Компьютеры не смогли познакомиться. Попробуйте ещё раз.");
                }
                if (Remembered().Count > 0) break; Note("Moonlight has not taken the digits, once more");
            }
            var met = Remembered(); if (met.Count != 1 || met[0] != h.Seal) { Forget(); throw new Refused(met.Count == 0 ? "Moonlight не запомнил этот компьютер. Попробуйте ещё раз." : "Кто-то в сети выдаёт себя за компьютер друга. Подключение остановлено."); }
        }
        if (OnlyMeet) return; if (road != null && road.Through > 0) Volatile.Write(ref kbps, Tune.Bitrate(road.Through, h.Kbps));

        // Goes round again only when the picture turned out to be too much for the internet.
        for (int tries = 0; !over(); tries++)
        {
            var now = new Welcome { App = h.App, Width = h.Width, Height = h.Height, Fps = h.Fps, Kbps = kbps }; int far = 0; if (road != null) lock (road.Line.Now) far = road.Line.Now.Ping; double mid, slow, part; if (road != null && far == 0 && road.Line.Best.Known(out mid, out slow, out part)) far = (int)mid; if (road != null) { Tune.Picture(kbps, ref now.Width, ref now.Height, ref now.Fps); now.Kbps = Tune.Enough(kbps, now.Height, now.Fps, far); Volatile.Write(ref kbps, now.Kbps); } string how = ""; int usual = 0; Aim(at, h.Port); if (road != null) lock (road.Line.Now) { usual = road.Line.Now.Ping; how = road.Line.Now.Way == "" ? road.Line.Best.Name : road.Line.Now.Way; }
            var words = "Игра открыта. Выйти: Ctrl + Alt + Shift + Q" + (road == null ? "" : "\r\n" + char.ToUpper(how.Length > 0 ? how[0] : ' ') + (how.Length > 0 ? how.Substring(1) : "") + ", картинка " + now.Height + "p, " + (kbps / 1000.0).ToString("0.#") + " Мбит/с"); Say(words, false); Note(Stream(where, now)); bool less = false; int bad = 0; long second = 0;
            using (var game = Start(Stream(where, now)))
                while (!game.WaitForExit(250))
                {
                    if (over()) { End(game); break; } if (road == null || ++second % 4 != 0) continue; int ping, lost; lock (road.Line.Now) { ping = road.Line.Now.Ping; lost = road.Line.Now.Lost; } if (second < 40) usual = usual == 0 ? ping : Math.Min(usual, Math.Max(1, ping));
                    if (!road.Line.Alive) { Note("the line is dead"); End(game); throw new Refused("Связь пропала. Нажмите «Играть» ещё раз: игра у друга ещё открыта."); }
                    bad = Math.Max(0, bad + Tune.Bad(lost, ping, usual)); if (bad >= 12 && tries < 3 && kbps > 2000) { Note("too much for the way: lost " + lost + "%, " + ping + " ms, usually " + usual); less = true; End(game); break; }
                }
            if (!less) break; Volatile.Write(ref kbps, Math.Max(1800, kbps * 6 / 10)); new Memo { Seal = h.Seal, Way = how, Through = (int)((kbps + 300) / 0.58), Ping = usual, When = DateTime.UtcNow }.Save(Path.Combine(Home, "road.txt")); Say("Интернет просел, уменьшаю картинку", false); Thread.Sleep(700);
        }
        if (Volatile.Read(ref gone) && !stop.IsCancellationRequested) throw new Refused("Хозяин отключил вас или пропала сеть.");
    }
}
