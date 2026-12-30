using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

// What the host says about itself. It comes from another PC, so every value is checked before use.
class Welcome
{
    public int Port, Fps, Kbps, Width, Height; public string App, Seal; public bool HasLine; public Version Program;

    public static Welcome Of(string line)
    {
        Dictionary<string, object> d; try { d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line); } catch (ArgumentException) { throw Bad(); } catch (InvalidOperationException) { throw Bad(); } if (d == null) throw Bad();
        Func<string, int, int, int> number = (k, least, most) => { object o; if (!d.TryGetValue(k, out o) || !(o is int) || (int)o < least || (int)o > most) throw Bad(); return (int)o; }; Func<string, string, string> text = (k, form) => { object o; if (!d.TryGetValue(k, out o) || !(o is string) || !Regex.IsMatch((string)o, form)) throw Bad(); return (string)o; };
        var size = text("size", @"\A[1-9]\d{2,3}x[1-9]\d{2,3}\z").Split('x'); return new Welcome { Port = number("port", 1024, 65000), Fps = number("fps", 10, 240), Kbps = number("kbps", 500, 500000), Width = int.Parse(size[0]), Height = int.Parse(size[1]), App = text("app", @"\A[A-Za-z0-9 ]{1,40}\z"), Seal = text("seal", @"\A[0-9a-f]{64}\z"), HasLine = d.ContainsKey("line"), Program = Newer(d) };
    }

    static Version Newer(Dictionary<string, object> d) { object o; Version v; return d.TryGetValue("program", out o) && o is string && Version.TryParse((string)o, out v) ? v : null; }

    static Refused Bad() { return new Refused("Программы у вас и у друга разных версий. Возьмите у него новую."); }
}

