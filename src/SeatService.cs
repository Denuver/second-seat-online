using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

class SeatConfig { public string user, monitor, size, sound, hold; public int scale = 100; public string tune = ""; public string[] devices, games; public RemoteConfig remote; public bool OwnSound { get { return !Regex.IsMatch(tune ?? "", @"\bear=0\b"); } } }
class Setting { public string path, name; public int? value; }
class Changed { public List<string> devices = new List<string>(); public List<Setting> settings = new List<Setting>(); public bool children, remote; public int boot; public uint session, owner; }

static class Files
{
    public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Seat"), Log = Path.Combine(Data, "log"), Bin = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string changed = Path.Combine(Data, "changed.json");
    static readonly JavaScriptSerializer json = new JavaScriptSerializer();

    public static SeatConfig Config() { return json.Deserialize<SeatConfig>(File.ReadAllText(Path.Combine(Data, "seat.json"))); }
    public static string Password() { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(Data, "secret")), null, DataProtectionScope.LocalMachine)); }
    static string Access { get { return Path.Combine(Data, "access"); } }
    // What the friend types in. Readable only by the service and administrators; the owner sees it in the panel.
    public static string FriendPassword(bool fresh)
    {
        if (!fresh && File.Exists(Access)) try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Access), null, DataProtectionScope.LocalMachine)); } catch (CryptographicException) { } // damaged: a new one
        var password = Handshake.NewPassword(); Lock(Access, password); return password;
    }

    public static void Lock(string path, string text)
    {
        var only = new FileSecurity(); only.SetAccessRuleProtection(true, false); foreach (var who in new[] { "S-1-5-18", "S-1-5-32-544" }) only.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who), FileSystemRights.FullControl, AccessControlType.Allow));
        File.Delete(path); var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.LocalMachine);
        using (var f = new FileStream(path, FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, only)) f.Write(bytes, 0, bytes.Length);
    }

    public static Changed Changed() { return File.Exists(changed) ? json.Deserialize<Changed>(File.ReadAllText(changed)) : null; }
    public static void Forget() { File.Delete(changed); }

    public static void Remember(Changed what)
    {
        var bytes = Encoding.UTF8.GetBytes(json.Serialize(what)); var fresh = changed + ".new";
        using (var f = File.Create(fresh)) { f.Write(bytes, 0, bytes.Length); f.Flush(true); }
        if (File.Exists(changed)) File.Replace(fresh, changed, null); else File.Move(fresh, changed);
    }

    public static void Note(string text)
    {
        lock (json)
        {
            var log = Path.Combine(Data, "service.log"); const long Most = 4 << 20; var about = new FileInfo(log); if (about.Exists && about.Length > Most) { var old = log + ".old"; File.Delete(old); File.Move(log, old); }
            File.AppendAllText(log, DateTime.Now.ToString("dd.MM HH:mm:ss.fff ") + text.Replace("\r", " ").Replace("\n", " | ") + "\r\n");
        }
    }

    // A file of ours that this one account may read and nobody else.
    public static void Hand(string path, string text, SecurityIdentifier reader)
    {
        File.WriteAllText(path, text, new UTF8Encoding(false)); var s = File.GetAccessControl(path); s.PurgeAccessRules(reader); s.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.Read, AccessControlType.Allow)); File.SetAccessControl(path, s);
    }
}

class Link
{
    readonly NamedPipeServerStream pipe; readonly Child process; readonly StreamWriter to; readonly StreamReader from;
    volatile string problem; long session = -1; volatile bool lost;

    public Link(uint owner)
    {
        var name = "seat-link-" + Guid.NewGuid().ToString("N"); pipe = Pipes.Create(name, Session.User(owner));
        process = Session.Start(owner, Files.Bin + "Seat.exe", "link " + name + " \"" + Files.Log + "\"");
        var came = pipe.BeginWaitForConnection(null, null); if (!came.AsyncWaitHandle.WaitOne(15000)) { process.Kill(); throw new Exception("The link process did not start"); }
        pipe.EndWaitForConnection(came); if (Pipes.ProcessOf(pipe) != process.Pid) throw new Exception("Another program answered instead of the link process");
        to = Pipes.Writer(pipe); from = Pipes.Reader(pipe);
    }

