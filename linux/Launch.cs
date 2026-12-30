using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

// What both programs for Linux need at the start: a folder of their own, one copy per person, the browser, the menu of applications.
sealed class Launch : IDisposable
{
    readonly FileStream mine; readonly string call; Launch(FileStream mine, string call) { this.mine = mine; this.call = call; }

    // Nobody else at this PC may look into it.
    public static void Private(string folder) { if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(folder); return; } const UnixFileMode us = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute; Directory.CreateDirectory(folder, us); File.SetUnixFileMode(folder, us); }

    // null: it is running already. The second copy only asks the first to show itself.
    public static Launch One(string home, string name, bool show)
    {
        var call = Path.Combine(home, name + ".call"); try { var s = new Launch(new FileStream(Path.Combine(home, name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), call); File.Delete(call); return s; } catch (IOException) { if (show) File.WriteAllText(call, ""); return null; }
    }
    public bool Called { get { if (!File.Exists(call)) return false; File.Delete(call); return true; } }
    public void Dispose() { mine.Dispose(); }

    // Ctrl+C, the end of the session, a closed terminal.
    public static IDisposable On(Action what) { return new Several(new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP }.Select(s => PosixSignalRegistration.Create(s, e => { e.Cancel = true; what(); })).ToList()); }
    sealed class Several : IDisposable { readonly List<PosixSignalRegistration> all; public Several(List<PosixSignalRegistration> all) { this.all = all; } public void Dispose() { foreach (var x in all) x.Dispose(); } }

    public static void Browser(string link)
    {
        Console.WriteLine(Lang.T("Если браузер не открылся, откройте этот адрес сами:") + " " + link); if (Environment.GetEnvironmentVariable("SECOND_SEAT_NO_BROWSER") != null) return;
        try { using (Process.Start(new ProcessStartInfo("xdg-open", link) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })) { } } catch (System.ComponentModel.Win32Exception) { }
    }

    // For this person only, nothing is changed in the system.
    public static void Menu(string file, string name, string about, string russian, string icon)
    {
        if (!OperatingSystem.IsLinux()) return; var share = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); var icons = Path.Combine(share, "icons/hicolor/scalable/apps"); var apps = Path.Combine(share, "applications"); Directory.CreateDirectory(icons); Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(icons, file + ".svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><rect width=\"64\" height=\"64\" rx=\"14\" fill=\"#0e1217\"/>" + icon + "</svg>\n");
        var exec = "\"" + Environment.ProcessPath.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%") + "\""; File.WriteAllText(Path.Combine(apps, file + ".desktop"), "[Desktop Entry]\nType=Application\nName=" + name + "\nComment=" + about + "\n" + russian + "\nExec=" + exec.Replace("\\", "\\\\") + "\nIcon=" + file + "\nTerminal=false\nCategories=Game;Network;\n");
    }
}
