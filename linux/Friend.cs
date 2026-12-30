using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

// The friend's program on Linux: what the window on Windows does, without a window. Page shows it, and so does the terminal.
partial class Connect
{
    public const string Releases = "https://github.com/Denuver/second-seat-online/releases/latest"; public static Version Mine { get { return typeof(Connect).Assembly.GetName().Version; } }
    readonly object one = new object(); string last = ""; bool wrong; int working; public volatile int Percent = -1; public volatile string Newer = ""; public Action<string, bool> Spoke = (text, bad) => { };
    // A question with two answers, 1 and 2. Whoever shows us gives the answer.
    public Func<string, string, string, string, int> Asks = (title, body, first, second) => 2;

    public void Pasted(string text) { if (Regex.Matches(text, "ID:").Count > 1) Say("В сообщении несколько ID, взят первый. Если не подключится, впишите ID вашей общей сети.", false); }
    public string Last1 { get { lock (one) return last; } } public bool Wrong { get { lock (one) return wrong; } } public bool Busy { get { return Volatile.Read(ref working) != 0; } }
    void Say(string text, bool bad) { lock (one) { last = text; wrong = bad; } Spoke(text, bad); }

    public static string Remember { get { try { return File.Exists(Last) ? File.ReadAllText(Last).Trim() : ""; } catch (IOException) { return ""; } catch (UnauthorizedAccessException) { return ""; } } }

    // The programs of the host and of the friend on Windows are one release and update each other. For Linux there is a page with files.
    bool Renew(Caller line, Welcome h) { if (h.Program != null && h.Program > Mine) Newer = "У друга версия " + h.Program.ToString(3) + ", у вас " + Mine.ToString(3) + ". Новая для Linux: " + Releases; return false; }

    // Moonlight comes from its own release and is unpacked once. Started as it is, it would need FUSE, which many systems no longer have.
    public void Prepare()
    {
        if (Own != null) return; if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64) throw new Refused("Готовый Moonlight есть только для Linux x86_64. Укажите свой в переменной SECOND_SEAT_MOONLIGHT.");
        if (!Fetch.Here(Package.Moonlight, folder)) { Say("Первый запуск: скачиваю Moonlight, 54 МБ", false); Directory.CreateDirectory(Path.GetDirectoryName(folder)); try { Fetch.Bring(Package.Moonlight, folder, n => Percent = n); } finally { Percent = -1; } }
        if (!File.Exists(Moonlight))
        {
            Say("Распаковываю Moonlight", false); var file = Path.Combine(folder, Package.Moonlight.Main); File.SetUnixFileMode(file, (UnixFileMode)Convert.ToInt32("755", 8));
            using (var p = Process.Start(new ProcessStartInfo(file, "--appimage-extract") { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true })) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0 || !File.Exists(Moonlight)) throw new Refused("Moonlight не распаковался. Хватает ли места на диске?"); }
        }
        var here = Path.Combine(folder, "portable.dat"); if (!File.Exists(here)) File.WriteAllText(here, ""); // its settings stay in this folder and do not mix with another Moonlight on this PC
        var good = Path.Combine(folder, "starts.txt"); if (File.Exists(good)) return; var none = Missing(); if (none != "") throw new Refused("Moonlight не запустится: в системе нет " + none + ". Установите недостающее из пакетов вашего дистрибутива и попробуйте ещё раз."); File.WriteAllText(good, "");
    }

    // The archive leaves out what every desktop has. Where something of it is missing all the same, Moonlight would just not appear. Only a start tells for sure:
    // a list of what it is linked with also names things it can do without.
    static string Missing()
    {
        string said; using (var p = Process.Start(new ProcessStartInfo(Moonlight, "--version") { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })) { p.OutputDataReceived += (s, e) => { }; p.BeginOutputReadLine(); var all = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(15000)) { p.Kill(true); return ""; } said = all.Result; }
        var first = Regex.Match(said, @"error while loading shared libraries: ([^:\s]+):"); if (first.Success) return first.Groups[1].Value; if (!said.Contains("no Qt platform plugin")) return "";
        // Moonlight itself starts, but its part for the screen does not load. That part can do without nothing it names.
        var root = Path.Combine(folder, "squashfs-root"); var part = Directory.GetFiles(root, "libqxcb.so", SearchOption.AllDirectories).FirstOrDefault(); if (part == null) return ""; var ask = new ProcessStartInfo("ldd") { ArgumentList = { part }, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; ask.Environment["LD_LIBRARY_PATH"] = Path.Combine(root, "usr", "lib");
        try { using (var p = Process.Start(ask)) { var list = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return string.Join(", ", Regex.Matches(list, @"^\s*(\S+) => not found", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct()); } } catch (System.ComponentModel.Win32Exception) { return ""; }
    }

    public string RoadText { get { return !Mullvad.Here ? null : Chosen == "yes" ? "Игра идёт мимо Mullvad. Изменить" : "Игра идёт через Mullvad. Изменить"; } }
    public void Decide(bool again)
    {
        if (!Mullvad.Here || !again && Chosen != "") return; var said = Asks("Пустить игру мимо Mullvad?", "Так задержка обычно меньше: данные не делают крюк через сервер VPN. Мимо пойдёт только сама игра, зашифрованная. Всё остальное останется в Mullvad.\n\nНо хозяин игры увидит ваш настоящий адрес, а ваш провайдер увидит, что вы обмениваетесь данными с его адресом. Если это для вас важно, оставьте игру в Mullvad.", "Мимо Mullvad", "Через Mullvad");
        if (said != 1 && said != 2) return; if (said == 1 && !File.Exists(Mullvad.Starter)) { Say("Mullvad не принял программу: " + Mullvad.Starter, true); return; } try { Directory.CreateDirectory(Home); File.WriteAllText(Choice, said == 1 ? "yes" : "no"); } catch (IOException e) { Say(e.Message, true); } catch (UnauthorizedAccessException e) { Say(e.Message, true); }
    }

    // true: the game was played to its end
    public bool Play(string id, string password)
    {
        var host = SeatId.Address(id); if (host == null) { Say(string.IsNullOrWhiteSpace(id) ? "Введите ID." : "В ID ошибка. Это 11 цифр, проверьте их.", true); return false; } if ((password ?? "").Count(char.IsLetterOrDigit) != 12) { Say("В пароле 12 букв и цифр.", true); return false; }
        if (Interlocked.CompareExchange(ref working, 1, 0) != 0) return false;
        try
        {
            Decide(false); Prepare(); Say("Подключаюсь", false); try { File.WriteAllText(Last, id); } catch (IOException) { } catch (UnauthorizedAccessException) { } Session(host, password); Say("Игра закончена.", false); return true;
        }
        catch (Refused e) { Say(e.Message, true); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is SocketException || e is ObjectDisposedException || e is InvalidOperationException || e is CryptographicException || e is System.ComponentModel.Win32Exception) { Say("Связь оборвалась: " + e.Message, true); }
        finally { Percent = -1; Volatile.Write(ref working, 0); } return false;
    }

    // Closes the game and tells the host that we have gone.
    public void Stop() { stop.Cancel(); for (int i = 0; i < 60 && Busy; i++) Thread.Sleep(100); }

    public static string Private { get { Launch.Private(Home); return Home; } }
}