    public void Connect(SeatConfig seat, string password)
    {
        to.WriteLine(new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "user", seat.user }, { "password", password }, { "size", seat.size }, { "scale", seat.scale }, { "sound", seat.sound ?? "" }, { "tune", seat.tune ?? "" } }));
        new Thread(() =>
        {
            try
            {
                string line; while ((line = from.ReadLine()) != null)
                    if (line.StartsWith("session ")) Interlocked.Exchange(ref session, long.Parse(line.Substring(8)));
                    else if (line.StartsWith("error ")) problem = line.Substring(6);
                    else if (line.StartsWith("lost")) lost = true;
            }
            catch (IOException) { } catch (ObjectDisposedException) { }
            lost = true;
        }) { IsBackground = true }.Start();
    }

    public void Tell(string what) { try { to.WriteLine(what); } catch (IOException) { } }
    public bool Lost { get { return lost || !process.Alive; } }
    public string Problem { get { return problem; } }
    public uint? Inside { get { var id = Interlocked.Read(ref session); return id < 0 ? (uint?)null : (uint)id; } }
    public void Close() { process.Kill(); pipe.Dispose(); }
}

class Kept
{
    readonly uint session; readonly string exe, arguments; readonly bool hidden; readonly Action<Child> born; Child process; DateTime next;
    public Kept(uint session, string exe, string arguments, bool hidden = false, Action<Child> born = null) { this.session = session; this.exe = exe; this.arguments = arguments; this.hidden = hidden; this.born = born; Start(); }

    void Start() { process = Session.Start(session, Files.Bin + exe, arguments, hidden); if (born != null) born(process); Files.Note(exe + " pid " + process.Pid + " in session " + session); next = DateTime.MinValue; }

    public void Check()
    {
        if (process.Alive) return;
        if (next == DateTime.MinValue) { Files.Note(exe + " pid " + process.Pid + " ended"); next = DateTime.UtcNow.AddSeconds(1); }
        else if (DateTime.UtcNow >= next) Start();
    }

    public void Kill() { process.Kill(); }
}

class Seat
{
    const string Frames = @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations", Prompts = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", Forever = "2592000";
    static readonly Setting[] Wanted = { new Setting { path = Frames, name = "DWMFRAMEINTERVAL", value = 15 }, new Setting { path = Prompts, name = "PromptOnSecureDesktop", value = 0 } };

    readonly Board board; readonly AutoResetEvent wake = new AutoResetEvent(false); readonly List<Kept> kept = new List<Kept>();
    readonly Queue<string> asked = new Queue<string>(); volatile bool stopping; uint owner, inside; Link link; bool open; DateTime returned, knocked; int knocks;
    RemoteConfig online; SeatGate gate; SecurityIdentifier friend; string seal, picture; LineHost shortcut; Watch watch; Sunshine sun; Kept stream, eyes; string room, warning = ""; DateTime told; long left; Moat moat; NoDriver nodriver; Pads pads; TwoSteams steams; HashSet<string> capped = new HashSet<string>(StringComparer.OrdinalIgnoreCase); string frameless = ""; readonly JavaScriptSerializer json = new JavaScriptSerializer();

    public Seat(Board board) { this.board = board; }

    public void Command(string what, uint session)
    {
        if (what != "open" && what != "close" && !Regex.IsMatch(what, @"^(test( load \d{1,4})?|see|kick|pause|resume|stop|password|games)$")) return;
        Files.Note(what + " asked from session " + session); lock (asked) { if (asked.Count >= 32) return; if (what == "open") owner = session; asked.Enqueue(what); if (what == "close") Walk.Stop = true; } wake.Set();
    }

    public void Stop() { stopping = true; wake.Set(); }

    string Asked() { lock (asked) return asked.Count == 0 ? null : asked.Dequeue(); }
    // Closing goes before everything that was asked earlier.
    bool Cancelled() { lock (asked) { if (!asked.Contains("close")) return false; asked.Clear(); return true; } }

    public void Run()
    {
        Guard(() => { foreach (var name in new[] { "SeatInput", "seatview" }) foreach (var p in Process.GetProcessesByName(name)) p.Kill(); Restore(); Uncap(); });
        while (!stopping)
        {
            var now = Asked(); if (now == null) { wake.WaitOne(500); now = Asked(); } if (Cancelled()) now = "close";
            if (now == "see" && open) { link.Tell("see"); now = null; }
            if (now == "open" && !open) Guard(Open);
            else if (now == "close") Guard(() => Close(""));
            else if (now != null && now.StartsWith("test") && open) Guard(() => Test(now));
            else if (now != null && Friends(now)) { }
            else if (open) Guard(Check);
            try { Publish(); } catch (Exception e) { Files.Note("report: " + e.Message); }
        }
        if (open) Guard(() => Close(""));
    }

