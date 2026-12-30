using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// The common look of all windows. The layouts are in ui\*.xaml and travel inside the program.
static class Look
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIconsW(string file, int index, int width, int height, IntPtr[] icons, IntPtr ids, uint count, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);

    static object Read(string name) { using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) { if (s == null) throw new FileNotFoundException(name); return XamlReader.Load(s); } }

    public static Application Start() { var a = Application.Current ?? new Application(); a.ShutdownMode = ShutdownMode.OnExplicitShutdown; if (a.Resources.MergedDictionaries.Count == 0) a.Resources.MergedDictionaries.Add((ResourceDictionary)Read("Theme.xaml")); return a; }

    public static Window Window(string name)
    {
        var w = (Window)Read(name); var words = new List<Action>(); Learn(w, words); Action speak = () => { foreach (var x in words) x(); }; speak(); Lang.Changed += speak; w.Closed += (s, e) => Lang.Changed -= speak; w.SourceInitialized += (s, e) =>
        {
            // A dark title bar in the colour of the window. Older Windows ignores what it does not know.
            const int Dark = 20, Caption = 35; int on = 1, colour = 0x17120E; var h = new WindowInteropHelper(w).Handle; DwmSetWindowAttribute(h, Dark, ref on, 4); DwmSetWindowAttribute(h, Caption, ref colour, 4);
        };
        try { w.Icon = Icon(Assembly.GetExecutingAssembly().Location, 32); } catch (Exception e) { if (!(e is IOException || e is ArgumentException)) throw; } return w;
    }

    // The texts of a layout, to be set again whenever the language changes.
    static void Learn(object at, List<Action> words)
    {
        var d = at as DependencyObject; if (d == null) return; Action<DependencyProperty> keep = p => { var text = d.GetValue(p) as string; if (!string.IsNullOrEmpty(text) && d.ReadLocalValue(p) is string) words.Add(() => d.SetValue(p, Lang.T(text))); };
        if (d is TextBlock) keep(TextBlock.TextProperty); if (d is ContentControl) keep(ContentControl.ContentProperty); if (d is Window) keep(System.Windows.Window.TitleProperty); if (d is FrameworkElement) keep(FrameworkElement.ToolTipProperty); keep(System.Windows.Automation.AutomationProperties.NameProperty);
        foreach (var inner in LogicalTreeHelper.GetChildren(d)) Learn(inner, words);
    }

    // EN | RU
    public static void Tongues(Panel row) { Action fill = () => Choice(row, Array.ConvertAll(Lang.All, l => l.ToUpperInvariant()), Array.IndexOf(Lang.All, Lang.Now), i => row.Dispatcher.BeginInvoke((Action)(() => Lang.Choose(Lang.All[i])))); fill(); Lang.Changed += fill; }

    public static T Find<T>(this Window w, string name) where T : class { var o = w.FindName(name) as T; if (o == null) throw new InvalidOperationException("no " + name); return o; }
    public static Brush Brush(string name) { return (Brush)Application.Current.Resources[name]; }
    public static Style Style(string name) { var s = Application.Current.Resources[name] as Style; if (s == null) throw new InvalidOperationException("no style " + name); return s; }
    public static Style Plain { get { return (Style)Application.Current.Resources[typeof(Button)]; } }

    // null: the file has no picture
    public static ImageSource Icon(string file, int size)
    {
        var icons = new IntPtr[1]; if (PrivateExtractIconsW(file, 0, size, size, icons, IntPtr.Zero, 1, 0) != 1 || icons[0] == IntPtr.Zero) return null;
        try { var i = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); i.Freeze(); return i; } finally { DestroyIcon(icons[0]); }
    }

    // 1: yes, 2: the other one, 0: no
    public static int Ask(Window over, string title, string body, string yes, string other, string no)
    {
        var w = Window("Ask.xaml"); if (over != null && over.IsVisible) w.Owner = over; else w.WindowStartupLocation = WindowStartupLocation.CenterScreen; int said = 0; w.Find<TextBlock>("Title").Text = Lang.T(title); w.Find<TextBlock>("Body").Text = Lang.T(body);
        Action<string, string, int> button = (name, text, value) => { var b = w.Find<Button>(name); if (text == null) { b.Visibility = Visibility.Collapsed; return; } b.Content = Lang.T(text); b.Click += (s, e) => { said = value; w.Close(); }; }; button("Yes", yes, 1); button("Other", other, 2); button("No", no, 0);
        w.ShowDialog(); return said;
    }

    // One of several values next to each other.
    public static void Choice(Panel row, string[] names, int chosen, Action<int> picked) { row.Children.Clear(); var group = Guid.NewGuid().ToString(); for (int i = 0; i < names.Length; i++) { int n = i; var r = new RadioButton { Content = Lang.T(names[i]), GroupName = group, Style = Style("Pick"), IsChecked = i == chosen }; r.Checked += (s, e) => picked(n); row.Children.Add(r); } }
}
