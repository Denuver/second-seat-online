using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

// What the service tells the owner about the friend.
class Report { public string[] ids; public string password, guest, game, warning, way; public int cpu, memory, ping, lost, kbps; public bool paused; }

// The owner's control panel, a program of its own. It only asks: everything is checked and done by the service.
class SeatPanel
{
    [StructLayout(LayoutKind.Sequential)] class Ram { public uint Size = 64, Load; public ulong Total, Free, a, b, c, d, e; }
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In, Out] Ram ram);

    static readonly string Settings = Path.Combine(Files.Data, "seat.json"); static readonly int[] Shares = { 25, 50, 75, 100 }, Rates = { 30, 60 }, Speeds = { 10, 20, 30, 50, 80 }; static readonly string[] Sizes = { "1280x720", "1920x1080", "2560x1440" };
    readonly Window w = Look.Window("Panel.xaml"); readonly JavaScriptSerializer json = new JavaScriptSerializer(); readonly List<Game> games = new List<Game>(); volatile StreamWriter service; Phase phase = Phase.Failed; string text = "Служба не отвечает"; Report now = new Report { ids = new string[0] }; string shownIds, trouble = ""; readonly bool radio = Net.Wireless;
    int share = 50, rate = 60, speed = 30; string size = "1920x1080"; bool gpu = true, direct = true, limit = true, pad, filling; string news; readonly double ram;

    T At<T>(string name) where T : class { return w.Find<T>(name); }
    void On(string button, Action what) { At<Button>(button).Click += (s, e) => what(); }

    public SeatPanel()
    {
        var m = new Ram(); GlobalMemoryStatusEx(m); ram = Math.Max(1, m.Total / 1048576.0); At<ProgressBar>("Memory").Maximum = ram;
        On("Go", () => Ask(phase == Phase.Closed || phase == Phase.Failed ? "open" : "close")); On("Pause", () => Ask(now.paused ? "resume" : "pause")); On("End", () => Ask("stop")); On("Eyes", Eyes); Look.Tongues(At<StackPanel>("Tongue")); Lang.Changed += () => { shownIds = null; At<StackPanel>("Share").Children.Clear(); List(); Show(); }; On("Add", Add); On("Steam", Steam);
        On("Kick", () => { if (Look.Ask(w, "Отключить друга?", "Его игра останется открытой, а пароль сменится. Чтобы вернуться, ему понадобится новый.", "Отключить", null, "Отмена") == 1) Ask("kick"); });
        On("Fresh", () => { if (string.IsNullOrEmpty(now.guest) || Look.Ask(w, "Сменить пароль?", "Друг сейчас подключён и будет отключён.", "Сменить", null, "Отмена") == 1) Ask("password"); });
        On("CopyAll", () => Copy(At<Button>("CopyAll"), "Second seat\r\n" + string.Join("\r\n", now.ids.Select(i => "ID: " + i.Replace("Домашняя сеть", Lang.T("Домашняя сеть")))) + "\r\n" + Lang.T("Пароль") + ": " + now.password));
        At<CheckBox>("Gpu").Click += (s, e) => { gpu = At<CheckBox>("Gpu").IsChecked == true; Save(); }; At<CheckBox>("Direct").Click += (s, e) => { direct = At<CheckBox>("Direct").IsChecked == true; Save(); }; At<CheckBox>("Limit").Click += (s, e) => { limit = At<CheckBox>("Limit").IsChecked == true; Save(); }; At<CheckBox>("Pad").Click += (s, e) => { pad = At<CheckBox>("Pad").IsChecked == true; Save(); };
        w.Closing += (s, e) => { if (busy == null) return; e.Cancel = true; if (leaving || Look.Ask(w, "Прервать копирование?", "Начатая копия будет удалена.", "Прервать", null, "Продолжить") != 1) return; if (busy == null) { w.Dispatcher.BeginInvoke((Action)w.Close); return; } leaving = true; drop = true; };
        On("Driver", () => Shell("https://github.com/nefarius/ViGEmBus/releases/latest")); On("ForFriend", () => Shell2("explorer.exe", "/select,\"" + Files.Bin + "SecondSeatConnect.exe\"")); At<Button>("ForFriend").Visibility = File.Exists(Files.Bin + "SecondSeatConnect.exe") ? Visibility.Visible : Visibility.Collapsed;
        System.Threading.Tasks.Task.Run(() => { var n = News.Look(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SecondSeat\news.txt")); if (n != null) w.Dispatcher.BeginInvoke((Action)(() => { news = n; Show(); })); }); Read(); Show();
    }

    static void Shell(string address) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } }
    static void Shell2(string program, string arguments) { try { System.Diagnostics.Process.Start(program, arguments); } catch (System.ComponentModel.Win32Exception) { } }

    // The service sees that this window is open and sends the friend's screen to it.
    void Eyes() { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Files.Bin + "seatlook.exe") { UseShellExecute = false }).Dispose(); } catch (System.ComponentModel.Win32Exception e) { Look.Ask(w, "Окно не открылось", e.Message + "\r\n\r\nЕсли файла нет, запустите установку ещё раз.", "Понятно", null, null); } }

    public Window Window { get { return w; } }

    static void Copy(Button from, string text)
    {
        var old = from.Content; try { Clipboard.SetText(text); from.Content = Lang.T("Скопировано"); } catch (COMException) { from.Content = Lang.T("Буфер занят"); }
        var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) }; from.IsEnabled = false; back.Tick += (s, e) => { back.Stop(); from.Content = old; from.IsEnabled = true; }; back.Start();
    }

    void Ask(string what) { try { var to = service; if (to != null) to.WriteLine(what); } catch (IOException) { } catch (ObjectDisposedException) { } }

    void Read()
    {
        filling = true;
        try { var c = Files.Config(); var r = c.remote ?? new RemoteConfig(); games.Clear(); games.AddRange(r.Games); share = r.cpu; rate = r.fps; speed = r.mbps; gpu = r.gpu; direct = r.direct; limit = r.limit; pad = r.gamepad; if (!string.IsNullOrEmpty(c.size)) size = c.size; trouble = ""; }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)) throw; trouble = "Настройки не читаются: " + e.Message; }
        At<CheckBox>("Gpu").IsChecked = gpu; At<CheckBox>("Direct").IsChecked = direct; At<CheckBox>("Limit").IsChecked = limit; At<CheckBox>("Pad").IsChecked = pad; List(); filling = false;
    }

    static string[] Names(IEnumerable<string> known) { return known.ToArray(); }

    void Picks()
    {
        filling = true; Look.Choice(At<StackPanel>("Share"), Names(Shares.Select(s => s == 100 ? "Весь" : s + "%")), Array.IndexOf(Shares, share), i => { share = Shares[i]; Say(); Save(); });
        Look.Choice(At<StackPanel>("PickSize"), Names(Sizes.Select(s => s.Split('x')[1] + "p")), Array.IndexOf(Sizes, size), i => { size = Sizes[i]; Save(); }); Look.Choice(At<StackPanel>("PickRate"), Names(Rates.Select(s => s + " к/с")), Array.IndexOf(Rates, rate), i => { rate = Rates[i]; Save(); }); Look.Choice(At<StackPanel>("PickSpeed"), Names(Speeds.Select((s, i) => i == Speeds.Length - 1 ? s + " Мбит/с" : s + "")), Array.IndexOf(Speeds, speed), i => { speed = Speeds[i]; Save(); }); Say(); filling = false;
    }

    void Say() { int all = Environment.ProcessorCount, his = Enumerable.Range(0, 64).Count(i => (Watch.Threads(share, all) >> i & 1) != 0); At<TextBlock>("ShareText").Text = Lang.T(share == 100 ? "Без ограничения: тяжёлая игра друга может замедлить вашу." : "Другу " + his + " из " + all + " потоков, остальные всегда ваши."); }

    void List()
    {
        var shelf = At<StackPanel>("Games"); shelf.Children.Clear(); At<TextBlock>("NoGames").Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed; At<TextBlock>("Together").Visibility = games.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var g in games.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; ImageSource picture = null; try { picture = Look.Icon(g.exe, 48); } catch (ArgumentException) { }
            var frame = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(9), Background = Look.Brush("Raised"), Margin = new Thickness(0, 0, 14, 0), Child = picture == null ? (UIElement)new TextBlock { Text = g.name.Substring(0, 1).ToUpper(), FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : new Image { Source = picture, Width = 30, Height = 30 } };
            var out1 = new Button { Content = Lang.T("Убрать"), Style = Look.Style("Small"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) }; AutomationProperties.SetName(out1, Lang.T("Убрать " + g.name)); var mine = g; out1.Click += (s, e) => Out(mine); DockPanel.SetDock(out1, Dock.Right); row.Children.Add(out1); bool copy = !string.IsNullOrEmpty(g.origin), making = busy == g;
            if (making || copy || !g.writes && g.Root.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) < 0)
            {
                var own = new Button { Content = Lang.T(making ? "Отмена" : copy ? "Обновить" : "Своя копия"), Style = Look.Style("Small"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsEnabled = making || busy == null && (!copy || Away) }; AutomationProperties.SetName(own, own.Content + ", " + g.name); ToolTipService.SetShowOnDisabled(own, true);
                own.ToolTip = Lang.T(making ? null : copy ? "Перенести в копию друга то, что изменилось в вашей игре после обновления. Можно, когда место закрыто" : "Друг получит отдельную копию игры, и вы сможете играть в неё одновременно"); own.Click += (s, e) => { if (busy == mine) drop = true; else if (string.IsNullOrEmpty(mine.origin)) Own(mine); else Renew(mine); }; DockPanel.SetDock(own, Dock.Right); row.Children.Add(own); out1.IsEnabled = !making;
            }
            row.Children.Add(frame);
            var about = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; about.Children.Add(new TextBlock { Text = g.name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap }); about.Children.Add(new TextBlock { Text = Lang.T(making ? busyText : (copy ? "Своя копия, " : g.writes ? "Может менять файлы в " : "Только чтение, ") + g.Root), Style = Look.Style("Note"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, ToolTip = g.Root }); row.Children.Add(about); shelf.Children.Add(row);
        }
    }

    // The friend is certainly not signed in.
    bool Away { get { return service != null && (phase == Phase.Closed || phase == Phase.Failed); } }
    Game busy; string busyText = ""; volatile bool drop; bool leaving;
    static string Big(long bytes) { return Lang.T((bytes / 1073741824.0).ToString(bytes < 107374182 ? "0.00" : "0.0") + " ГБ"); }

    // Copies in the background and tells how far it is. done runs in the window again, with null or what went wrong.
    void Work(Game g, string what, long total, Action<Action<long>, Func<bool>> work, Action<string> done)
    {
        busy = g; drop = false; busyText = what; long came = 0; int told = -1; List();
        new Thread(() =>
        {
            string bad = null; try { work(n => { var now = Interlocked.Add(ref came, n); int part = total <= 0 ? 0 : (int)Math.Min(99, now * 100 / total); if (part <= Volatile.Read(ref told)) return; Volatile.Write(ref told, part); w.Dispatcher.BeginInvoke((Action)(() => { if (busy != g) return; busyText = what + ": " + part + "%"; List(); })); }, () => drop); }
            catch (OperationCanceledException) { bad = ""; } catch (IOException e) { bad = e.Message; } catch (UnauthorizedAccessException e) { bad = e.Message; }
            w.Dispatcher.BeginInvoke((Action)(() => { busy = null; done(bad); List(); if (leaving) w.Close(); }));
        }) { IsBackground = true }.Start();
    }

    void Own(Game g)
    {
        if (!string.IsNullOrEmpty(now.guest) && now.game == g.name) { Refuse("Друг сейчас играет в " + g.name + ". Пусть сначала закроет её."); return; }
        try
        {
            var root = g.Root; var all = Walk.All(root); long size = all.Sum(t => t.Size); var to = Twin.Place(root, g.name, size, Twin.Disks()); if (to == null) { Refuse("Не хватает места. Нужно " + Big(size + Twin.Spare) + " на одном диске, вместе с запасом."); return; }
            if (Look.Ask(w, "Отдельная копия «" + g.name + "»?", "У друга будет своя игра, со своими настройками и сохранениями, а ваша останется нетронутой. Вы сможете запустить её одновременно с ним и играть вместе.\r\n\r\nКопия займёт " + Big(size) + ": " + to + "\r\nВ этой папке друг сможет менять что угодно.", "Сделать копию", null, "Отмена") != 1) return;
            Work(g, "Копирую", size, (came, stop) => Twin.Make(root, to, all, came, stop), bad =>
            {
                if (bad == "") return; if (bad != null) { Refuse("Копия не получилась. " + bad); return; }
                var fresh = new Game { name = g.name, exe = to + g.exe.Substring(root.Length), args = g.args, folder = to, writes = true, origin = root }; int at = games.IndexOf(g); var no = at < 0 ? "Игру убрали из списка." : Fence.Objection(games.Where(x => x != g).Concat(new[] { fresh }).ToArray());
                if (no != null) { try { Twin.Remove(to); } catch (IOException) { } Refuse(no); return; } games[at] = fresh; Save();
            });
        }
        catch (IOException e) { Refuse(e.Message); }
    }

    void Renew(Game g)
    {
        if (!Away) return; int n = 0; Work(g, "Обновляю", 0, (came, stop) => n = Twin.Renew(g.origin, g.Root, came, stop), bad => { if (bad == "") return; Look.Ask(w, bad == null ? "Копия «" + g.name + "» обновлена" : "Копия не обновилась", bad ?? (n == 0 ? "В вашей игре ничего не изменилось." : "Перенесено файлов: " + n + ". Настройки и сохранения друга остались."), "Понятно", null, null); });
    }

    void Out(Game g)
    {
        if (!string.IsNullOrEmpty(g.origin))
        {
            var said = Away ? Look.Ask(w, "Убрать «" + g.name + "»?", "Копию друга можно удалить с диска. Вместе с ней пропадут его сохранения, если игра хранит их в своей папке.\r\n\r\n" + g.Root, "Удалить копию", "Оставить на диске", "Отмена") : Look.Ask(w, "Убрать «" + g.name + "»?", "Место сейчас открыто, поэтому копия останется на диске:\r\n" + g.Root + "\r\n\r\nЧтобы удалить и её, сначала закройте место.", null, "Убрать из списка", "Отмена"); if (said == 0) return;
            if (said == 1) { games.Remove(g); Save(); List(); try { Twin.Remove(g.Root); } catch (IOException e) { Refuse("Копия удалилась не вся. " + e.Message); } return; }
        }
        games.Remove(g); Save(); List();
    }

    // One file, written whole or not at all: the service reads it at any moment.
    void Save()
    {
        if (filling) return;
        try
        {
            var all = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Settings)); object old; var r = (all.TryGetValue("remote", out old) ? old as Dictionary<string, object> : null) ?? new Dictionary<string, object>();
            r["cpu"] = share; r["gpu"] = gpu; r["direct"] = direct; r["limit"] = limit; r["gamepad"] = pad; r["fps"] = rate; r["mbps"] = speed; r["games"] = games.Select(g => new Dictionary<string, object> { { "name", g.name }, { "exe", g.exe }, { "args", g.args ?? "" }, { "folder", g.folder ?? "" }, { "writes", g.writes }, { "origin", g.origin ?? "" } }).ToArray(); all["remote"] = r; all["size"] = size;
            var bytes = new UTF8Encoding(false).GetBytes(json.Serialize(all)); using (var f = new FileStream(Settings, FileMode.Open, FileAccess.Write, FileShare.None)) { f.Write(bytes, 0, bytes.Length); f.SetLength(bytes.Length); } trouble = ""; Ask("games");
        }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)) throw; trouble = "Не сохранилось: " + e.Message; }
        Show();
    }

    // The folder of the whole game: programs often lie a few folders deep, for example Game\Binaries\Win64.
    public static string Whole(string exe)
    {
        var folder = Path.GetDirectoryName(exe); var m = Regex.Match(exe, @"^(.*\\steamapps\\common\\[^\\]+)\\", RegexOptions.IgnoreCase); if (m.Success) return m.Groups[1].Value;
        while (Regex.IsMatch(Path.GetFileName(folder) ?? "", @"\A(bin|binaries|win64|win32|x64|x86|win_x64|release|retail|engine|system|shipping|game)\z", RegexOptions.IgnoreCase) && (Path.GetDirectoryName(folder) ?? "").Length > 3) folder = Path.GetDirectoryName(folder); return folder;
    }

    void Add()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = Lang.T("Файл, который запускает игру"), Filter = Lang.T("Программы|*.exe" )}; if (pick.ShowDialog(w) != true) return;
        try
        {
            var exe = Item.RealPath(pick.FileName); var folder = Whole(exe); var name = Path.GetFileNameWithoutExtension(exe); if (Path.GetFileName(exe).Equals("steam.exe", StringComparison.OrdinalIgnoreCase)) { Steam(); return; }
            while (true)
            {
                var said = Look.Ask(w, "Добавить «" + name + "»?", "Друг сможет читать, но не менять эту папку:\r\n" + folder + "\r\n\r\nВ ней должна быть вся игра и ничего лишнего. Если игра хранит там ваш вход или сохранения, друг их увидит." + (folder.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) < 0 ? "" : "\r\n\r\nЭто игра из вашего Steam. Большинство таких игр спросят Steam друга, есть ли она у него. Если есть, надёжнее поставить её там: «Добавить Steam»."), "Добавить", "Другая папка", "Отмена"); if (said == 0) return; if (said == 1) break;
                using (var other = new System.Windows.Forms.FolderBrowserDialog { Description = Lang.T("Папка всей игры"), SelectedPath = folder, ShowNewFolderButton = false }) if (other.ShowDialog() == System.Windows.Forms.DialogResult.OK) folder = Item.RealPath(other.SelectedPath);
            }
            Give(new Game { name = name, exe = exe, folder = folder, args = "" });
        }
        catch (IOException e) { Refuse(e.Message); }
    }

    void Refuse(string why) { Look.Ask(w, "Так добавить нельзя", why, "Понятно", null, null); }
    void Give(Game g) { var no = games.Any(x => x.name.Equals(g.name, StringComparison.OrdinalIgnoreCase)) ? "Игра с таким названием уже есть." : Fence.Objection(games.Concat(new[] { g }).ToArray()); if (no != null) { Refuse(no); return; } games.Add(g); Save(); List(); }

    // The friend gets a Steam of their own. Steam needs only its steam.exe to begin with and downloads the rest at the first start.
    void Steam()
    {
        if (games.Any(g => g.name == "Steam")) { Refuse("Steam для друга уже добавлен."); return; }
        var said = Look.Ask(w, "Отдельный Steam для друга", "В вашем Steam друг мог бы попасть в ваш аккаунт, поэтому у него будет свой, в новой папке FriendSteam. Он войдёт под своим именем и сможет ставить и запускать внутри этой папки что угодно.\r\n\r\nВыберите диск, где есть место для его игр.", "Выбрать место", null, "Отмена"); if (said != 1) return;
        try
        {
            string mine; using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) mine = k == null ? null : k.GetValue("SteamExe") as string; if (mine != null) mine = mine.Replace('/', '\\');
            if (mine == null || !File.Exists(mine)) { var pick = new Microsoft.Win32.OpenFileDialog { Title = Lang.T("Где ваш steam.exe?"), Filter = "steam.exe|steam.exe" }; if (pick.ShowDialog(w) != true) return; mine = pick.FileName; }
            using (var place = new System.Windows.Forms.FolderBrowserDialog { Description = Lang.T("Где создать папку FriendSteam?" )})
            {
                if (place.ShowDialog() != System.Windows.Forms.DialogResult.OK) return; var folder = Path.Combine(Item.RealPath(place.SelectedPath), TwoSteams.Made); var exe = Path.Combine(folder, "steam.exe"); Directory.CreateDirectory(folder); if (!File.Exists(exe)) File.Copy(mine, exe);
                Give(new Game { name = "Steam", exe = exe, folder = folder, args = "-gamepadui", writes = true });
            }
        }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; Refuse(e.Message); }
    }

    void Ids()
    {
        var all = string.Join("|", now.ids ?? new string[0]); if (all == shownIds) return; shownIds = all; var p = At<StackPanel>("Ids"); p.Children.Clear();
        if (all == "") p.Children.Add(new TextBlock { Text = Lang.T("ID появится, когда служба ответит."), Style = Look.Style("Note"), Margin = new Thickness(0, 0, 0, 12) });
        else foreach (var one in now.ids)
            {
                var m = Regex.Match(one, @"^([\d ]+?)\s*(?:\((.*)\))?$"); var number = m.Groups[1].Value; var net = Lang.T(m.Groups[2].Value); var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; var copy = new Button { Content = Lang.T("Копировать"), Style = Look.Style("Small"), VerticalAlignment = VerticalAlignment.Bottom }; AutomationProperties.SetName(copy, Lang.T("Копировать ID, " + net)); copy.Click += (s, e) => Copy(copy, number); DockPanel.SetDock(copy, Dock.Right); row.Children.Add(copy);
                var about = new StackPanel(); about.Children.Add(new TextBlock { Text = net, Style = Look.Style("Note") }); about.Children.Add(new TextBox { Text = number, Style = Look.Style("Copyable") }); row.Children.Add(about); p.Children.Add(row);
            }
    }

    string Link() { return string.IsNullOrEmpty(now.way) ? "Подключён с адреса " + now.guest : char.ToUpper(now.way[0]) + now.way.Substring(1) + ": задержка " + now.ping + " мс, потери " + now.lost + "%" + (now.kbps > 0 ? ", картинка " + (now.kbps / 1000.0).ToString("0.#") + " Мбит/с" : ""); }

    void Show()
    {
        bool open = phase == Phase.Open, here = open && !string.IsNullOrEmpty(now.guest), plays = open && !string.IsNullOrEmpty(now.game), idle = phase == Phase.Closed || phase == Phase.Failed, dead = service == null;
        At<TextBlock>("State").Text = Lang.T(dead ? "Нет связи со службой" : phase == Phase.Failed ? "Не получилось открыть" : phase == Phase.Opening ? "Открываю" : phase == Phase.Closing ? "Закрываю" : !open ? "Закрыто" : now.paused ? "Игра друга на паузе" : here ? "Друг здесь" : "Открыто, жду друга");
        At<System.Windows.Shapes.Ellipse>("Dot").Fill = Look.Brush(dead || phase == Phase.Failed ? "Danger" : phase == Phase.Opening || phase == Phase.Closing || now.paused && open ? "Warn" : open ? "Accent" : "Muted");
        At<TextBlock>("About").Text = Lang.T(dead ? "Она запускается вместе с Windows. Если связи нет дольше минуты, перезагрузите ПК." : phase == Phase.Opening || phase == Phase.Failed ? text : phase == Phase.Closing ? "Возвращаю всё, как было" : open ? here ? "" : "Отправьте ему ID и пароль" : text != "" ? text : games.Count == 0 ? "Добавьте игру, и можно открывать" : "Подключиться сейчас нельзя");
        At<TextBlock>("About").Visibility = At<TextBlock>("About").Text == "" ? Visibility.Collapsed : Visibility.Visible; var go = At<Button>("Go"); go.Content = Lang.T(phase == Phase.Opening ? "Отмена" : idle ? phase == Phase.Failed && !dead ? "Попробовать снова" : "Открыть для друга" : "Закрыть"); go.Style = idle ? Look.Style("Main") : Look.Plain; go.IsEnabled = !dead && phase != Phase.Closing && (!idle || games.Count > 0);
        var warning = string.Join("\r\n", new[] { trouble, now.warning, news }.Where(x => !string.IsNullOrEmpty(x)).Select(Lang.T)); At<TextBlock>("NoticeText").Text = warning; At<Border>("Notice").Visibility = warning == "" ? Visibility.Collapsed : Visibility.Visible;
        Ids(); if (At<TextBox>("Password").Text != (now.password ?? "")) At<TextBox>("Password").Text = now.password ?? ""; At<Button>("CopyAll").IsEnabled = !string.IsNullOrEmpty(now.password); At<Button>("Fresh").IsEnabled = !dead;
        At<TextBlock>("Idle").Visibility = here || plays ? Visibility.Collapsed : Visibility.Visible; At<StackPanel>("Busy").Visibility = here || plays ? Visibility.Visible : Visibility.Collapsed; At<TextBlock>("Game").Text = Lang.T(plays ? now.game : "Выбирает игру"); At<TextBlock>("Guest").Text = Lang.T(here ? Link() : "Друг отключился, игра ещё открыта");
        At<ProgressBar>("Cpu").Value = now.cpu; At<TextBlock>("CpuText").Text = now.cpu + "%"; At<ProgressBar>("Memory").Value = now.memory; At<TextBlock>("MemoryText").Text = Lang.T((now.memory / 1024.0).ToString("0.0") + " ГБ"); At<Button>("Pause").Content = Lang.T(now.paused ? "Продолжить" : "Пауза"); At<Button>("Pause").IsEnabled = At<Button>("End").IsEnabled = plays; At<Button>("Kick").IsEnabled = here;
        if (At<StackPanel>("Share").Children.Count == 0) Picks(); At<WrapPanel>("Picture").IsEnabled = At<CheckBox>("Direct").IsEnabled = At<CheckBox>("Pad").IsEnabled = idle; var missing = pad && !Pads.Driver; At<StackPanel>("NoDriver").Visibility = missing ? Visibility.Visible : Visibility.Collapsed; At<TextBlock>("Radio").Visibility = radio ? Visibility.Visible : Visibility.Collapsed; At<TextBlock>("PictureText").Text = Lang.T(idle ? "Это самое большее. Если интернет у друга слабее, программа сама уменьшит картинку." : "Картинку можно менять, когда место закрыто.");
    }

    bool wasAway;
    public void Update(Phase p, string t, Report r) { if (r != null) now = r.ids == null ? new Report { ids = new string[0], password = "" } : r; else { phase = p; text = t; } Show(); if (Away != wasAway) { wasAway = Away; List(); } }

    void Listen()
    {
        while (true)
        {
            try
            {
                using (var pipe = Pipes.ToService(3000))
                {
                    service = Pipes.Writer(pipe); var from = Pipes.Reader(pipe); string line;
                    while ((line = from.ReadLine()) != null) { var said = line; w.Dispatcher.BeginInvoke((Action)(() => { if (said.StartsWith("+")) Update(phase, text, json.Deserialize<Report>(said.Substring(1))); else { var at = said.IndexOf('|'); Update((Phase)Enum.Parse(typeof(Phase), said.Substring(0, at)), said.Substring(at + 1), null); } })); }
                }
            }
            catch (IOException) { } catch (TimeoutException) { } catch (UnauthorizedAccessException) { }
            service = null; w.Dispatcher.BeginInvoke((Action)(() => Update(Phase.Failed, "", null))); Thread.Sleep(1500);
        }
    }

    // Above the other windows for a moment, but not for ever.
    static void Front(Window w) { w.Topmost = true; w.Activate(); w.Topmost = false; }

    public static void Run()
    {
        bool first; using (var call = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SecondSeatPanelCall")) using (new Mutex(true, @"Local\SecondSeatPanel", out first))
        {
            // The window that is already open may come to the front instead of us.
            if (!first) { const int Anyone = -1; AllowSetForegroundWindow(Anyone); call.Set(); return; } var app = Look.Start(); var p = new SeatPanel(); app.ShutdownMode = ShutdownMode.OnMainWindowClose; app.MainWindow = p.w;
            new Thread(() => { while (true) { call.WaitOne(); p.w.Dispatcher.BeginInvoke((Action)(() => { if (p.w.WindowState == WindowState.Minimized) p.w.WindowState = WindowState.Normal; Front(p.w); })); } }) { IsBackground = true }.Start(); new Thread(p.Listen) { IsBackground = true }.Start(); p.w.ContentRendered += (s, e) => Front(p.w); app.Run(p.w);
        }
    }
}