    void Guard(Action work)
    {
        try { work(); }
        catch (Exception e)
        {
            var cancelled = e is OperationCanceledException; Files.Note(cancelled ? "cancelled" : "FAILED " + e); var text = cancelled ? "" : e.Message;
            try { Close(text); } catch (Exception worse) { Files.Note("FAILED to close: " + worse); text = worse.Message; }
            board.Show(text == "" ? Phase.Closed : Phase.Failed, text);
        }
    }

    void Until(Func<bool> ready, int seconds, string otherwise)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!ready())
        {
            if (stopping || Cancelled()) throw new OperationCanceledException();
            if (link.Problem != null) throw new Exception(link.Problem);
            if (link.Lost) throw new Exception(otherwise + ": the connection to the seat was lost");
            if (DateTime.UtcNow > end) throw new Exception(otherwise + " within " + seconds + " s");
            Thread.Sleep(100);
        }
    }

    // With the owner's rights and not with ours: in a folder they may change, a link could lead anywhere.
    void Tidy() { Session.As(owner, () => { foreach (var old in Directory.GetFiles(Files.Log, "*.log")) try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } return 0; }); }

    void Step(string text) { Files.Note(text); board.Show(Phase.Opening, text); }

    void Open()
    {
        if (Files.Changed() != null) Restore();
        var seat = Files.Config(); if (seat.remote != null) { OpenOnline(seat); return; }
        Step("Looking for the monitor"); var who = (SecurityIdentifier)new NTAccount(Environment.MachineName, seat.user).Translate(typeof(SecurityIdentifier));
        Tidy();
        link = new Link(owner);

        var changed = new Changed { owner = owner, children = Session.ChildrenAllowed, boot = Boot(), devices = seat.devices.ToList(), settings = Wanted.Select(s => new Setting { path = s.path, name = s.name, value = Current(s) }).ToList() };
        Files.Remember(changed); foreach (var s in Wanted) Apply(s);
        Session.ChildrenAllowed = true;
        const int NotFound = 3; var answer = Arrange("apart", owner, seat.monitor); if (answer != 0) throw new Exception(answer == NotFound ? "Monitor " + seat.monitor + " not found. Is it on?" : "Windows did not give up monitor " + seat.monitor);

        Step("Signing in as " + seat.user); Session.AllowUnlock(who); WakeRemoteDesktop(); link.Connect(seat, Files.Password());
        Until(() => link.Inside != null, 60, "Windows did not let " + seat.user + " in");
        inside = link.Inside.Value; Until(() => Session.User(inside) != null, 20, seat.user + " did not finish signing in");
        if (Session.User(inside) != who) throw new Exception("The wrong user is in the second seat");
        changed.session = inside; Files.Remember(changed);

        Step("Waiting for the desktop"); Until(() => Process.GetProcessesByName("explorer").Any(p => p.SessionId == inside), 120, "The desktop did not appear. If " + seat.user + " has never signed in on this PC, do it once the normal way and sign out");
        Step("Taking the mouse and keyboard"); foreach (var d in seat.devices) UsbDevice.Take(d);
        Step("Starting input and picture");
        link.Tell("devices " + string.Join(" ", seat.devices));
        kept.Add(new Kept(inside, "seatview.exe", "send \"" + Path.Combine(Files.Log, "send.log") + "\" " + Forever));
        kept.Add(new Kept(owner, "seatview.exe", "show \"" + Path.Combine(Files.Log, "show.log") + "\" " + Forever + " \"" + seat.monitor + "\""));
        if (seat.OwnSound)
        {
            kept.Add(new Kept(owner, "seatview.exe", "speak \"" + Path.Combine(Files.Log, "speak.log") + "\" " + Forever + " \"" + seat.sound + "\""));
            kept.Add(new Kept(inside, "seatview.exe", "hear \"" + Path.Combine(Files.Log, "hear.log") + "\" " + Forever));
        }
        open = true; Files.Note("open in session " + inside + " on " + seat.monitor); board.Show(Phase.Open, "since " + DateTime.Now.ToString("HH:mm"));
    }

    // The friend plays from another PC: no monitor, keyboard or mouse of ours are touched, and UAC prompts stay protected.
    void OpenOnline(SeatConfig seat)
    {
        var began = System.Diagnostics.Stopwatch.StartNew(); var c = seat.remote; Step("Проверяю защиту"); Wall.Check(); if (!File.Exists(Sunshine.Exe)) throw new Exception("Не хватает Sunshine. Запустите установку ещё раз, она его скачает");
        if (c.Games.Length == 0) throw new Exception("Сначала выделите другу хотя бы одну игру в панели управления"); var no = Fence.Objection(c.Games); if (no != null) throw new Exception(no);
        foreach (var p in new[] { c.door, c.port - 5, c.port, c.port + 1, c.port + 21 }) if (Net.Busy(p)) throw new Exception("Порт " + p + " занят другой программой. Если это ваш собственный Sunshine, закройте его");
        if (Net.Addresses().Count == 0) throw new Exception("Компьютер не подключён к сети"); if (seat.user != RemoteConfig.Guest) throw new Exception("Для игры по сети нужна отдельная учётная запись " + RemoteConfig.Guest + ". Запустите установку ещё раз"); if (seat.size == null || !Regex.IsMatch(seat.size, @"\A[1-9]\d{2,3}x[1-9]\d{2,3}\z")) throw new Exception("Непонятный размер картинки: " + seat.size); if (Session.IsAdministrator(seat.user)) throw new Exception("Учётная запись " + seat.user + " с правами администратора, пускать в неё друга нельзя");
        var who = (SecurityIdentifier)new NTAccount(Environment.MachineName, seat.user).Translate(typeof(SecurityIdentifier)); Tidy();
        link = new Link(owner);

        var wanted = Wanted.Where(s => s.path == Frames).ToList(); var changed = new Changed { remote = true, owner = owner, children = Session.ChildrenAllowed, boot = Boot(), settings = wanted.Select(s => new Setting { path = s.path, name = s.name, value = Current(s) }).ToList() };
        Files.Remember(changed); foreach (var s in wanted) Apply(s); Session.ChildrenAllowed = true;
        Walk.Stop = false; if (Cancelled()) throw new OperationCanceledException(); var some = Fence.Up(who, c.Games, Step, t => board.Show(Phase.Opening, t)); var proof = Fence.Prepare(c.Games, some); warning = ""; closedDisks = Fence.Disks(); Kiosk.Dress(who, seat.user, "\"" + Files.Bin + "Seat.exe\" shell");
        Cap(c); if (c.gamepad && !Pads.Driver) { c.gamepad = false; warning = "Геймпад друга выключен: нет драйвера ViGEmBus."; } Files.Hand(SeatPlay.List, json.Serialize(c.Games), who); Wall.Up(c, Files.Bin + "Seat.exe", Sunshine.Exe, who);

        Step("Вхожу под " + seat.user); Session.AllowUnlock(who); WakeRemoteDesktop(); link.Connect(seat, Files.Password()); Until(() => link.Inside != null, 60, "Windows did not let " + seat.user + " in");
        inside = link.Inside.Value; Until(() => Session.User(inside) != null, 20, seat.user + " did not finish signing in"); if (Session.User(inside) != who) throw new Exception("The wrong user is in the second seat");
        changed.session = inside; Files.Remember(changed); link.Tell("awake");
        Step("Жду, пока Windows подготовит учётную запись"); Until(() => Process.GetProcessesByName("Seat").Any(p => p.SessionId == inside), 180, "The sign-in did not finish");

        Step("Проверяю, что друг не откроет лишнего"); var hole = Session.As(inside, () => Fence.Hole(proof)); if (hole != null) throw new Exception("Друг смог бы открыть " + hole + ", поэтому место закрыто. Проверьте права на эту папку"); Fence.Passed();
        friend = who; moat = new Moat(who, inside); Step("Включаю показ"); var state = Path.Combine(Files.Data, "guest-" + who.Value);
        if (!Directory.Exists(state)) { var only = new DirectorySecurity(); only.SetAccessRuleProtection(true, false); foreach (var w in new[] { new SecurityIdentifier("S-1-5-18"), new SecurityIdentifier("S-1-5-32-544"), who }) only.AddAccessRule(new FileSystemAccessRule(w, w == who ? FileSystemRights.Modify : FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow)); Directory.CreateDirectory(state, only); }
        room = state;
        nodriver = new NoDriver(who); sun = new Sunshine(c, state, who); var login = Session.Start(inside, Sunshine.Exe, sun.Login, true); Until(() => !login.Alive, 30, "Sunshine did not take its settings");
        stream = new Kept(inside, @"sunshine\sunshine.exe", sun.Arguments, true); kept.Add(stream); Until(() => Net.Busy(c.port) && Net.Busy(c.port + 1), 60, "Sunshine did not start, see sunshine.log");
        // Asked once: later, right after somebody was shown out, Sunshine may be starting again and would not answer.
        picture = seat.size; seal = null; Until(() => { try { seal = sun.Seal(); } catch (IOException) { } catch (System.Net.Sockets.SocketException) { } catch (System.Security.Authentication.AuthenticationException) { } return seal != null; }, 20, "Sunshine did not show its certificate");
        var theirs = Theirs(c); steams = new TwoSteams(who, owner, TwoSteams.Home(Session.User(owner), theirs), theirs, Files.Note, () => { var w = watch; if (w != null) w.Quit("steam.exe"); });
        moat.Reach(owner, Common(c)); online = c; pads = c.gamepad ? new Pads(who, owner, Files.Note) : null; watch = new Watch(inside, c, Files.Note); kept.Add(new Kept(inside, "Seat.exe", "play", false, p => watch.Hold(p.Handle))); Doorway(false);
        open = true; Interlocked.Exchange(ref left, 0); Files.Note("open online in session " + inside + " after " + began.ElapsedMilliseconds / 1000 + " s"); board.Show(Phase.Open, "для друга, с " + DateTime.Now.ToString("HH:mm"));
    }

    static string[] Theirs(RemoteConfig c) { return c.Games.Where(g => g.writes).Select(g => g.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }

    // Where the owner's own copies of the friend's games lie. A folder the friend may change is never among them: they could put a program there.
    static string[] Common(RemoteConfig c)
    {
        return c.Games.Where(g => !g.writes || !string.IsNullOrEmpty(g.origin)).Select(g => g.writes ? new Game { name = g.name, folder = Fence.Clean(g.origin), exe = Path.Combine(Fence.Clean(g.origin), g.exe.Substring(Math.Min(g.exe.Length, g.Root.Length)).TrimStart('\\')) } : g)
            .Where(g => Fence.Objection(g) == null && !Theirs(c).Any(t => Fence.Inside(g.Root, t) || Fence.Inside(t, g.Root))).Select(g => g.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    void Doorway(bool fresh)
    {
        if (gate != null) gate.Dispose(); if (shortcut != null) shortcut.Cut(); var c = online; var s = sun;
        var welcome = json.Serialize(new Dictionary<string, object> { { "port", c.port }, { "app", Sunshine.App }, { "size", picture }, { "fps", c.fps }, { "kbps", c.mbps * 1000 }, { "seal", seal }, { "line", Line.Port }, { "program", Update.Mine.ToString() } });
        var road = new LineHost(c, Wall.Let, Files.Note); shortcut = road; gate = new SeatGate(c.door, Files.FriendPassword(fresh), () => welcome, s.Pair, (who, came) => { if (!came) road.Cut(); Wall.Let(came ? who : null); Interlocked.Exchange(ref left, came ? 0 : DateTime.UtcNow.Ticks); }, Files.Note, road.Answer) { Program = Newest, Speaks = l => { try { Files.Hand(SeatPlay.Tongue, l, friend); } catch (IOException) { } catch (UnauthorizedAccessException) { } } };
    }

    // The friend's program as it came with this version, signed when it was built.
    static byte[][] Newest() { try { return new[] { File.ReadAllBytes(Files.Bin + "SecondSeatConnect.exe"), File.ReadAllBytes(Files.Bin + "SecondSeatConnect.sig") }; } catch (IOException) { return null; } }

    // The limits live in the driver, so they are written down before they are set and stay written down until they are gone again.
    static readonly string Limits = Path.Combine(Files.Data, "limits.json"), Learned = Path.Combine(Files.Data, "frames.txt");
    static List<string> Known() { return File.Exists(Learned) ? File.ReadAllLines(Learned).Where(l => l != "").ToList() : new List<string>(); }

    void Cap(RemoteConfig c)
    {
        Uncap(); capped.Clear(); frameless = ""; if (!c.limit) return; var roots = c.Games.Select(g => g.Root).ToList(); Add(c.Games.Select(g => g.exe).Concat(Known().Where(e => roots.Any(r => Fence.Inside(e, r)) && File.Exists(e))).ToList(), c.fps);
    }

    void Add(List<string> exes, int fps)
    {
        foreach (var e in exes) capped.Add(e); var me = Files.Bin + "Seat.exe"; var fresh = FrameCap.Look(me, exes, Files.Note); if (fresh == null) { frameless = "Ограничить кадры в играх друга не получилось: драйвер NVIDIA не ответил."; return; }
        var all = (File.Exists(Limits) ? json.Deserialize<List<Limit>>(File.ReadAllText(Limits)) : new List<Limit>()); var known = new HashSet<string>(all.Select(l => l.exe), StringComparer.OrdinalIgnoreCase); fresh = fresh.Where(l => !known.Contains(l.exe)).ToList(); File.WriteAllText(Limits, json.Serialize(all.Concat(fresh)));
        if (FrameCap.Set(me, fresh, fps, Files.Note)) Files.Note("limited to " + fps + " frames: " + fresh.Count); else frameless = "Ограничить кадры в играх друга не получилось.";
    }

    static void Uncap()
    {
        if (!File.Exists(Limits)) return; try { var all = new JavaScriptSerializer().Deserialize<List<Limit>>(File.ReadAllText(Limits)); if (FrameCap.Back(Files.Bin + "Seat.exe", all, Files.Note)) { File.Delete(Limits); Files.Note("frame limits taken back"); } } catch (Exception e) { Files.Note("frame limits stay for now: " + e.Message); }
    }

    // A game seen for the first time is limited from its next start on: the driver reads its settings when a program begins.
    void Learn()
    {
        List<string> fresh; lock (watch.Met) fresh = watch.Met.Where(m => !capped.Contains(m)).ToList(); if (fresh.Count == 0) return; File.WriteAllLines(Learned, Known().Concat(fresh).Distinct(StringComparer.OrdinalIgnoreCase).Reverse().Take(400).Reverse()); Add(fresh, online.fps);
    }

    // Requests from the panel. false: not one of them
    bool Friends(string what)
    {
        if (!Regex.IsMatch(what, "^(kick|pause|resume|stop|password|games)$")) return false;
        try
        {
            if (what == "password" || what == "kick" && open && online != null) { // whoever was shown out must not come back with the old password
                if (open && online != null) { sun.Forget(); Doorway(true); stream.Kill(); } else Files.FriendPassword(true); }
            else if (!open || online == null) return true;
            else if (what == "stop") watch.Stop(); else if (what == "pause" || what == "resume") watch.Pause(what == "pause");
            else
            {
                var c = Files.Config().remote; if (c == null) return true; var no = Fence.Objection(c.Games); if (no != null) throw new Exception(no); c.door = online.door; c.port = online.port; c.fps = online.fps; c.mbps = online.mbps; c.gamepad = online.gamepad; c.lan = online.lan; c.direct = online.direct; bool other = c.limit != online.limit || !Fence.Same(online.Games, c.Games) || !c.Games.Select(g => g.exe).SequenceEqual(online.Games.Select(g => g.exe), StringComparer.OrdinalIgnoreCase);
                var who = Session.User(inside); if (who == null) return true; if (!Fence.Same(online.Games, c.Games)) { Walk.Stop = false; var some = Fence.Change(who, online.Games, c.Games); var proof = Fence.Prepare(c.Games, some); var hole = Session.As(inside, () => Fence.Hole(proof)); if (hole != null) { Close("друг смог бы открыть " + hole); return true; } }
                Files.Hand(SeatPlay.List, json.Serialize(c.Games), who); online = c; if (steams != null) steams.Theirs = Theirs(c); if (moat != null) moat.Reach(owner, Common(c)); watch.Limit(c); warning = ""; if (other) Cap(c);
            }
        }
        catch (Exception e) { Files.Note("FAILED " + what + ": " + e); if (what == "games" && open) Close("не удалось поменять игры: " + e.Message); else warning = e.Message; } // whatever was left half done, the friend is not inside with it
        return true;
    }

    // A memory stick may be put in while the friend is playing.
    string Loose() { if (!open || online == null) return ""; var d = Fence.Open(); foreach (var p in Fence.Disks().Where(x => !closedDisks.Contains(x))) d.Add(p); return d.Count == 0 ? "" : "Диск " + string.Join(", ", d) + " от друга не закрыт. Отключите его или закройте и снова откройте место."; }
    List<string> closedDisks = new List<string>();

    void Publish()
    {
        if (DateTime.UtcNow - told < TimeSpan.FromSeconds(1)) return; told = DateTime.UtcNow; if (!open && Files.Config().remote == null) { board.Tell("{}"); return; } var guest = gate == null ? null : gate.Guest; var w = watch;
        var q = guest == null || shortcut == null ? null : shortcut.How;
        board.Tell(json.Serialize(new Report { way = q == null ? "" : q.Way, ping = q == null ? 0 : q.Ping, lost = q == null ? 0 : q.Lost, kbps = q == null ? 0 : q.Kbps, ids = Net.Addresses().Select(a => SeatId.Of(a.Value) + "  (" + a.Key + ")").Distinct().ToArray(), password = Files.FriendPassword(false), guest = guest == null ? "" : guest.ToString(), game = w == null ? "" : w.Playing, cpu = w == null ? 0 : w.Cpu, memory = w == null ? 0 : w.Memory, paused = w != null && w.Paused, warning = string.Join("\n", new[] { warning, moat == null ? "" : moat.Trouble, pads == null ? "" : pads.Trouble, open ? frameless : "", Loose() }.Where(x => !string.IsNullOrEmpty(x))) }));
    }

    void Test(string what)
    {
        var seen = Path.Combine(Files.Log, "eye.log"); File.Delete(seen); var load = what.Split(' ').Skip(2).FirstOrDefault(); Session.Start(inside, Files.Bin + "seateye.exe", "\"" + seen + "\"" + (load == null ? "" : " " + load + " load"));
        for (int i = 0; i < 100 && !File.Exists(seen); i++) Thread.Sleep(100); Thread.Sleep(1500); link.Tell(load == null ? "rehearse" : "stir " + load);
    }

    // The owner has the window with the friend's screen open: only then is the picture made and sent there. The friend's screen with the games says so.
    void Eyes()
    {
        bool looks = false; foreach (var p in Process.GetProcessesByName("seatlook")) using (p) try { if ((uint)p.SessionId == owner) looks = true; } catch (InvalidOperationException) { }
        if (looks && eyes == null) eyes = new Kept(inside, "seatview.exe", "send \"" + Path.Combine(room, "look.log") + "\" " + Forever); else if (!looks) Blind(); else eyes.Check();
    }

    void Blind() { if (eyes == null) return; eyes.Kill(); eyes = null; Files.Note("the owner has stopped looking"); }

    void Check()
    {
        var since = Interlocked.Read(ref left); if (online != null && since != 0 && DateTime.UtcNow.Ticks - since > TimeSpan.FromMinutes(10).Ticks) { Interlocked.Exchange(ref left, 0); if (watch.Playing != "") { Files.Note("the friend is gone for ten minutes"); watch.Stop(); } }
        if (moat != null) moat.Check(); if (pads != null) pads.Check(); if (online != null && online.limit) Learn();
        if (!link.Lost) { foreach (var k in kept) k.Check(); if (online != null) Eyes(); Unlock(); return; }
        Files.Note("link lost"); var end = DateTime.UtcNow.AddSeconds(5); while (!Session.Disconnected(inside) && Session.User(inside) != null && DateTime.UtcNow < end) Thread.Sleep(100);
        if (!Session.Disconnected(inside)) Close("the session ended by itself"); else if (DateTime.UtcNow - returned < TimeSpan.FromMinutes(1)) Close("the connection keeps dropping"); else Return();
    }

    void Unlock()
    {
        const int Tries = 3; if (!Session.Locked(inside)) { if (knocks > 0) Files.Note("unlocked"); knocks = 0; return; }
        if (knocks == Tries || DateTime.UtcNow - knocked < TimeSpan.FromSeconds(6)) return;
        knocks++; knocked = DateTime.UtcNow; Files.Note("locked, try " + knocks); link.Tell("unlock");
    }

    void Return()
    {
        Step("Connection lost, going back"); var seat = Files.Config(); var end = DateTime.UtcNow.AddSeconds(60);
        Session.As(owner, () => { foreach (var log in new[] { "link", "freerdp" }) try { File.Copy(Path.Combine(Files.Log, log + ".log"), Path.Combine(Files.Log, log + ".lost.log"), true); } catch (IOException) { } catch (UnauthorizedAccessException) { } return 0; });
        while (true)
        {
            link.Close();
            try
            {
                WakeRemoteDesktop();
                link = new Link(owner); link.Connect(seat, Files.Password()); Until(() => link.Inside != null, 20, "Windows did not let " + seat.user + " in"); break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Files.Note("no way back yet: " + e.Message); if (DateTime.UtcNow > end) throw; Thread.Sleep(1000); }
        }
        if (link.Inside != inside) throw new Exception("The old session did not come back");
        link.Tell(online != null ? "awake" : "devices " + string.Join(" ", seat.devices)); returned = DateTime.UtcNow; knocks = 0; Files.Note("back in session " + inside); board.Show(Phase.Open, "again since " + DateTime.Now.ToString("HH:mm"));
    }

    void Close(string why)
    {
        board.Show(Phase.Closing, ""); open = false; if (gate != null) { gate.Dispose(); gate = null; } if (watch != null) { watch.Dispose(); watch = null; } if (shortcut != null) { shortcut.Cut(); shortcut = null; } if (moat != null) { moat.Dispose(); moat = null; } if (nodriver != null) { nodriver.Dispose(); nodriver = null; } if (steams != null) { steams.Dispose(); steams = null; } online = null; pads = null; sun = null; stream = null; Interlocked.Exchange(ref left, 0);
        Blind(); foreach (var k in kept) k.Kill(); kept.Clear();
        if (link != null) { link.Close(); link = null; }
        Uncap(); Restore(); Files.Note("closed" + (why == "" ? "" : ": " + why)); board.Show(Phase.Closed, why);
    }

    static int Arrange(string what, uint owner, string monitor)
    {
        var work = Session.Start(owner, Files.Bin + "seatview.exe", what + " \"" + Path.Combine(Files.Log, what + ".log") + "\" 0 \"" + monitor + "\""); for (int i = 0; i < 100 && work.Alive; i++) Thread.Sleep(100);
        return work.Code;
    }

    static void WakeRemoteDesktop()
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        using (var rdp = new ServiceController("TermService"))
            while (rdp.Status != ServiceControllerStatus.Running)
            {
                if (DateTime.UtcNow > end) throw new Exception("Windows Remote Desktop Services do not start: " + rdp.Status);
                if (rdp.Status == ServiceControllerStatus.Stopped) rdp.Start();
                Thread.Sleep(50); rdp.Refresh();
            }
    }

    static void Restore()
    {
        var was = Files.Changed(); if (was == null) return;
        if (was.session != 0 && was.boot == Boot() && Session.User(was.session) != null)
        {
            Session.LogOff(was.session); for (int i = 0; i < 200 && Session.User(was.session) != null; i++) Thread.Sleep(100);
        }
        if (was.remote) Wall.Down();
        else if (was.owner != 0 && was.boot == Boot() && Session.User(was.owner) != null) Arrange("back", was.owner, "");
        was.session = was.owner = 0; var stuck = new List<string>();
        foreach (var d in was.devices) try { UsbDevice.Give(d); } catch (Exception e) { Files.Note(d + " did not return: " + e.Message); stuck.Add(d); }
        foreach (var s in was.settings) Apply(s);
        if (!was.children) Session.ChildrenAllowed = false;
        if (stuck.Count > 0) { was.devices = stuck; Files.Remember(was); throw new Exception("Windows did not take back: " + string.Join(", ", stuck) + ". Check the cable and close the seat again"); }
        Files.Forget(); Files.Note("restored: " + string.Join(", ", was.settings.Select(s => s.name + "=" + Current(s))));
    }

    static int? Current(Setting s) { using (var k = Registry.LocalMachine.OpenSubKey(s.path)) return (int?)k.GetValue(s.name); }
    static void Apply(Setting s) { using (var k = Registry.LocalMachine.OpenSubKey(s.path, true)) if (s.value == null) k.DeleteValue(s.name, false); else k.SetValue(s.name, s.value.Value, RegistryValueKind.DWord); }
    static int Boot() { using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters")) return (int)k.GetValue("BootId", 0); }
}

class SeatService : ServiceBase
{
    readonly SecurityIdentifier owner; Seat seat; Thread work;
    public SeatService(string owner) { this.owner = new SecurityIdentifier(owner); ServiceName = "Seat"; }

    protected override void OnStart(string[] a)
    {
        var board = new Board(); seat = new Seat(board); work = new Thread(seat.Run); work.Start(); new SeatDoor(owner, board, seat.Command);
    }

    protected override void OnStop() { seat.Stop(); for (int i = 0; i < 12 && !work.Join(5000); i++) RequestAdditionalTime(10000); }
}
