using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

// Opens and closes the place for the friend. The panel only asks, everything is done here.
class Host
{
    public readonly Settings S = Settings.Load(); public static readonly int Port = int.TryParse(Environment.GetEnvironmentVariable("SECOND_SEAT_PORT"), out var p) ? p : 47989; readonly object one = new object(); static readonly IPAddress Ear = IPAddress.TryParse(Environment.GetEnvironmentVariable("SECOND_SEAT_LISTEN"), out var e) ? e : IPAddress.Any; Wolf wolf; SeatGate gate; LineHost line; Gates gates; string seal; volatile bool stop; long left; int working;
    public volatile string Phase = "closed", Text = "";

    static readonly string Journal = Path.Combine(Lang.Data, "host.log"); public static void Note(string text) { lock (Journal) try { var f = new FileInfo(Journal); if (f.Exists && f.Length > 4 << 20) File.Move(Journal, Journal + ".old", true); File.AppendAllText(Journal, DateTime.Now.ToString("dd.MM HH:mm:ss.fff ") + text.Replace('\n', ' ') + "\n"); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    // How the friend is doing, for the panel.
    public volatile int Visits, Cpu, Memory; public volatile bool Paused; int looking;

    void Say(string phase, string text) { Phase = phase; Text = text; Note(phase + ": " + text); }
    public bool Idle { get { return Phase == "closed" || Phase == "failed"; } }
    public string Guest { get { var g = gate; var who = g == null ? null : g.Guest; return who == null ? "" : who.ToString(); } }
    public Quality How { get { var l = line; return l == null ? null : l.How; } }
    public string Warning { get { var w = wolf; return w == null ? "" : w.Warning; } }

    public void Open()
    {
        if (Interlocked.CompareExchange(ref working, 1, 0) != 0) return; stop = false; try
        {
            if (!Idle) return; Say("opening", "Проверяю защиту"); if (S.Kind == "desktop" && S.Games.Count == 0) throw new Trouble("Сначала выделите другу хотя бы одну игру в панели управления"); if (S.Kind == "desktop") foreach (var g in S.Games) { var no = S.Objection(g); if (no != null) throw new Trouble(no); } if (Net.Addresses().Count == 0) throw new Trouble("Компьютер не подключён к сети"); Docker.Check(); Wolf.Down();
            foreach (var p in new[] { Handshake.Door, Port - 5, Port, Port + 21 }) if (Net.Busy(p)) throw new Trouble("Порт " + p + " занят другой программой. Если это ваш собственный Sunshine, закройте его"); var w = new Wolf(Port, Note); w.Up(S, t => Say("opening", t), () => stop); wolf = w; seal = w.Seal(); if (stop) throw new OperationCanceledException();
            gates = new Gates(Ear, Port, Wolf.Shift, () => { var g = gate; return g == null ? null : g.Guest; }); line = new LineHost(new RemoteConfig { port = Port + Wolf.Shift, direct = S.Direct }, (who, more) => { }, Note); Doorway(); Say("open", "для друга, с " + DateTime.Now.ToString("HH:mm"));
        }
        catch (OperationCanceledException) { Down(); Say("closed", ""); }
        catch (Trouble e) { Down(); Say("failed", e.Message); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Net.Sockets.SocketException || e is InvalidOperationException || e is System.Security.Cryptography.CryptographicException) { Note("FAILED " + e); Down(); Say("failed", e.Message); }
        finally { Volatile.Write(ref working, 0); }
    }

    void Doorway()
    {
        if (gate != null) gate.Dispose(); line.Cut(); var w = wolf; var l = line; Func<string> welcome = () => "{\"port\":" + Port + ",\"app\":\"" + Wolf.App + "\",\"size\":\"" + S.Size + "\",\"fps\":" + S.Fps + ",\"kbps\":" + S.Mbps * 1000 + ",\"seal\":\"" + seal + "\",\"line\":" + Line.Port + "}";
        gate = new SeatGate(Handshake.Door, S.Password, welcome, (who, pin, name) => pin.Length == 4 && pin.All(char.IsAsciiDigit) && Safe(() => w.Pair(pin)), (who, came) => { if (!came) { l.Cut(); var g = gates; if (g != null) g.Shut(); } Interlocked.Exchange(ref left, came ? 0 : Environment.TickCount64); }, Note, l.Answer);
    }

    static bool Safe(Func<bool> what) { try { return what(); } catch (Exception e) { Note(e.Message); return false; } }

    void Down() { lock (one) { if (gate != null) gate.Dispose(); gate = null; if (line != null) line.Cut(); line = null; if (gates != null) gates.Dispose(); gates = null; wolf = null; try { Wolf.Down(); } catch (Trouble e) { Note(e.Message); } } }

    public void Close() { stop = true; for (int i = 0; i < 300 && Volatile.Read(ref working) != 0; i++) Thread.Sleep(100); if (Idle || Interlocked.CompareExchange(ref working, 1, 0) != 0) return; try { Say("closing", "Возвращаю всё, как было"); Down(); Say("closed", ""); } finally { Volatile.Write(ref working, 0); } }

    // Whoever was shown out must not come back with the old password.
    public void Fresh() { lock (one) { S.Password = Handshake.NewPassword(); S.Save(); if (Phase == "open") Doorway(); } }
    public void EndGame() { var w = wolf; if (w == null || Phase != "open") return; w.EndVisits(); Paused = false; }
    public void Pause() { if (Phase == "open" && Wolf.Freeze(!Paused)) { Paused = !Paused; Note(Paused ? "the friend's game stands still" : "the friend's game goes on"); } }

    // The owner's choices can be changed while the place is closed.
    public bool Change(Action<Settings> what) { lock (one) { if (!Idle || Volatile.Read(ref working) != 0) return false; what(S); S.Save(); return true; } }

    // Looked after every few seconds: has Wolf fallen over, is the friend gone for good, how much does their game take?
    public void Look()
    {
        if (Interlocked.CompareExchange(ref looking, 1, 0) != 0) return; try
        {
            var w = wolf; if (Phase != "open" || Volatile.Read(ref working) != 0 || w == null) { Visits = Cpu = Memory = 0; Paused = false; return; }
            if (!w.Alive) { if (Phase != "open" || Interlocked.CompareExchange(ref working, 1, 0) != 0) return; try { Note("Wolf has ended"); Down(); Say("failed", "Wolf не ответил. Подробности: docker logs " + Wolf.Engine); } finally { Volatile.Write(ref working, 0); } return; }
            var n = w.Visits(); if (n >= 0) Visits = n; int cpu, memory; if (n > 0 && Wolf.Load(out cpu, out memory)) { Cpu = cpu; Memory = memory; } else if (n == 0) { Cpu = Memory = 0; Paused = false; }
            var since = Interlocked.Read(ref left); if (since != 0 && Environment.TickCount64 - since > 600000) { Interlocked.Exchange(ref left, 0); Note("the friend is gone for ten minutes"); EndGame(); }
        }
        catch (Exception e) { Note("looking after: " + e.Message); } // an odd answer must not end the program while a friend is inside
        finally { Volatile.Write(ref looking, 0); }
    }
}
