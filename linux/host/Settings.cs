using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// What went wrong, in words for the owner.
class Trouble : Exception { public Trouble(string why) : base(why) { } }

// What the line needs to know, see Ways.cs.
class RemoteConfig { public int port; public bool direct = true; }

class Game
{
    public string Name = "", Folder = "", Run = "";
    // The friend's changes to this game are kept under this name, also when the list is changed.
    public string Key { get { return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Folder))).Substring(0, 16).ToLowerInvariant(); } }
}

// Everything the owner has chosen. The file is for this account only: the password is in it.
class Settings
{
    public string Password = Handshake.NewPassword(), Size = "1920x1080", Kind = "desktop"; public int Fps = 60, Mbps = 30, Cpu = 50; public bool Direct = true; public List<Game> Games = new List<Game>();
    public static readonly string[] Sizes = { "1280x720", "1920x1080", "2560x1440" }; public static readonly int[] Rates = { 30, 60 }, Speeds = { 10, 20, 30, 50, 80 }, Shares = { 25, 50, 75, 100 };
    static string Place { get { return Path.Combine(Lang.Data, "host.json"); } }

    public static Settings Load()
    {
        var s = new Settings(); if (!File.Exists(Place)) { s.Save(); return s; }
        try
        {
            using (var all = JsonDocument.Parse(File.ReadAllText(Place)))
            {
                var r = all.RootElement; Func<string, string> text = n => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; Func<string, int[], int, int> pick = (n, of, or) => r.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) && of.Contains(i) ? i : or;
                s.Password = text("password") ?? s.Password; s.Size = Sizes.Contains(text("size")) ? text("size") : s.Size; s.Kind = text("kind") == "steam" ? "steam" : "desktop"; s.Fps = pick("fps", Rates, 60); s.Mbps = pick("mbps", Speeds, 30); s.Cpu = pick("cpu", Shares, 50); s.Direct = !r.TryGetProperty("direct", out var d) || d.ValueKind != JsonValueKind.False;
                if (r.TryGetProperty("games", out var games) && games.ValueKind == JsonValueKind.Array) foreach (var g in games.EnumerateArray()) s.Games.Add(new Game { Name = g.GetProperty("name").GetString(), Folder = g.GetProperty("folder").GetString(), Run = g.GetProperty("run").GetString() });
            }
        }
        catch (Exception e) when (e is JsonException || e is InvalidOperationException || e is KeyNotFoundException) { throw new Trouble("Настройки не читаются: " + Place); } return s;
    }

    public void Save()
    {
        using (var to = new MemoryStream())
        {
            using (var j = new Utf8JsonWriter(to, new JsonWriterOptions { Indented = true }))
            {
                j.WriteStartObject(); j.WriteString("password", Password); j.WriteString("size", Size); j.WriteString("kind", Kind); j.WriteNumber("fps", Fps); j.WriteNumber("mbps", Mbps); j.WriteNumber("cpu", Cpu); j.WriteBoolean("direct", Direct);
                j.WriteStartArray("games"); foreach (var g in Games) { j.WriteStartObject(); j.WriteString("name", g.Name); j.WriteString("folder", g.Folder); j.WriteString("run", g.Run); j.WriteEndObject(); } j.WriteEndArray(); j.WriteEndObject();
            }
            var fresh = Place + ".new"; File.Delete(fresh); var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write }; if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; using (var f = new FileStream(fresh, how)) f.Write(to.ToArray()); File.Move(fresh, Place, true);
        }
    }

    // Where the friend's container must never look: the system and the owner's home as a whole.
    static readonly string[] System1 = { "/bin", "/boot", "/dev", "/etc", "/lib", "/lib64", "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var", "/tmp" };

    // Follows links to where the folder really is. A link inside it that leads out leads nowhere in the container.
    public static string Real(string path) { var full = Path.GetFullPath(path); var parts = new List<string>(); var at = Path.GetPathRoot(full); foreach (var p in full.Substring(at.Length).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)) { at = Path.Combine(at, p); var to = Directory.Exists(at) ? new DirectoryInfo(at).ResolveLinkTarget(true) : File.Exists(at) ? new FileInfo(at).ResolveLinkTarget(true) : null; if (to != null) at = to.FullName; } return Path.TrimEndingDirectorySeparator(at); }

    static bool Inside(string path, string folder) { return (path + "/").StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal); }

    public static bool Starts(string file) { return OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0; }

    // null: this game may be given
    public string Objection(Game g)
    {
        if (string.IsNullOrWhiteSpace(g.Name) || g.Name.Length > 60 || g.Name.Any(char.IsControl)) return "У игры нет названия или оно слишком длинное"; if (Games.Any(x => x != g && x.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase))) return "Игра с таким названием уже есть.";
        if (!Directory.Exists(g.Folder)) return "Нет папки " + g.Folder; if (g.Folder.IndexOfAny(new[] { ':', ',', '\\' }) >= (OperatingSystem.IsWindows() ? 99 : 0) || g.Folder.Any(char.IsControl) || g.Run.Any(char.IsControl)) return g.Name + ": в пути не должно быть двоеточий и запятых"; var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!OperatingSystem.IsWindows() && (System1.Any(s => Inside(g.Folder, s) || Inside(s, g.Folder)) || home != "" && Inside(home, g.Folder) || Inside(Lang.Data, g.Folder) || Inside(g.Folder, Lang.Data))) return g.Name + ": это системная или личная папка, положите игру в отдельную";
        if (!Inside(g.Run.Replace('\\', '/'), g.Folder.Replace('\\', '/')) || !File.Exists(g.Run)) return g.Name + ": нет файла " + g.Run; if (g.Run.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return g.Name + ": это игра для Windows. Её друг сможет запустить через свой Steam"; if (!Starts(g.Run)) return g.Name + ": этому файлу не разрешён запуск"; return null;
    }
}
