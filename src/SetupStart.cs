using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

// The first window of the setup: where the second person plays from. Playing over the network is installed right here,
// a second seat at the same PC has more to choose and goes on in SetupForm.
class SetupStart
{
    readonly Window w = Look.Window("Setup.xaml"); bool here, busy, done; Action page;
    T At<T>(string name) where T : class { return w.Find<T>(name); }

    void Fact(string text) { var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Brush("Accent"), Margin = new Thickness(0, 7, 14, 0), VerticalAlignment = VerticalAlignment.Top }); row.Children.Add(new TextBlock { Text = Lang.T(text), FontSize = 15 }); At<StackPanel>("Facts").Children.Add(row); }
    void Page(string title, string about, bool choices) { page = () => Page(title, about, choices); At<TextBlock>("Title").Text = Lang.T(title); At<TextBlock>("About").Text = Lang.T(about); At<Grid>("Choices").Visibility = choices ? Visibility.Visible : Visibility.Collapsed; At<StackPanel>("Work").Visibility = choices ? Visibility.Collapsed : Visibility.Visible; }
    void Facts() { At<StackPanel>("Facts").Children.Clear(); Fact("Для друга появится отдельная учётная запись " + RemoteConfig.Guest + ". Ваши файлы и программы для неё закрыты."); Fact("Недостающая программа Sunshine, 38 МБ, скачается с GitHub и будет сверена по контрольной сумме."); Fact("Войти можно только по ID и паролю и только пока вы сами держите место открытым."); }
    void Buttons(bool remove) { At<Button>("Go").Content = Lang.T(done ? "Закрыть" : remove ? "Удалить" : Setup.Installed ? "Обновить" : "Установить"); At<Button>("Back").Content = Lang.T(remove ? "Отмена" : "Назад"); }
    public Window Window { get { return w; } }

    void Tell(string text, int percent) { w.Dispatcher.BeginInvoke((Action)(() => { if (done) return; At<TextBlock>("Said").Text = Lang.T(text); var bar = At<ProgressBar>("Bar"); bar.Visibility = percent < 0 ? Visibility.Collapsed : Visibility.Visible; bar.Value = Math.Max(0, percent); })); }

    async Task Do(Action work, string title, string about)
    {
        busy = true; var go = At<Button>("Go"); go.IsEnabled = At<Button>("Back").IsEnabled = false; At<TextBlock>("Said").Foreground = Look.Brush("Text");
        try { await Task.Run(work); done = true; Page(title, about, false); At<StackPanel>("Facts").Visibility = At<TextBlock>("Said").Visibility = At<ProgressBar>("Bar").Visibility = At<Button>("Back").Visibility = Visibility.Collapsed; go.Content = Lang.T("Закрыть"); }
        catch (Exception e) { Setup.Log("FAILED " + e); At<TextBlock>("Said").Text = Lang.T(e.Message); At<TextBlock>("Said").Foreground = Look.Brush("Danger"); At<ProgressBar>("Bar").Visibility = Visibility.Collapsed; At<Button>("Back").IsEnabled = true; }
        go.IsEnabled = true; busy = false;
    }

    public SetupStart(bool remove)
    {
        w.Closing += (s, e) => e.Cancel = busy; Look.Tongues(At<StackPanel>("Tongue")); Lang.Changed += () => { if (page != null) page(); Buttons(remove); if (!remove) Facts(); };
        if (remove)
        {
            Page("Удалить Second seat?", "Права на диски вернутся прежними. Учётные записи и файлы второго человека останутся.", false); Buttons(true); At<Button>("Back").Click += (s, e) => w.Close();
            At<Button>("Go").Click += async (s, e) => { if (done) w.Close(); else await Do(() => Setup.Remove(Tell), "Second seat удалён", "Всё возвращено, как было."); }; return;
        }
        Facts(); Buttons(false);
        At<Button>("Near").Click += (s, e) => { here = true; w.Close(); }; At<Button>("Far").Click += (s, e) => Page("Друг играет по сети", "Игры, ID и пароль будут в панели управления.", false); At<Button>("Back").Click += (s, e) => { At<TextBlock>("Said").Text = ""; Page("Откуда будет играть друг?", "Вы играете за этим ПК, а друг в это же время в своё, и ваших файлов он не увидит.", true); };
        At<Button>("Go").Click += async (s, e) => { if (done) w.Close(); else await Do(() => { var settings = Setup.Current; if (!settings.ContainsKey("remote")) { settings["remote"] = new Dictionary<string, object> { { "cpu", 50 }, { "gpu", true }, { "fps", 60 }, { "mbps", 30 }, { "games", new object[0] } }; settings["size"] = "1920x1080"; settings["scale"] = 100; settings.Remove("monitor"); } Setup.Install(settings, "", Tell); }, "Готово", "Сейчас откроется панель управления. Добавьте в ней игру и нажмите «Открыть для друга». Потом панель найдётся в меню «Пуск» под именем Second seat."); };
    }

    // true: the second person sits at this PC
    public static bool Run(bool remove) { Look.Start(); var s = new SetupStart(remove); s.w.ShowDialog(); return s.here; }
}
