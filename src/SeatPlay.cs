using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

// The windows that are open in this session, as a taskbar needs them.
class Opened
{
    delegate bool Each(IntPtr window, IntPtr more);
    [StructLayout(LayoutKind.Sequential)] struct Box { public int L, T, R, B; }
    [DllImport("user32")] static extern bool EnumWindows(Each each, IntPtr more);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32")] static extern bool IsHungAppWindow(IntPtr w);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr w, int which);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr w, int how);
    [DllImport("user32")] static extern bool PostMessageW(IntPtr w, uint message, IntPtr a, IntPtr b);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr w, out Box box);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr w, out int process);
    [DllImport("user32")] static extern int GetSystemMetrics(int which);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLong(IntPtr w, int what);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(IntPtr w, StringBuilder text, int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr w, int what, out int value, int size);
    const int Styles = -20, Owner = 4, Minimize = 6, Restore = 9, Cloaked = 14; const long Tool = 0x80, App = 0x40000, Quiet = 0x8000000;

    public IntPtr Window; public string Title; public int Pid; public bool Front, Small;

    public static List<Opened> All(Func<int, bool> skip)
    {
        var found = new List<Opened>(); var front = GetForegroundWindow();
        EnumWindows((w, more) =>
        {
            if (!IsWindowVisible(w)) return true; long style = GetWindowLong(w, Styles).ToInt64(); if ((style & App) == 0 && ((style & (Tool | Quiet)) != 0 || GetWindow(w, Owner) != IntPtr.Zero)) return true;
            int hidden; if (DwmGetWindowAttribute(w, Cloaked, out hidden, 4) == 0 && hidden != 0) return true; int pid; GetWindowThreadProcessId(w, out pid); if (skip(pid)) return true;
            var text = new StringBuilder(200); InternalGetWindowText(w, text, 200); if (text.Length == 0) return true; // read from Windows itself, so a program that hangs does not hang us
            found.Add(new Opened { Window = w, Title = text.ToString(), Pid = pid, Front = w == front, Small = IsIconic(w) }); return true;
        }, IntPtr.Zero);
        return found.OrderBy(o => o.Window.ToInt64()).ToList(); // the order must not jump about when another window comes to the front
    }

    public void Show() { if (Small) ShowWindowAsync(Window, Restore); SetForegroundWindow(Window); }
    public void Hide() { ShowWindowAsync(Window, Minimize); }
    public void Close() { const uint WmClose = 0x10; PostMessageW(Window, WmClose, IntPtr.Zero, IntPtr.Zero); }

    // A window that takes the whole screen wants no taskbar over it.
    public static bool Full(Func<int, bool> skip) { var w = GetForegroundWindow(); int pid; Box b; if (w == IntPtr.Zero || IsIconic(w)) return false; GetWindowThreadProcessId(w, out pid); return !skip(pid) && GetWindowRect(w, out b) && Covers(b.L, b.T, b.R, b.B, GetSystemMetrics(0), GetSystemMetrics(1)); }
    public static bool Covers(int left, int top, int right, int bottom, int wide, int high) { return left <= 0 && top <= 0 && right >= wide && bottom >= high; }
}

