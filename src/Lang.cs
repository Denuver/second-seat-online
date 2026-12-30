using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
#if !NETCOREAPP
using Microsoft.Win32;
#endif

// The language of the windows. The texts in the code are Russian; what a person sees goes through T at the moment it is shown. So the service and the friend's
// program can go on sending each other the same words as before, and each side reads them in its own language.
// lang\en.txt: a Russian line, the English one under it, an empty line. {0} stands for anything, for example a name. lang\ru.txt is the other way round, for the
// few texts of the original program that are English in the code.
static class Lang
{
    public static readonly string[] All = { "en", "ru" }, Names = { "English", "Русский" }; public static string Key = @"Software\SecondSeat"; const string Value = "Language";
    static Dictionary<string, string> whole = new Dictionary<string, string>(); static List<KeyValuePair<Regex, string>> parts = new List<KeyValuePair<Regex, string>>(); static string now;
    public static event Action Changed; public static readonly HashSet<string> Missed = new HashSet<string>();
    static readonly Regex Russian = new Regex("[а-яёА-ЯЁ]"), Hole = new Regex(@"\{(\d)\}");

    // English until somebody chooses.
    public static string Now { get { if (now == null) Set(Saved); return now; } }
#if NETCOREAPP
    // In a new account this folder is not there yet, and without DoNotVerify the answer would be nothing at all: our files would land wherever the program was started.
    public static string Share { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify); } }
    // Where the programs on Linux keep their things: ~/.local/share/SecondSeat, unless the variable names another folder.
    public static readonly string Data = Path.Combine(Environment.GetEnvironmentVariable("SECOND_SEAT_HOME") ?? Share, "SecondSeat");
    static string Place { get { return Path.Combine(Data, "language.txt"); } }
    static string Saved { get { try { var v = File.ReadAllText(Place).Trim(); return All.Contains(v) ? v : All[0]; } catch (IOException) { return All[0]; } catch (UnauthorizedAccessException) { return All[0]; } } }
    static void Save(string language) { try { Directory.CreateDirectory(Path.GetDirectoryName(Place)); File.WriteAllText(Place, language); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
#else
    static string Saved { get { using (var k = Registry.CurrentUser.OpenSubKey(Key)) { var v = k == null ? null : k.GetValue(Value) as string; return All.Contains(v) ? v : All[0]; } } }
    static void Save(string language) { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(Value, language); }
#endif

    public static void Set(string language)
    {
        if (!All.Contains(language) || language == now) return; bool first = now == null; now = language; Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(now == "ru" ? "ru-RU" : "en-US");
        var table = Table(now); whole = table.Where(t => !Hole.IsMatch(t.Key)).ToDictionary(t => t.Key, t => t.Value);
        // The more words a pattern has, the earlier it is tried.
        parts = table.Where(t => Hole.IsMatch(t.Key)).OrderByDescending(t => Hole.Replace(t.Key, "").Length).Select(t => new KeyValuePair<Regex, string>(new Regex(@"\A" + string.Concat(Regex.Split(t.Key, @"(\{\d\})").Select(p => Hole.IsMatch(p) ? "(?<a" + p[1] + ">.*?)" : Regex.Escape(p))) + @"\z", RegexOptions.Singleline), t.Value)).ToList();
        if (!first && Changed != null) Changed();
    }

    public static void Choose(string language) { Save(language); Set(language); }
    // Another window of the same person may have changed it.
    public static void Again() { Set(Saved); }

    public static List<KeyValuePair<string, string>> Table(string language)
    {
        var all = new List<KeyValuePair<string, string>>(); using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(language + ".txt"))
        {
            if (s == null) return all; var lines = new StreamReader(s).ReadToEnd().Replace("\r", "").Split('\n').Where(l => l != "" && !l.StartsWith("#")).ToList(); if (lines.Count % 2 != 0) throw new InvalidDataException(language + ".txt: a line has no translation");
            for (int i = 0; i < lines.Count; i += 2) all.Add(new KeyValuePair<string, string>(lines[i], lines[i + 1])); return all;
        }
    }

    public static string T(string text)
    {
        if (string.IsNullOrEmpty(text)) return text; var language = Now; if (language == "en" && !Russian.IsMatch(text)) return text; // a path or a name
        if (text.IndexOf('\n') >= 0) return string.Join("\r\n", text.Replace("\r", "").Split('\n').Select(T));
        string done; if (whole.TryGetValue(text, out done)) return done;
        foreach (var p in parts) { var m = p.Key.Match(text); if (m.Success) return Hole.Replace(p.Value, h => T(m.Groups["a" + h.Groups[1].Value].Value)); }
        if (language == "en") lock (Missed) if (Missed.Count < 200) Missed.Add(text); return text;
    }
}
