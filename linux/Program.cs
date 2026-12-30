using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Program
{
    const string Help = "second-seat-connect            opens the program in the browser\nsecond-seat-connect --text [ID]  stays in the terminal; the password is asked for, or read from the input\nsecond-seat-connect --menu       adds it to the menu of applications\nsecond-seat-connect --language en|ru\n\nSECOND_SEAT_MOONLIGHT=<file>     use this Moonlight (6.0 or later) instead of fetching one";

    static int Main(string[] a)
    {
        if (a.Length > 1 && a[0] == "relay") { Relay.Run(a); return 0; } Console.OutputEncoding = new UTF8Encoding(false); int port; if (int.TryParse(Environment.GetEnvironmentVariable("SECOND_SEAT_DOOR"), out port)) Handshake.Door = port; // for the tests
        if (a.Length > 0 && (a[0] == "--help" || a[0] == "-h")) { Console.WriteLine(Help); return 0; } if (a.Length > 0 && a[0] == "--version") { Console.WriteLine(Connect.Mine.ToString(3)); return 0; }
        var home = Connect.Private; if (a.Length > 0 && a[0] == "--menu") { Menu(); Console.WriteLine(Lang.T("Добавлено в меню приложений")); return 0; } if (a.Length > 1 && a[0] == "--language" && Lang.All.Contains(a[1])) { Lang.Choose(a[1]); return 0; }
        bool screen = !OperatingSystem.IsLinux() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")); if (a.Length > 0 && a[0] == "--text" || a.Length == 0 && !screen) return Text(a.Length > 1 ? a[1] : null); if (a.Length > 0) { Console.Error.WriteLine(Help); return 2; }

        // One copy for one person. The second only asks the first to show itself.
        FileStream mine; var call = Path.Combine(home, "call"); try { mine = new FileStream(Path.Combine(home, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); } catch (IOException) { File.WriteAllText(call, ""); return 0; } File.Delete(call);
        var c = new Connect(); using (mine) using (var page = new Page(c, Menu)) using (On(PosixSignal.SIGINT, page)) using (On(PosixSignal.SIGTERM, page)) using (On(PosixSignal.SIGHUP, page))
        {
            Open(page.Link()); while (!page.Closed.Wait(400)) { if (File.Exists(call)) { File.Delete(call); Open(page.Link()); } if (page.Left) break; } Thread.Sleep(300); c.Stop();
        }
        return 0;
    }

    static PosixSignalRegistration On(PosixSignal what, Page page) { return PosixSignalRegistration.Create(what, e => { e.Cancel = true; page.Closed.Set(); }); }

    static void Open(string link)
    {
        Console.WriteLine(Lang.T("Если браузер не открылся, откройте этот адрес сами:") + " " + link); if (Environment.GetEnvironmentVariable("SECOND_SEAT_NO_BROWSER") != null) return;
        try { using (Process.Start(new ProcessStartInfo("xdg-open", link) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })) { } } catch (System.ComponentModel.Win32Exception) { }
    }

    static int Text(string id)
    {
        var c = new Connect(); int shown = -1; c.Spoke = (text, bad) => (bad ? Console.Error : Console.Out).WriteLine(Lang.T(text)); c.Asks = (title, body, first, second) => { Console.WriteLine("\n" + Lang.T(title) + "\n" + Lang.T(body) + "\n1) " + Lang.T(first) + "\n2) " + Lang.T(second)); Console.Write("1/2: "); return Console.ReadLine() == "1" ? 1 : 2; };
        using (var tell = new Timer(_ => { var p = c.Percent; if (p >= 0 && p / 10 != shown) { shown = p / 10; Console.WriteLine(p + "%"); } }, null, 500, 500)) using (PosixSignalRegistration.Create(PosixSignal.SIGINT, e => { e.Cancel = true; c.Stop(); Environment.Exit(130); })) using (PosixSignalRegistration.Create(PosixSignal.SIGTERM, e => { e.Cancel = true; c.Stop(); Environment.Exit(143); }))
        {
            if (string.IsNullOrEmpty(id)) { Console.Write("ID: "); id = Console.ReadLine() ?? ""; } if (!Console.IsInputRedirected) Console.Write(Lang.T("Пароль") + ": "); var password = Console.ReadLine(); var ok = c.Play(id, password); if (c.Newer != "") Console.WriteLine(Lang.T(c.Newer)); return ok ? 0 : 1;
        }
    }

    // For this person only, nothing is changed in the system.
    static void Menu()
    {
        if (!OperatingSystem.IsLinux()) return; var share = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); var icons = Path.Combine(share, "icons/hicolor/scalable/apps"); var apps = Path.Combine(share, "applications"); Directory.CreateDirectory(icons); Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(icons, "second-seat.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><rect width=\"64\" height=\"64\" rx=\"14\" fill=\"#0e1217\"/><path fill=\"#36d399\" d=\"M14 15h36a4 4 0 0 1 4 4v20a4 4 0 0 1-4 4H14a4 4 0 0 1-4-4V19a4 4 0 0 1 4-4zM26 43h12v5H26zM20 48h24v4H20z\"/><path fill=\"#05241a\" d=\"M27 22l13 7-13 7z\"/></svg>\n");
        var exec = "\"" + Environment.ProcessPath.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%") + "\""; File.WriteAllText(Path.Combine(apps, "second-seat.desktop"), "[Desktop Entry]\nType=Application\nName=Second seat\nComment=Play on a friend's PC\nComment[ru]=Играть на ПК друга\nExec=" + exec + "\nIcon=second-seat\nTerminal=false\nCategories=Game;Network;\n");
    }
}