// What the friend sees: a desktop of their own, empty but for the games they were given, and a taskbar. It is ours and not the one of Windows, whose windows
// lead to files, settings and every other program.
class SeatPlay
{
    [StructLayout(LayoutKind.Sequential)] struct Box { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct Metrics { public int Size, Width, Gap, Down, Arrange; }
    [StructLayout(LayoutKind.Sequential)] struct Place { public IntPtr Window, After; public int X, Y, W, H; public uint Flags; }
    [DllImport("user32", EntryPoint = "SystemParametersInfoW", SetLastError = true)] static extern bool Area(int what, int a, ref Box b, int how);
    [DllImport("user32", EntryPoint = "SystemParametersInfoW", SetLastError = true)] static extern bool Small(int what, int a, ref Metrics b, int how);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLong(IntPtr w, int what);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLong(IntPtr w, int what, IntPtr value);

    public static string List = Path.Combine(Files.Data, "online.games.json"), Tongue = Path.Combine(Files.Data, "online.language.txt"); const int BarHeight = 48; static readonly int Me = Process.GetCurrentProcess().Id;
    readonly Window w = Look.Window("Play.xaml"), bar = Look.Window("Bar.xaml"); readonly ListBox shelf; readonly Dictionary<string, Process> running = new Dictionary<string, Process>(); readonly Dictionary<int, ImageSource> icons = new Dictionary<int, ImageSource>();
    DateTime seen, said, heard; string shown; List<Opened> open = new List<Opened>(); bool settled; double wide, high;

    public SeatPlay()
    {
        shelf = w.Find<ListBox>("Shelf"); w.Closing += (s, e) => e.Cancel = true; bar.Closing += (s, e) => e.Cancel = true; Size();
        w.SourceInitialized += (s, e) => HwndSource.FromHwnd(new WindowInteropHelper(w).Handle).AddHook(Below);
        bar.SourceInitialized += (s, e) => { const int Styles = -20; const long Tool = 0x80, Quiet = 0x8000000; var h = new WindowInteropHelper(bar).Handle; SetWindowLong(h, Styles, new IntPtr(GetWindowLong(h, Styles).ToInt64() | Tool | Quiet)); }; // a click on it does not take the keyboard away from the game
        shelf.MouseLeftButtonDown += (s, e) => shelf.SelectedItem = null; shelf.KeyDown += (s, e) => { var g = Chosen(); if (e.Key == Key.Enter && g != null) { e.Handled = true; Play(g); } };
        bar.Find<Button>("Desk").Click += (s, e) => Desk(); var tongue = bar.Find<Button>("Tongue"); Action name = () => { tongue.Content = Lang.Now.ToUpperInvariant(); shown = null; }; name(); Lang.Changed += name; tongue.Click += (s, e) => Lang.Choose(Lang.All[(Array.IndexOf(Lang.All, Lang.Now) + 1) % Lang.All.Length]); var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) }; look.Tick += (s, e) => { Look1(); if (settled) Windows(); }; look.Start(); Look1();
    }

    public Window Window { get { return w; } }
    public Window Bar { get { return bar; } }
    public static Game[] Given() { return new JavaScriptSerializer().Deserialize<Game[]>(File.ReadAllText(List)); }
    Game Chosen() { var i = shelf.SelectedItem as ListBoxItem; return i == null ? null : (Game)i.Tag; }

    // The desktop stays under all other windows, also when it is clicked.
    static IntPtr Below(IntPtr window, int message, IntPtr a, IntPtr b, ref bool handled)
    {
        const int Changing = 0x46; const uint KeepOrder = 4; if (message == Changing) { var p = (Place)Marshal.PtrToStructure(b, typeof(Place)); p.After = new IntPtr(1); p.Flags &= ~KeepOrder; Marshal.StructureToPtr(p, b, false); } return IntPtr.Zero;
    }

    void Size()
    {
        wide = SystemParameters.PrimaryScreenWidth; high = SystemParameters.PrimaryScreenHeight; w.Left = w.Top = 0; w.Width = wide; w.Height = high; bar.Left = 0; bar.Width = wide; bar.Top = high - BarHeight; if (settled) Settle();
    }

    // Windows of this session leave the taskbar free when they are made as large as possible, and minimised ones do not lie about on the desktop. Only for the friend's session and only until it ends.
    void Settle()
    {
        const int SetArea = 0x2F, SetSmall = 0x2C, Away = 8, Tell = 2; settled = true; var scale = PresentationSource.FromVisual(w); double k = scale == null ? 1 : scale.CompositionTarget.TransformToDevice.M22;
        var b = new Box { R = (int)Math.Round(wide * k), B = (int)Math.Round((high - BarHeight) * k) }; if (!Area(SetArea, 0, ref b, Tell)) Trace.WriteLine("work area " + Marshal.GetLastWin32Error());
        var m = new Metrics { Size = 20, Width = 154, Arrange = Away }; Small(SetSmall, m.Size, ref m, 0);
    }

    void Look1()
    {
        if (wide != SystemParameters.PrimaryScreenWidth || high != SystemParameters.PrimaryScreenHeight) Size(); var now = DateTime.Now; bar.Find<TextBlock>("Clock").Text = now.ToString("HH:mm"); bar.Find<TextBlock>("Day").Text = now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        if (said != DateTime.MinValue && DateTime.UtcNow - said > TimeSpan.FromSeconds(9)) { said = DateTime.MinValue; w.Find<Border>("Toast").Visibility = Visibility.Collapsed; }
        bool watched = Watched(); var eyes = bar.Find<TextBlock>("Eyes"); eyes.Text = Lang.T(watched ? "Хозяин ПК сейчас смотрит на этот экран" : "Хозяин ПК может видеть этот экран"); eyes.Foreground = bar.Find<System.Windows.Shapes.Ellipse>("Eye").Fill = Look.Brush(watched ? "Warn" : "Muted");
        // The language comes with the friend's program each time they connect; here it can be changed until then.
        try { var told = File.Exists(Tongue) ? File.GetLastWriteTimeUtc(Tongue) : heard; if (told != heard) { heard = told; Lang.Choose(File.ReadAllText(Tongue).Trim()); } } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { var written = File.GetLastWriteTimeUtc(List); if (written == seen) return; var games = Given(); seen = written; Fill(games); }
        catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { } catch (InvalidOperationException) { }
    }

    // The program that sends this screen to the owner's window keeps this event for as long as it runs.
    static bool Watched() { EventWaitHandle h; try { if (!EventWaitHandle.TryOpenExisting(@"Global\SeatViewReady", EventWaitHandleRights.Synchronize, out h)) return false; h.Dispose(); return true; } catch (UnauthorizedAccessException) { return true; } }

    bool Runs(string name) { Process p; try { return running.TryGetValue(name, out p) && p != null && !p.HasExited; } catch (InvalidOperationException) { return false; } }

    public void Fill(Game[] games)
    {
        var was = Chosen(); shelf.Items.Clear(); foreach (var g in games) shelf.Items.Add(Icon(g)); w.Find<TextBlock>("Empty").Visibility = games.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (was != null) shelf.SelectedItem = shelf.Items.Cast<ListBoxItem>().FirstOrDefault(i => ((Game)i.Tag).name == was.name);
    }

    ListBoxItem Icon(Game g)
    {
        ImageSource picture = null; try { picture = Look.Icon(g.exe, 96); } catch (ArgumentException) { } var inside = new StackPanel();
        inside.Children.Add(picture == null ? (UIElement)new Border { Width = 50, Height = 50, CornerRadius = new CornerRadius(10), Background = Look.Brush("Raised"), Child = new TextBlock { Text = g.name.Substring(0, 1).ToUpper(), FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } : new Image { Source = picture, Width = 50, Height = 50 });
        inside.Children.Add(new TextBlock { Text = g.name, FontSize = 13, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 36, Margin = new Thickness(0, 6, 0, 0), Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Opacity = 0.8 } });
        var item = new ListBoxItem { Content = inside, Tag = g, ToolTip = g.name }; AutomationProperties.SetName(item, g.name); item.MouseDoubleClick += (s, e) => { e.Handled = true; if (e.ChangedButton == MouseButton.Left) Play(g); }; return item;
    }

    void Say(string text) { w.Find<TextBlock>("Said").Text = Lang.T(text); w.Find<Border>("Toast").Visibility = Visibility.Visible; said = DateTime.UtcNow; }

    void Play(Game g)
    {
        if (Runs(g.name)) { var own = running[g.name].Id; var there = Opened.All(p => p != own).FirstOrDefault(); if (there != null) there.Show(); else Say(g.name + " уже запущена. Её окно может появиться не сразу."); return; }
        try { running[g.name] = Process.Start(new ProcessStartInfo(g.exe, g.args ?? "") { WorkingDirectory = Path.GetDirectoryName(g.exe), UseShellExecute = false }); Say(g.name + " запускается, это может занять минуту."); }
        catch (Win32Exception e) { Say(g.name + " не запустилась: " + e.Message); } catch (InvalidOperationException e) { Say(g.name + " не запустилась: " + e.Message); }
    }

    // Everything away, or, when nothing is in the way, everything back.
    void Desk() { var up = open.Where(o => !o.Small).ToList(); if (up.Count > 0) foreach (var o in up) o.Hide(); else foreach (var o in open) o.Show(); }

    void Windows()
    {
        Func<int, bool> ours = p => p == Me; bool full = Opened.Full(ours); if (full && bar.IsVisible) bar.Hide(); else if (!full && !bar.IsVisible) bar.Show(); Fill(Opened.All(ours));
    }

    public void Fill(List<Opened> now)
    {
        open = now; var all = string.Join("|", now.Select(o => o.Window + o.Title + o.Front)); if (all == shown) return; shown = all; var row = bar.Find<StackPanel>("Open"); row.Children.Clear(); foreach (var gone in icons.Keys.Where(k => now.All(o => o.Pid != k)).ToList()) icons.Remove(gone);
        double room = Math.Max(120, wide - 520), each = Math.Min(210, room / Math.Max(1, now.Count) - 6);
        foreach (var one in now)
        {
            var o = one; ImageSource picture; if (!icons.TryGetValue(o.Pid, out picture)) { picture = null; try { using (var p = Process.GetProcessById(o.Pid)) picture = Look.Icon(p.MainModule.FileName, 32); } catch (ArgumentException) { } catch (Win32Exception) { } catch (InvalidOperationException) { } icons[o.Pid] = picture; }
            var inside = new StackPanel { Orientation = Orientation.Horizontal }; if (picture != null) inside.Children.Add(new Image { Source = picture, Width = 20, Height = 20, Margin = new Thickness(0, 0, 9, 0) });
            if (each > 70) inside.Children.Add(new TextBlock { Text = o.Title, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = each - 54, VerticalAlignment = VerticalAlignment.Center });
            var close = new MenuItem { Header = Lang.T("Закрыть окно" )}; close.Click += (s, e) => o.Close(); var b = new Button { Content = inside, Style = Look.Style("Task"), Tag = o.Front ? "front" : null, ToolTip = o.Title, ContextMenu = new ContextMenu { Items = { close } } }; AutomationProperties.SetName(b, o.Title);
            b.Click += (s, e) => { if (o.Front && !o.Small) o.Hide(); else o.Show(); }; row.Children.Add(b);
        }
    }

    // The shell of the friend's account only marks that the sign-in is over. The service starts the screen itself and brings it back if it falls.
    public static void Wait() { Thread.Sleep(Timeout.Infinite); }
    public static void Run() { var app = Look.Start(); var p = new SeatPlay(); p.w.ContentRendered += (s, e) => { if (p.settled) return; p.Settle(); p.bar.Show(); p.shelf.Focus(); }; app.Run(p.w); }
}
