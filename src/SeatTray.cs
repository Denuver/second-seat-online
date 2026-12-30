using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class SeatTray : ApplicationContext
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    readonly NotifyIcon icon = new NotifyIcon { Visible = true }; readonly Control ui = new Control();
    readonly ToolStripMenuItem state = new ToolStripMenuItem { Enabled = false }, act = new ToolStripMenuItem(), manage = new ToolStripMenuItem { Visible = false }, tongue = new ToolStripMenuItem("Language"); string words = "";
    readonly System.Windows.Forms.Timer blink = new System.Windows.Forms.Timer { Interval = 450 };
    Phase phase = Phase.Closed; bool lit = true, known; volatile StreamWriter service; readonly SeatPause pause; Report report;

    SeatTray()
    {
        ui.CreateControl(); var handle = ui.Handle;
        icon.ContextMenuStrip = new ContextMenuStrip(); icon.ContextMenuStrip.Items.AddRange(new ToolStripItem[] { state, new ToolStripSeparator(), act, manage, tongue }); for (int i = 0; i < Lang.All.Length; i++) { var l = Lang.All[i]; var item = new ToolStripMenuItem(Lang.Names[i]); item.Click += (s, e) => Lang.Choose(l); tongue.DropDownItems.Add(item); } Lang.Changed += () => Show(phase, words); icon.ContextMenuStrip.Opening += (s, e) => { Lang.Again(); for (int i = 0; i < Lang.All.Length; i++) ((ToolStripMenuItem)tongue.DropDownItems[i]).Checked = Lang.All[i] == Lang.Now; }; manage.Click += (s, e) => Panel(); icon.BalloonTipClicked += (s, e) => { if (manage.Available) Panel(); };
        // Available, not Visible: a menu that is not on the screen calls all its items invisible.
        icon.MouseClick += (s, e) => { if (e.Button != MouseButtons.Left) return; if (manage.Available) Panel(); else typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(icon, null); };
        act.Click += (s, e) => Ask(phase == Phase.Closed || phase == Phase.Failed ? "open" : "close");
        blink.Tick += (s, e) => { lit = !lit; Draw(); };
        Show(Phase.Failed, "служба не отвечает"); new Thread(Listen) { IsBackground = true }.Start(); pause = new SeatPause(() => known ? phase : (Phase?)null);
    }

    static void Panel() { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "panel") { UseShellExecute = false }).Dispose(); } catch (System.ComponentModel.Win32Exception) { } }

    void Hear(string json)
    {
        var r = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Report>(json); manage.Visible = r.ids != null; if (r.ids == null) return;
        if (report != null && phase == Phase.Open && (report.guest ?? "") != (r.guest ?? "")) icon.ShowBalloonTip(5000, "Second seat", Lang.T(string.IsNullOrEmpty(r.guest) ? "Друг отключился" : "Друг подключился с адреса " + r.guest), ToolTipIcon.Info);
        report = r;
    }

    void Ask(string what) { try { var to = service; if (to != null) to.WriteLine(what); } catch (IOException) { } }

    void Listen()
    {
        while (true)
        {
            try
            {
                using (var pipe = Pipes.ToService(3000))
                {
                    service = Pipes.Writer(pipe); var from = Pipes.Reader(pipe); string line;
                    while ((line = from.ReadLine()) != null) { if (line.StartsWith("+")) { var json = line.Substring(1); ui.BeginInvoke((Action)(() => Hear(json))); continue; } var at = line.IndexOf('|'); var now = (Phase)Enum.Parse(typeof(Phase), line.Substring(0, at)); var text = line.Substring(at + 1); ui.BeginInvoke((Action)(() => { Show(now, text); known = true; })); }
                }
            }
            catch (IOException) { } catch (TimeoutException) { } catch (UnauthorizedAccessException) { }
            service = null; ui.BeginInvoke((Action)(() => { known = false; Show(Phase.Failed, "служба не отвечает"); })); Thread.Sleep(2000);
        }
    }

    void Show(Phase now, string text)
    {
        Lang.Again(); var fell = now == Phase.Failed && phase != Phase.Failed && known; phase = now; words = text; text = Lang.T(text); manage.Text = Lang.T("Панель управления");
        var name = now == Phase.Open ? "открыто" : now == Phase.Opening ? "открываю" : now == Phase.Closing ? "закрываю" : now == Phase.Failed ? "не получилось" : "закрыто";
        state.Text = "Second seat: " + Lang.T(name) + (text == "" ? "" : now == Phase.Open ? " " + text : ": " + text); icon.Text = state.Text.Length < 64 ? state.Text : state.Text.Substring(0, 62) + "…";
        act.Text = Lang.T(now == Phase.Open ? "Закрыть место" : now == Phase.Opening ? "Отмена" : now == Phase.Failed ? "Попробовать снова" : "Открыть место"); act.Enabled = now != Phase.Closing;
        blink.Enabled = now == Phase.Opening || now == Phase.Closing; lit = true; Draw();
        if (fell) icon.ShowBalloonTip(15000, "Second seat", text, ToolTipIcon.Warning);
    }

    void Draw()
    {
        var quiet = Color.FromArgb(140, 140, 140); var busy = phase == Phase.Opening || phase == Phase.Closing;
        var own = phase == Phase.Open ? Color.FromArgb(46, 190, 90) : phase == Phase.Failed ? Color.FromArgb(225, 70, 60) : busy && lit ? Color.FromArgb(240, 170, 30) : quiet;
        using (var picture = new Bitmap(32, 32)) using (var g = Graphics.FromImage(picture))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; Monitor(g, quiet, 1, false); Monitor(g, own, 17, phase != Phase.Closed);
            var fresh = picture.GetHicon(); var old = icon.Icon; icon.Icon = (Icon)Icon.FromHandle(fresh).Clone(); DestroyIcon(fresh); if (old != null) old.Dispose();
        }
    }

    static void Monitor(Graphics g, Color color, int x, bool filled)
    {
        using (var pen = new Pen(color, 3)) using (var brush = new SolidBrush(color))
        {
            if (filled) g.FillRectangle(brush, x, 6, 14, 14); else g.DrawRectangle(pen, x + 1.5f, 7.5f, 11, 11);
            g.FillRectangle(brush, x + 5, 20, 4, 4); g.FillRectangle(brush, x + 2, 24, 10, 3);
        }
    }

    public static void Run()
    {
        bool first; using (new Mutex(true, @"Local\SeatTray", out first)) { if (!first) { Panel(); return; } SetProcessDpiAwarenessContext((IntPtr)(-4)); Application.EnableVisualStyles(); Application.Run(new SeatTray()); }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] a)
    {
        if (a.Length > 0 && a[0] == "service") System.ServiceProcess.ServiceBase.Run(new SeatService(a[1]));
        else if (a.Length > 0 && a[0] == "link") SeatLink.Run(a[1], a[2]);
        else if (a.Length > 0 && a[0] == "shell") SeatPlay.Wait();
        else if (a.Length > 0 && a[0] == "play") SeatPlay.Run();
        else if (a.Length > 0 && a[0] == "panel") SeatPanel.Run();
        else if (a.Length > 1 && a[0] == "frames") Environment.Exit(FrameCap.Run(a[1]));
        else SeatTray.Run();
    }
}
