using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Program
{
    const string Help = "second-seat-host                 opens the control panel in the browser\nsecond-seat-host --text          stays in the terminal: opens the place with the saved settings, Ctrl+C closes it\nsecond-seat-host --add <file that starts the game> [folder of the whole game] [name]\nsecond-seat-host --menu          adds it to the menu of applications\nsecond-seat-host --language en|ru\nsecond-seat-host --remove        takes away everything it has made, the friend's saves as well";
    static string Mine { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    static int Main(string[] a)
    {
        Console.OutputEncoding = new UTF8Encoding(false); int port; if (int.TryParse(Environment.GetEnvironmentVariable("SECOND_SEAT_DOOR"), out port)) Handshake.Door = port; // for the tests
        if (a.Length > 0 && (a[0] == "--help" || a[0] == "-h")) { Console.WriteLine(Help); return 0; } if (a.Length > 0 && a[0] == "--version") { Console.WriteLine(Mine); return 0; }
        var home = Lang.Data; Launch.Private(home); if (a.Length > 0 && a[0] == "--menu") { Menu(); Console.WriteLine(Lang.T("Добавлено в меню приложений")); return 0; } if (a.Length > 1 && a[0] == "--language" && Lang.All.Contains(a[1])) { Lang.Choose(a[1]); return 0; }
        var add = a.Length > 1 && a[0] == "--add"; if (a.Length > 0 && !add && a[0] != "--text" && a[0] != "--remove") { Console.Error.WriteLine(Help); return 2; }

        using (var one = Launch.One(home, "host", a.Length == 0)) try
            {
                if (one == null) { if (a.Length == 0) return 0; Console.Error.WriteLine(Lang.T("Программа уже запущена. Сначала закройте её.")); return 1; }
                if (a.Length > 0 && a[0] == "--remove") { Wolf.Remove(); File.Delete(Path.Combine(home, "host.json")); return 0; }
                var h = new Host(); if (add) { var run = Path.GetFullPath(a[1]); var no = Panel.Add(h, a.Length > 3 ? a[3] : Path.GetFileNameWithoutExtension(run), a.Length > 2 ? Path.GetFullPath(a[2]) : Path.GetDirectoryName(run), run); if (no != null) Console.Error.WriteLine(Lang.T(no)); return no == null ? 0 : 1; }
                using (new Timer(_ => h.Look(), null, 5000, 5000)) return a.Length > 0 ? Text(h) : Window(h, one);
            }
            catch (Trouble e) { Console.Error.WriteLine(Lang.T(e.Message)); return 1; }
    }

    static int Window(Host h, Launch one)
    {
        using (var panel = new Panel(h, Menu, Mine)) using (Launch.On(panel.Closed.Set))
        {
            Launch.Browser(panel.Link()); while (!panel.Closed.Wait(400)) { if (one.Called) Launch.Browser(panel.Link()); if (panel.Left) break; } Thread.Sleep(300); h.Close();
        }
        return 0;
    }

    static int Text(Host h)
    {
        var over = new ManualResetEventSlim(); using (Launch.On(over.Set))
        {
            var work = new Thread(h.Open) { IsBackground = true }; work.Start(); var last = ""; while (!over.Wait(200))
            {
                var now = h.Phase == "open" ? Lang.T(h.Guest == "" ? "Открыто, жду друга" : "Друг здесь") : Lang.T(h.Text); if (now != last && now != "") { Console.WriteLine(now); if (h.Phase == "open" && last != "" && h.Guest == "") { foreach (var i in Net.Addresses()) Console.WriteLine("ID: " + SeatId.Of(i.Value) + "  (" + Lang.T(i.Key) + ")"); Console.WriteLine(Lang.T("Пароль") + ": " + h.S.Password); if (h.Warning != "") Console.WriteLine(Lang.T(h.Warning)); } last = now; } if (!work.IsAlive && h.Idle) break;
            }
            var failed = h.Phase == "failed"; h.Close(); return failed ? 1 : 0;
        }
    }

    static void Menu() { Launch.Menu("second-seat-host", "Second seat, host", "Let a friend play on this PC", "Comment[ru]=Пустить друга играть на этом ПК", "<path fill=\"#36d399\" d=\"M8 14h22a3 3 0 0 1 3 3v14a3 3 0 0 1-3 3H8a3 3 0 0 1-3-3V17a3 3 0 0 1 3-3zM15 34h8v5h-8zM11 39h16v4H11z\"/><path fill=\"#93a2b2\" d=\"M37 22h18a3 3 0 0 1 3 3v12a3 3 0 0 1-3 3H37a3 3 0 0 1-3-3V25a3 3 0 0 1 3-3zM42 40h8v5h-8zM39 45h14v4H39z\"/>"); }
}
