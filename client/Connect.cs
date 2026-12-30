using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

// The friend's program: an ID, a password, a button. Pairing with Moonlight happens by itself.
partial class Connect
{
    readonly Window w = Look.Window("Connect.xaml"); readonly TextBox id, password; Task bringing; bool shaping;

    public Connect()
    {
        id = w.Find<TextBox>("Id"); password = w.Find<TextBox>("Password"); w.Find<Button>("Go").Click += async (s, e) => await Play(); Look.Tongues(w.Find<StackPanel>("Tongue")); Lang.Changed += () => { ShowRoad(); Say(last, wrong); }; w.Closing += (s, e) => stop.Cancel(); id.TextChanged += (s, e) => Shape(id, 11, IdShape); password.TextChanged += (s, e) => Shape(password, 12, PasswordShape); w.Find<Button>("Road").Click += (s, e) => { Decide(true); ShowRoad(); }; ShowRoad();
        foreach (var box in new[] { id, password }) DataObject.AddPastingHandler(box, Paste); w.Loaded += async (s, e) => { try { if (File.Exists(Last)) id.Text = File.ReadAllText(Last); } catch (IOException) { } catch (UnauthorizedAccessException) { } (id.Text == "" ? id : password).Focus(); await Guard(Prepare); };
    }

    public Window Window { get { return w; } }

    static string IdShape(string raw) { var d = new string(raw.Where(c => c >= '0' && c <= '9').ToArray()); return string.Join(" ", Enumerable.Range(0, (d.Length + 2) / 3).Select(i => d.Substring(i * 3, Math.Min(3, d.Length - i * 3)))); }
    static string PasswordShape(string raw) { var d = new string(raw.ToUpperInvariant().Where(c => c >= 'A' && c <= 'Z' || c >= '0' && c <= '9').ToArray()); return string.Join("-", Enumerable.Range(0, (d.Length + 3) / 4).Select(i => d.Substring(i * 4, Math.Min(4, d.Length - i * 4)))); }

    // Puts the gaps where they belong while the friend is typing, and leaves the cursor after the same letter.
    void Shape(TextBox box, int most, Func<string, string> shape)
    {
        if (shaping) return; shaping = true; try { Func<char, bool> counts = char.IsLetterOrDigit; int before = box.Text.Take(box.CaretIndex).Count(counts); var now = shape(box.Text); while (now.Count(counts) > most) now = now.Substring(0, now.Length - 1); if (now != box.Text) { box.Text = now; int at = 0; while (at < now.Length && before > 0) if (counts(now[at++])) before--; box.CaretIndex = at; } } finally { shaping = false; }
    }

    void Paste(object sender, DataObjectPastingEventArgs e) { var text = e.DataObject.GetData(DataFormats.UnicodeText) as string; var both = text == null ? null : Message(text); if (both == null) return; e.CancelCommand(); id.Text = both[0]; password.Text = both[1]; if (Regex.Matches(text, "ID:").Count > 1) Say("В сообщении несколько ID, взят первый. Если не подключится, впишите ID вашей общей сети.", false); }

    string last = ""; bool wrong;
    void Say(string text, bool bad) { if (!w.Dispatcher.CheckAccess()) { w.Dispatcher.BeginInvoke((Action)(() => Say(text, bad))); return; } last = text; wrong = bad; var said = w.Find<TextBlock>("Said"); said.Text = Lang.T(text); said.Foreground = Look.Brush(bad ? "Danger" : "Muted"); }

