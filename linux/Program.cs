using System;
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

        using (var one = Launch.One(home, "friend", true)) if (one != null) { var c = new Connect(); using (var page = new Page(c, Menu)) using (Launch.On(page.Closed.Set)) { Launch.Browser(page.Link()); while (!page.Closed.Wait(400)) { if (one.Called) Launch.Browser(page.Link()); if (page.Left) break; } Thread.Sleep(300); c.Stop(); } }
        return 0;
    }

    static int Text(string id)
    {
        var c = new Connect(); int shown = -1; c.Spoke = (text, bad) => (bad ? Console.Error : Console.Out).WriteLine(Lang.T(text)); c.Asks = (title, body, first, second) => { Console.WriteLine("\n" + Lang.T(title) + "\n" + Lang.T(body) + "\n1) " + Lang.T(first) + "\n2) " + Lang.T(second)); Console.Write("1/2: "); return Console.ReadLine() == "1" ? 1 : 2; };
        using (var tell = new Timer(_ => { var p = c.Percent; if (p >= 0 && p / 10 != shown) { shown = p / 10; Console.WriteLine(p + "%"); } }, null, 500, 500)) using (PosixSignalRegistration.Create(PosixSignal.SIGINT, e => { e.Cancel = true; c.Stop(); Environment.Exit(130); })) using (PosixSignalRegistration.Create(PosixSignal.SIGTERM, e => { e.Cancel = true; c.Stop(); Environment.Exit(143); }))
        {
            if (string.IsNullOrEmpty(id)) { Console.Write("ID: "); id = Console.ReadLine() ?? ""; } if (!Console.IsInputRedirected) Console.Write(Lang.T("Пароль") + ": "); var password = Console.ReadLine(); var ok = c.Play(id, password); if (c.Newer != "") Console.WriteLine(Lang.T(c.Newer)); return ok ? 0 : 1;
        }
    }

    static void Menu() { Launch.Menu("second-seat", "Second seat", "Play on a friend's PC", "Comment[ru]=Играть на ПК друга", "<path fill=\"#36d399\" d=\"M14 15h36a4 4 0 0 1 4 4v20a4 4 0 0 1-4 4H14a4 4 0 0 1-4-4V19a4 4 0 0 1 4-4zM26 43h12v5H26zM20 48h24v4H20z\"/><path fill=\"#05241a\" d=\"M27 22l13 7-13 7z\"/>"); }
}