// The friend's program: an ID, a password, a button. Pairing with Moonlight happens by itself.
class Connect
{
    static string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SecondSeat\moonlight"); static readonly string Last = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SecondSeat\id.txt");
    static string Moonlight { get { return Path.Combine(folder, "Moonlight.exe"); } } static string Memory { get { return Path.Combine(folder, @"Moonlight Game Streaming Project\Moonlight.ini"); } }
    readonly Window w = Look.Window("Connect.xaml"); readonly TextBox id, password; readonly CancellationTokenSource stop = new CancellationTokenSource(); Task bringing; bool shaping;

    public Connect()
    {
        id = w.Find<TextBox>("Id"); password = w.Find<TextBox>("Password"); w.Find<Button>("Go").Click += async (s, e) => await Play(); Look.Tongues(w.Find<StackPanel>("Tongue")); Lang.Changed += () => { ShowRoad(); Say(last, wrong); }; w.Closing += (s, e) => stop.Cancel(); id.TextChanged += (s, e) => Shape(id, 11, IdShape); password.TextChanged += (s, e) => Shape(password, 12, PasswordShape); w.Find<Button>("Road").Click += (s, e) => { Decide(true); ShowRoad(); }; ShowRoad();
        foreach (var box in new[] { id, password }) DataObject.AddPastingHandler(box, Paste); w.Loaded += async (s, e) => { try { if (File.Exists(Last)) id.Text = File.ReadAllText(Last); } catch (IOException) { } catch (UnauthorizedAccessException) { } (id.Text == "" ? id : password).Focus(); await Guard(Prepare); };
    }

    public Window Window { get { return w; } }

    static string IdShape(string raw) { var d = new string(raw.Where(c => c >= '0' && c <= '9').ToArray()); return string.Join(" ", Enumerable.Range(0, (d.Length + 2) / 3).Select(i => d.Substring(i * 3, Math.Min(3, d.Length - i * 3)))); }
    static string PasswordShape(string raw) { var d = new string(raw.ToUpperInvariant().Where(c => c >= 'A' && c <= 'Z' || c >= '0' && c <= '9').ToArray()); return string.Join("-", Enumerable.Range(0, (d.Length + 3) / 4).Select(i => d.Substring(i * 4, Math.Min(4, d.Length - i * 4)))); }

    // Puts the gaps where they belong while the friend is typing, and leaves the cursor after the same letter.
    void Shape(TextBox box, int most, Func<string, string> shape)
    {
        if (shaping) return; shaping = true; try { Func<char, bool> counts = char.IsLetterOrDigit; int before = box.Text.Take(box.CaretIndex).Count(counts); var now = shape(box.Text); while (now.Count(counts) > most) now = now.Substring(0, now.Length - 1); if (now != box.Text) { box.Text = now; int at = 0; while (at < now.Length && before > 0) if (counts(now[at++])) before--; box.CaretIndex = at; } } finally { shaping = false; }
    }

    // The whole message of the host at once: the first ID and the password are taken out of it. null: it is something else
    public static string[] Message(string text)
    {
        var p = Regex.Match(text, @"(?<![A-Z0-9-])[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}(?![A-Z0-9-])"); var i = Regex.Matches(text, @"(?<!\d)\d{3} ?\d{3} ?\d{3} ?\d{2}(?!\d)").Cast<Match>().Select(m => m.Value).FirstOrDefault(m => SeatId.Address(m) != null); return p.Success && i != null ? new[] { i, p.Value } : null;
    }

    void Paste(object sender, DataObjectPastingEventArgs e) { var text = e.DataObject.GetData(DataFormats.UnicodeText) as string; var both = text == null ? null : Message(text); if (both == null) return; e.CancelCommand(); id.Text = both[0]; password.Text = both[1]; if (Regex.Matches(text, "ID:").Count > 1) Say("В сообщении несколько ID, взят первый. Если не подключится, впишите ID вашей общей сети.", false); }

    string last = ""; bool wrong;
    void Say(string text, bool bad) { if (!w.Dispatcher.CheckAccess()) { w.Dispatcher.BeginInvoke((Action)(() => Say(text, bad))); return; } last = text; wrong = bad; var said = w.Find<TextBlock>("Said"); said.Text = Lang.T(text); said.Foreground = Look.Brush(bad ? "Danger" : "Muted"); }

    // Begins as soon as the window opens, while the ID and the password are being typed.
    async Task Prepare()
    {
        if (Fetch.Here(Package.Moonlight, folder)) return; var bar = w.Find<ProgressBar>("Bar");
        if (bringing == null || bringing.IsFaulted) { Say("Первый запуск: скачиваю Moonlight, 37 МБ", false); bringing = Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(folder)); Fetch.Bring(Package.Moonlight, folder, n => w.Dispatcher.BeginInvoke((Action)(() => { bar.Visibility = Visibility.Visible; bar.Value = Math.Min(100, n); }))); }); }
        try { await bringing; Say("Всё готово.", false); } finally { bar.Visibility = Visibility.Hidden; }
    }

    // One question, one click: the new version comes from the host, and only when it carries the right signature. true: it has taken over from here
    bool Renew(Caller line, Welcome h)
    {
        var mine = Update.Mine; if (h.Program == null || h.Program <= mine) return false; var skip = Path.Combine(Home, "skip.txt"); try { if (File.Exists(skip) && File.ReadAllText(skip) == h.Program.ToString()) return false; } catch (IOException) { }
        var said = (int)w.Dispatcher.Invoke((Func<int>)(() => Look.Ask(w, "Обновить программу?", "У друга версия " + h.Program.ToString(3) + ", у вас " + mine.ToString(3) + ". Новая придёт прямо от него, это пара секунд. Потом игра откроется сама.", "Обновить", null, "Не сейчас"))); if (said != 1) { try { Directory.CreateDirectory(Home); File.WriteAllText(skip, h.Program.ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { } return false; }
        Say("Обновляю программу", false); var p = line.Program(); if (p == null) { Note("the host has no program to give"); return false; } if (!Update.Genuine(p[0], p[1])) { Say("Обновление не подписано как надо, поэтому не установлено. Возьмите новый файл у друга.", true); Thread.Sleep(3500); return false; } var v = Update.Of(p[0]); if (v == null || v <= mine) { Note("not newer: " + v); return false; }
        var there = Update.Replace(Update.Me, p[0], Home); string[] words = null; w.Dispatcher.Invoke((Action)(() => words = new[] { id.Text, password.Text })); if (Restart != null) { Restart(there); return true; }
        var next = Process.Start(new ProcessStartInfo(there, "updated") { UseShellExecute = false, RedirectStandardInput = true }); next.StandardInput.WriteLine(words[0]); next.StandardInput.WriteLine(words[1]); next.StandardInput.Close(); w.Dispatcher.BeginInvoke((Action)(() => w.Close())); return true;
    }

    // For the tests, which do not want a second window.
    public Action<string> Restart = null;

    // The new version goes on where the old one has stopped.
    public void Resume(string number, string word)
    {
        w.ContentRendered += async (s, e) => { id.Text = number ?? ""; password.Text = word ?? ""; await Play(); }; var old = System.Reflection.Assembly.GetExecutingAssembly().Location + ".old"; Task.Run(() => { for (int i = 0; i < 30 && File.Exists(old); i++) { try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } Thread.Sleep(500); } });
    }

    async Task Guard(Func<Task> work)
    {
        try { await work(); } catch (Refused e) { Say(e.Message, true); }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException || e is ObjectDisposedException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; Say(e is IOException && bringing != null && bringing.IsFaulted ? e.Message : "Связь оборвалась: " + e.Message, true); }
    }

    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecondSeat"); static readonly string Choice = Path.Combine(Home, "past-vpn.txt"), Past = Path.Combine(Home, "SecondSeatDirect.exe");
    static string Chosen { get { try { return File.Exists(Choice) ? File.ReadAllText(Choice).Trim() : ""; } catch (IOException) { return ""; } } }
    void ShowRoad() { var b = w.Find<Button>("Road"); b.Visibility = Mullvad.Here ? Visibility.Visible : Visibility.Collapsed; b.Content = Lang.T(Chosen == "yes" ? "Игра идёт мимо Mullvad. Изменить" : "Игра идёт через Mullvad. Изменить"); }

    // The friend decides, once, and can change it at any time.
    void Decide(bool again)
    {
        if (!Mullvad.Here || !again && Chosen != "") return; var said = Look.Ask(w, "Пустить игру мимо Mullvad?", "Так задержка обычно меньше: данные не делают крюк через сервер VPN. Мимо пойдёт только сама игра, зашифрованная. Всё остальное останется в Mullvad.\r\n\r\nНо хозяин игры увидит ваш настоящий адрес, а ваш провайдер увидит, что вы обмениваетесь данными с его адресом. Если это для вас важно, оставьте игру в Mullvad.", "Мимо Mullvad", "Через Mullvad", null); if (said == 0) return;
        try { Directory.CreateDirectory(Home); if (said == 2) Mullvad.Include(Past); File.WriteAllText(Choice, said == 1 ? "yes" : "no"); } catch (IOException e) { Say(e.Message, true); } catch (UnauthorizedAccessException e) { Say(e.Message, true); } catch (System.ComponentModel.Win32Exception e) { Say(e.Message, true); }
    }

    // null: nothing goes past the VPN, either because it is not wanted or because Mullvad would not have it
    string Direct(bool vpn)
    {
        if (!vpn || Chosen != "yes") return null; var me = System.Reflection.Assembly.GetExecutingAssembly().Location;
        try { Directory.CreateDirectory(Home); if (!File.Exists(Past) || !File.ReadAllBytes(Past).SequenceEqual(File.ReadAllBytes(me))) File.Copy(me, Past, true); var no = Mullvad.Exclude(Past); if (no == null) return Past; Say(no, true); Thread.Sleep(3500); } catch (IOException e) { Note("past the VPN: " + e.Message); } catch (UnauthorizedAccessException e) { Note("past the VPN: " + e.Message); } catch (System.ComponentModel.Win32Exception e) { Note("past the VPN: " + e.Message); } return null;
    }

    // What the line did last time, for when something has to be found out.
    static readonly string Journal = Path.Combine(Home, "line.log");
    static void Note(string text) { try { lock (Home) File.AppendAllText(Journal, DateTime.Now.ToString("HH:mm:ss.fff ") + text + "\r\n"); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    async Task Play()
    {
        var host = SeatId.Address(id.Text); if (host == null) { Say(id.Text == "" ? "Введите ID." : "В ID ошибка. Это 11 цифр, проверьте их.", true); id.Focus(); return; } if (password.Text.Count(char.IsLetterOrDigit) != 12) { Say("В пароле 12 букв и цифр.", true); password.Focus(); return; }
        if (Mullvad.Here && Chosen == "") { Decide(false); ShowRoad(); } var secret = password.Text; var go = w.Find<Button>("Go"); go.IsEnabled = id.IsEnabled = password.IsEnabled = w.Find<Button>("Road").IsEnabled = false;
        await Guard(async () => { await Prepare(); Say("Подключаюсь", false); try { File.WriteAllText(Last, id.Text); } catch (IOException) { } catch (UnauthorizedAccessException) { } await Task.Run(() => Session(host, secret)); Say("Игра закончена.", false); }); go.IsEnabled = id.IsEnabled = password.IsEnabled = w.Find<Button>("Road").IsEnabled = true;
    }

    static Process Start(string arguments) { return Process.Start(new ProcessStartInfo(Moonlight, arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true }); }
    static void End(Process p) { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }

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
            Forget(); Aim(at, h.Port); Say("Первый вход, знакомлю компьютеры", false); var pin = (BitConverter.ToUInt32(Handshake.Random(4), 0) % 10000).ToString("D4");
            using (var pair = Start("pair " + where + " --pin " + pin))
            {
                var answer = line.Ask("pair " + pin + " " + Environment.MachineName); for (int i = 0; answer == "paired" && i < 100 && Remembered().Count == 0; i++) Thread.Sleep(100); End(pair); if (answer != "paired") throw new Refused("Компьютеры не смогли познакомиться. Попробуйте ещё раз.");
            }
            var met = Remembered(); if (met.Count != 1 || met[0] != h.Seal) { Forget(); throw new Refused(met.Count == 0 ? "Moonlight не запомнил этот компьютер. Попробуйте ещё раз." : "Кто-то в сети выдаёт себя за компьютер друга. Подключение остановлено."); }
        }
        if (OnlyMeet) return; if (road != null && road.Through > 0) Volatile.Write(ref kbps, Tune.Bitrate(road.Through, h.Kbps));

        // Goes round again only when the picture turned out to be too much for the internet.
        for (int tries = 0; !over(); tries++)
        {
            var now = new Welcome { App = h.App, Width = h.Width, Height = h.Height, Fps = h.Fps, Kbps = kbps }; if (road != null) Tune.Picture(kbps, ref now.Width, ref now.Height, ref now.Fps); string how = ""; int usual = 0; Aim(at, h.Port); if (road != null) lock (road.Line.Now) { usual = road.Line.Now.Ping; how = road.Line.Now.Way; }
            var words = "Игра открыта. Выйти: Ctrl + Alt + Shift + Q" + (road == null ? "" : "\r\n" + char.ToUpper(how.Length > 0 ? how[0] : ' ') + (how.Length > 0 ? how.Substring(1) : "") + ", картинка " + now.Height + "p, " + (kbps / 1000.0).ToString("0.#") + " Мбит/с"); Say(words, false); Note(Stream(where, now)); bool less = false; int bad = 0; long second = 0;
            using (var game = Start(Stream(where, now)))
                while (!game.WaitForExit(250))
                {
                    if (over()) { End(game); break; } if (road == null || ++second % 4 != 0) continue; int ping, lost; lock (road.Line.Now) { ping = road.Line.Now.Ping; lost = road.Line.Now.Lost; } if (second < 40) usual = usual == 0 ? ping : Math.Min(usual, Math.Max(1, ping));
                    if (!road.Line.Alive) { Note("the line is dead"); End(game); throw new Refused("Связь пропала. Нажмите «Играть» ещё раз: игра у друга ещё открыта."); }
                    bad = lost >= 7 || ping > usual * 2 + 80 ? bad + 1 : Math.Max(0, bad - 1); if (bad >= 9 && tries < 3 && kbps > 2000) { Note("too much for the way: lost " + lost + "%, " + ping + " ms, usually " + usual); less = true; End(game); break; }
                }
            if (!less) break; Volatile.Write(ref kbps, Math.Max(1800, kbps * 6 / 10)); new Memo { Seal = h.Seal, Way = how, Through = (int)((kbps + 300) / 0.62), Ping = usual, When = DateTime.UtcNow }.Save(Path.Combine(Home, "road.txt")); Say("Интернет просел, уменьшаю картинку", false); Thread.Sleep(700);
        }
        if (Volatile.Read(ref gone) && !stop.IsCancellationRequested) throw new Refused("Хозяин отключил вас или пропала сеть.");
    }
}
