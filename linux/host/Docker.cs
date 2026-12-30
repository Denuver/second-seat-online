using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Docker's own command line program. Nothing goes through a shell, so no name of a folder can turn into a command.
static class Docker
{
    public static readonly string Exe = Environment.GetEnvironmentVariable("SECOND_SEAT_DOCKER") ?? "docker";

    // Before version 28 a neighbour in the home network could reach a port that is published for this PC only.
    public static bool Old;

    static ProcessStartInfo How(string[] a) { var p = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 }; foreach (var x in a) p.ArgumentList.Add(x); return p; }

    public static int Try(int seconds, out string said, params string[] a)
    {
        try { using (var p = Process.Start(How(a))) { var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(seconds * 1000)) { p.Kill(true); said = "docker " + a[0] + ": no answer"; return -1; } said = (p.ExitCode != 0 ? e.Result + o.Result : a[0] == "logs" ? o.Result + e.Result : o.Result).Trim(); return p.ExitCode; } }
        catch (System.ComponentModel.Win32Exception) { throw new Trouble("Нужен Docker. Установите его: https://docs.docker.com/engine/install"); }
    }

    public static string Must(int seconds, params string[] a) { string said; if (Try(seconds, out said, a) != 0) throw new Trouble("Docker не выполнил «" + a[0] + "»: " + said.Split('\n').Last(l => l.Trim() != "")); return said; }

    public static void Check()
    {
        string said; if (Try(20, out said, "version", "--format", "{{.Server.Version}}") != 0) throw new Trouble(said.Contains("permission denied") ? "Docker не пускает эту учётную запись. Выполните: sudo usermod -aG docker $USER, затем выйдите из системы и войдите снова" : "Docker не отвечает. Запустите его: sudo systemctl enable --now docker");
        int major; Old = int.TryParse(said.Split('.')[0], out major) && major < 28;
        // Docker Desktop runs in a virtual machine without the graphics card, and the one from snap cannot see hidden folders.
        if (Exe != "docker") return; if (!File.Exists("/var/run/docker.sock") || Try(20, out said, "info", "--format", "{{.OperatingSystem}}") != 0 || said.Contains("Docker Desktop") || File.Exists("/snap/bin/docker") && !File.Exists("/usr/bin/docker")) throw new Trouble("Нужен обычный Docker Engine, не Docker Desktop и не из snap: https://docs.docker.com/engine/install");
    }

    // The images are named by their checksum, so what comes is what this version was made with.
    public static void Bring(string image, string name, Action<string> tell, Func<bool> stop)
    {
        string said; if (Try(20, out said, "image", "inspect", "--format", "{{.Id}}", image) == 0) return; tell("Скачиваю: " + name); var last = "";
        using (var p = Process.Start(How(new[] { "pull", image })))
        {
            var done = 0; p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) last = e.Data; }; p.OutputDataReceived += (s, e) => { if (e.Data != null && Regex.IsMatch(e.Data, ": Pull complete")) tell("Скачиваю: " + name + ", частей готово: " + ++done); }; p.BeginErrorReadLine(); p.BeginOutputReadLine();
            while (!p.WaitForExit(300)) if (stop()) { p.Kill(true); throw new OperationCanceledException(); } p.WaitForExit(); if (p.ExitCode != 0) throw new Trouble("Не получилось скачать " + name + ": " + last);
        }
    }
}
