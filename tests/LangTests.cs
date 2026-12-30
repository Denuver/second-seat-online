using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

// Every Russian text of the program has an English one, and no window shows the wrong language.
static class LangTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static readonly Regex Russian = new Regex("[а-яёА-ЯЁ]"), Hole = new Regex(@"\{\d\}"); static readonly BindingFlags H = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static IEnumerable<string> Shown(object at)
    {
        var d = at as DependencyObject; if (d == null) yield break; var own = new List<string>(); if (d is TextBlock) own.Add(((TextBlock)d).Text); if (d is ContentControl) own.Add(((ContentControl)d).Content as string); if (d is Window) own.Add(((Window)d).Title); if (d is FrameworkElement) { own.Add(((FrameworkElement)d).ToolTip as string); var menu = ((FrameworkElement)d).ContextMenu; if (menu != null) own.AddRange(menu.Items.Cast<MenuItem>().Select(i => i.Header as string)); } own.Add(AutomationProperties.GetName(d));
        foreach (var s in own) if (!string.IsNullOrEmpty(s)) yield return s; foreach (var inner in LogicalTreeHelper.GetChildren(d)) foreach (var s in Shown(inner)) yield return s;
    }
    static void Foreign(Window w, string where, params string[] names) { var bad = Shown(w).Where(s => s.Length > 1 && Russian.IsMatch(names.Aggregate(s, (x, n) => x.Replace(n, "")))).Distinct().ToList(); Is(bad.Count == 0, "English only: " + where + string.Concat(bad.Select(b => "\r\n    " + b))); }

    public static void Run()
    {
        Lang.Key = @"Software\SecondSeatTest-" + Guid.NewGuid().ToString("N").Substring(0, 8); try { All(); } finally { Registry.CurrentUser.DeleteSubKeyTree(Lang.Key, false); }
    }

    static void All()
    {
        typeof(Lang).GetField("now", H).SetValue(null, null); Is(Lang.Now == "en", "English until somebody chooses");
        var table = Lang.Table("en"); Is(table.Select(t => t.Key).Distinct().Count() == table.Count && table.All(t => Russian.IsMatch(t.Key) && !Russian.IsMatch(t.Value)), table.Count + " texts, each once, each in English");
        Func<string, string> holes = s => string.Join("", Hole.Matches(s).Cast<Match>().Select(m => m.Value).OrderBy(x => x)); foreach (var l in Lang.All) { var odd = Lang.Table(l).FirstOrDefault(t => holes(t.Key) != holes(t.Value)); Is(odd.Key == null, "nothing gets lost in " + l + ": " + (odd.Key ?? "")); }
        Func<string, string> fill = s => Hole.Replace(s, m => "X:" + m.Value[1] + "."); foreach (var l in new[] { "ru", "en" }) { Lang.Set(l); foreach (var t in Lang.Table(l)) if (Lang.T(fill(t.Key)) != fill(t.Value)) throw new Exception("FAILED: taken for another text: " + t.Key + "\r\n    " + Lang.T(fill(t.Key))); } Is(true, "no text is taken for another one, whatever stands in it");
        Is(Lang.T("Копия не получилась. Не получилось скачать A с GitHub: x") == "The copy did not work out. Could not download A from GitHub: x" && Lang.T("Копия займёт 4,9 ГБ: E:\\Игры\r\nВ этой папке друг сможет менять что угодно.") == "The copy takes 4,9 GB: E:\\Игры\r\nYour friend can change anything in this folder." && Lang.T("C:\\x") == "C:\\x" && Lang.T(null) == null, "a text inside a text, several lines, and what is not a text at all");

        // The code itself: whatever Russian it holds must be in the table. Pieces around a name or a number count when they stand in a line of the table.
        var root = Environment.GetEnvironmentVariable("SEAT_ROOT") ?? "."; var keys = table.Select(t => t.Key).ToList(); var pieces = string.Join("\n", keys.Select(k => "\u0001" + Hole.Replace(k, "\u0001") + "\u0001")); var none = new List<string>(); int seen = 0; var used = new System.Text.StringBuilder();
        foreach (var f in Directory.GetFiles(Path.Combine(root, "src"), "*.cs").Concat(Directory.GetFiles(Path.Combine(root, "client"), "*.cs")).Concat(Directory.GetFiles(Path.Combine(root, "linux"), "*.cs")).Concat(Directory.GetFiles(Path.Combine(root, @"linux\host"), "*.cs")).Concat(Directory.GetFiles(Path.Combine(root, @"src\ui"), "*.xaml")))
        {
            if (Path.GetFileName(f) == "Lang.cs") continue; var text = File.ReadAllText(f); var found = f.EndsWith(".xaml") ? Regex.Matches(text, "=\"([^\"]*)\"").Cast<Match>().Select(m => m.Groups[1].Value.Replace("&#10;", "\n")) : Regex.Matches(text, "@\"((?:[^\"]|\"\")*)\"|\"((?:[^\"\\\\\n]|\\\\.)*)\"").Cast<Match>().Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value.Replace(@"\r", "").Replace(@"\n", "\n").Replace("\\\"", "\"").Replace(@"\\", @"\"));
            foreach (var s in found.Where(s => Russian.IsMatch(s) && !s.StartsWith(@"\A") && s != "Language / Язык" && !s.Contains("start the program again") && !s.StartsWith("Comment[ru]=")).SelectMany(s => s.Split('\n')).Where(s => Russian.IsMatch(s))) { seen++; used.Append(s).Append('\n'); if (!keys.Contains(s) && !pieces.Contains("\u0001" + s + "\u0001") && !pieces.Contains("\u0001" + s) && !pieces.Contains(s + "\u0001") && !pieces.Contains(s)) none.Add(Path.GetFileName(f) + ": " + s); }
        }
        Is(none.Count == 0, seen + " Russian texts in the code, all of them known" + string.Concat(none.Select(n => "\r\n    " + n))); var all = used.ToString(); var made = new[] { "Через общую сеть", "Напрямую через VPN", "Напрямую, мимо VPN", "Копирую: {0}%", "Обновляю: {0}%", "{0}: задержка {1} мс, потери {2}%, картинка {3} Мбит/с" }; /* put together from pieces */ var stale = keys.Except(made).Where(k => !Hole.Split(k).Where(p => Russian.IsMatch(p)).All(p => all.Contains(p.Trim()))).ToList(); Is(stale.Count == 0, "and no text is left over from earlier" + string.Concat(stale.Select(n => "\r\n    " + n)));

        // The windows, as they are drawn.
        Look.Start(); SeatPlay.List = Path.Combine(Path.GetTempPath(), "seat-no-list"); SeatPlay.Tongue = SeatPlay.List + "-language"; var panel = new SeatPanel(); Action<string, object> set = (n, v) => typeof(SeatPanel).GetField(n, H).SetValue(panel, v); var games = (List<Game>)typeof(SeatPanel).GetField("games", H).GetValue(panel); games.Clear(); set("trouble", ""); set("news", null); const string Name = "Моя игра";
        games.Add(new Game { name = Name, exe = @"C:\a\b.exe", folder = @"C:\a" }); games.Add(new Game { name = "Copy", exe = @"C:\c\b.exe", folder = @"C:\c", writes = true, origin = @"C:\a" }); games.Add(new Game { name = "Steam", exe = @"C:\s\b.exe", folder = @"C:\s", writes = true }); Action list = () => typeof(SeatPanel).GetMethod("List", H).Invoke(panel, null);
        var report = new Report { ids = new[] { "323 223 581 05  (Домашняя сеть)", "043 686 812 60  (Radmin)" }, password = "AAAA-BBBB-CCCC", warning = "Диск F:\\ от друга не закрыт. Отключите его или закройте и снова откройте место.\nОграничить кадры в играх друга не получилось." }; panel.Update(Phase.Failed, "", null); list(); Foreign(panel.Window, "the panel without the service", Name);
        set("service", StreamWriter.Null); foreach (var s in new[] { Tuple.Create(Phase.Closed, ""), Tuple.Create(Phase.Opening, "Закрываю от друга файлы на D:\\: 500 из 92 077. Это только в первый раз"), Tuple.Create(Phase.Open, "для друга, с 13:36"), Tuple.Create(Phase.Closing, ""), Tuple.Create(Phase.Failed, "Друг смог бы открыть D:\\x, поэтому место закрыто. Проверьте права на эту папку"), Tuple.Create(Phase.Closed, "друг смог бы открыть D:\\x") }) { panel.Update(s.Item1, s.Item2, null); panel.Update(s.Item1, s.Item2, report); list(); Foreign(panel.Window, "the panel, " + s.Item1, Name); }
        foreach (var way in new[] { "", "напрямую, мимо VPN", "напрямую через VPN", "через общую сеть", "напрямую" }) { panel.Update(Phase.Open, "", null); panel.Update(Phase.Open, "", new Report { ids = report.ids, password = "x", guest = "26.1.1.1", game = way == "напрямую" ? "Game" : "", way = way, ping = 48, lost = 1, kbps = way == "напрямую" ? 0 : 7100, paused = way == "напрямую" }); Foreign(panel.Window, "the panel, connected " + (way == "" ? "by the old way" : Lang.T(way)), Name); }
        set("busy", games[0]); set("busyText", "Копирую: 43%"); list(); Foreign(panel.Window, "the panel while copying", Name); set("busy", null); var state = panel.Window.Find<TextBlock>("State"); panel.Update(Phase.Closed, "", null); panel.Update(Phase.Closed, "", report);

        string before = state.Text; Lang.Choose("ru"); Is(before == "Closed" && state.Text == "Закрыто" && panel.Window.Find<TextBlock>("Idle").Text.StartsWith("Здесь") && Shown(panel.Window).Contains("Игры для друга"), "chosen Russian: the open window changes at once"); using (var k = Registry.CurrentUser.OpenSubKey(Lang.Key)) Is((string)k.GetValue("Language") == "ru", "and it is remembered");
        Is(Shown(panel.Window).Contains("Домашняя сеть") && Lang.T("Windows did not let SeatGuest in within 60 s") == "Windows не пустила SeatGuest за 60 с", "the texts of the original program are Russian then, too"); Lang.Choose("en"); Is(state.Text == "Closed" && !Shown(panel.Window).Any(s => s.Contains("Игры для")), "and back");

        var play = new SeatPlay(); play.Fill(new Game[0]); play.Fill(new List<Opened> { new Opened { Window = new IntPtr(1), Title = "Game", Pid = -1 } }); foreach (var say in new[] { "Game уже запущена. Её окно может появиться не сразу.", "Game запускается, это может занять минуту.", "Game не запустилась: x" }) { typeof(SeatPlay).GetMethod("Say", H).Invoke(play, new object[] { say }); Foreign(play.Window, "the friend's desktop, " + Lang.T(say)); } Foreign(play.Bar, "the taskbar", "Язык");
        File.WriteAllText(SeatPlay.Tongue, "ru"); typeof(SeatPlay).GetMethod("Look1", H).Invoke(play, null); Is(Lang.Now == "ru" && play.Bar.Find<Button>("Tongue").Content as string == "RU" && play.Bar.Find<TextBlock>("Eyes").Text.StartsWith("Хозяин"), "the desktop takes the language of the friend's program"); play.Bar.Find<Button>("Tongue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); typeof(SeatPlay).GetMethod("Look1", H).Invoke(play, null); Is(Lang.Now == "en", "and can be changed there until they connect again"); File.Delete(SeatPlay.Tongue);

        var friend = new Connect(); Foreign(friend.Window, "the friend's program"); foreach (var say in new[] { "Игра открыта. Выйти: Ctrl + Alt + Shift + Q\r\nНапрямую, мимо VPN, картинка 720p, 7,1 Мбит/с", "Связь оборвалась: x" }) { typeof(Connect).GetMethod("Say", H).Invoke(friend, new object[] { say, false }); Foreign(friend.Window, "it says: " + Lang.T(say).Replace("\r\n", " / ")); } Lang.Set("ru"); Is(friend.Window.Find<TextBlock>("Said").Text.StartsWith("Связь оборвалась"), "its last words change, too"); Lang.Set("en");
        lock (Lang.Missed) Lang.Missed.ExceptWith(new[] { Name, "E:\\Игры", "Language / Язык" }); Is(Lang.Missed.Count == 0, "nothing was shown without a translation" + string.Concat(Lang.Missed.Select(m => "\r\n    " + m)));
    }
}