    // Begins as soon as the window opens, while the ID and the password are being typed.
    async Task Prepare()
    {
        if (Fetch.Here(Package.Moonlight, folder)) return; var bar = w.Find<ProgressBar>("Bar");
        if (bringing == null || bringing.IsFaulted) { Say("Первый запуск: скачиваю Moonlight, 37 МБ", false); bringing = Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(folder)); Fetch.Bring(Package.Moonlight, folder, n => w.Dispatcher.BeginInvoke((Action)(() => { bar.Visibility = Visibility.Visible; bar.Value = Math.Min(100, n); }))); }); }
        try { await bringing; Say("Всё готово.", false); } finally { bar.Visibility = Visibility.Hidden; }
    }

    // One question, one click: the new version comes from the host, and only when it carries the right signature. true: it has taken over from here
    bool Renew(Caller line, Welcome h)
    {
        var mine = Update.Mine; if (h.Program == null || h.Program <= mine) return false; var skip = Path.Combine(Home, "skip.txt"); try { if (File.Exists(skip) && File.ReadAllText(skip) == h.Program.ToString()) return false; } catch (IOException) { }
        var said = (int)w.Dispatcher.Invoke((Func<int>)(() => Look.Ask(w, "Обновить программу?", "У друга версия " + h.Program.ToString(3) + ", у вас " + mine.ToString(3) + ". Новая придёт прямо от него, это пара секунд. Потом игра откроется сама.", "Обновить", null, "Не сейчас"))); if (said != 1) { try { Directory.CreateDirectory(Home); File.WriteAllText(skip, h.Program.ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { } return false; }
        Say("Обновляю программу", false); var p = line.Program(); if (p == null) { Note("the host has no program to give"); return false; } if (!Update.Genuine(p[0], p[1])) { Say("Обновление не подписано как надо, поэтому не установлено. Возьмите новый файл у друга.", true); Thread.Sleep(3500); return false; } var v = Update.Of(p[0]); if (v == null || v <= mine) { Note("not newer: " + v); return false; }
        var there = Update.Replace(Update.Me, p[0], Home); string[] words = null; w.Dispatcher.Invoke((Action)(() => words = new[] { id.Text, password.Text })); if (Restart != null) { Restart(there); return true; }
        var next = Process.Start(new ProcessStartInfo(there, "updated") { UseShellExecute = false, RedirectStandardInput = true }); next.StandardInput.WriteLine(words[0]); next.StandardInput.WriteLine(words[1]); next.StandardInput.Close(); w.Dispatcher.BeginInvoke((Action)(() => w.Close())); return true;
    }

    // For the tests, which do not want a second window.
    public Action<string> Restart = null;

    // The new version goes on where the old one has stopped.
    public void Resume(string number, string word)
    {
        w.ContentRendered += async (s, e) => { id.Text = number ?? ""; password.Text = word ?? ""; await Play(); }; var old = System.Reflection.Assembly.GetExecutingAssembly().Location + ".old"; Task.Run(() => { for (int i = 0; i < 30 && File.Exists(old); i++) { try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } Thread.Sleep(500); } });
    }

    async Task Guard(Func<Task> work)
    {
        try { await work(); } catch (Refused e) { Say(e.Message, true); }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException || e is ObjectDisposedException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; Say(e is IOException && bringing != null && bringing.IsFaulted ? e.Message : "Связь оборвалась: " + e.Message, true); }
    }

    void ShowRoad() { var b = w.Find<Button>("Road"); b.Visibility = Mullvad.Here ? Visibility.Visible : Visibility.Collapsed; b.Content = Lang.T(Chosen == "yes" ? "Игра идёт мимо Mullvad. Изменить" : "Игра идёт через Mullvad. Изменить"); }

    // The friend decides, once, and can change it at any time.
    void Decide(bool again)
    {
        if (!Mullvad.Here || !again && Chosen != "") return; var said = Look.Ask(w, "Пустить игру мимо Mullvad?", "Так задержка обычно меньше: данные не делают крюк через сервер VPN. Мимо пойдёт только сама игра, зашифрованная. Всё остальное останется в Mullvad.\r\n\r\nНо хозяин игры увидит ваш настоящий адрес, а ваш провайдер увидит, что вы обмениваетесь данными с его адресом. Если это для вас важно, оставьте игру в Mullvad.", "Мимо Mullvad", "Через Mullvad", null); if (said == 0) return;
        try { Directory.CreateDirectory(Home); if (said == 2) Mullvad.Include(Past); File.WriteAllText(Choice, said == 1 ? "yes" : "no"); } catch (IOException e) { Say(e.Message, true); } catch (UnauthorizedAccessException e) { Say(e.Message, true); } catch (System.ComponentModel.Win32Exception e) { Say(e.Message, true); }
    }

    async Task Play()
    {
        var host = SeatId.Address(id.Text); if (host == null) { Say(id.Text == "" ? "Введите ID." : "В ID ошибка. Это 11 цифр, проверьте их.", true); id.Focus(); return; } if (password.Text.Count(char.IsLetterOrDigit) != 12) { Say("В пароле 12 букв и цифр.", true); password.Focus(); return; }
        if (Mullvad.Here && Chosen == "") { Decide(false); ShowRoad(); } var secret = password.Text; var go = w.Find<Button>("Go"); go.IsEnabled = id.IsEnabled = password.IsEnabled = w.Find<Button>("Road").IsEnabled = false;
        await Guard(async () => { await Prepare(); Say("Подключаюсь", false); try { File.WriteAllText(Last, id.Text); } catch (IOException) { } catch (UnauthorizedAccessException) { } await Task.Run(() => Session(host, secret)); Say("Игра закончена.", false); }); go.IsEnabled = id.IsEnabled = password.IsEnabled = w.Find<Button>("Road").IsEnabled = true;
    }

}
