using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;

// Programs of other people that ours need. The version is fixed together with the checksum: a changed file is refused, wherever it came from.
class Package
{
    public string Name, Url, Sum, Main, Home; public long Size; public DateTime Chosen = new DateTime(2026, 12, 30); public string[] Skip = new string[0]; public bool Whole; /* the file itself is the program, not an archive */

    public static readonly Package Sunshine = new Package { Name = "Sunshine", Home = "LizardByte/Sunshine", Main = "sunshine.exe", Size = 38060196, Sum = "233008e46f4c0e501a586cbfd6c4fd4a4c0d414a0b5fc7f13c070eb92ec3824b", Skip = new[] { "scripts", "tools" },
        Url = "https://github.com/LizardByte/Sunshine/releases/download/v2026.914.233613/Sunshine-Windows-AMD64-lite.zip" };
#if NETCOREAPP
    public static readonly Package Moonlight = new Package { Name = "Moonlight", Home = "moonlight-stream/moonlight-qt", Main = "Moonlight.AppImage", Size = 54032888, Sum = "787b0dcbd42ae90620e76fb8d77d7c441ba6473a91c2d7fc3a0fc2466f992437", Whole = true,
        Url = "https://github.com/moonlight-stream/moonlight-qt/releases/download/v6.2.0/Moonlight-6.2.0-x86_64.AppImage" };
#else
    public static readonly Package Moonlight = new Package { Name = "Moonlight", Home = "moonlight-stream/moonlight-qt", Main = "Moonlight.exe", Size = 37242232, Sum = "6f91d268b41ed5ca8066d9d7578dc403b8db190991ff48f00b1700465f8f7ebf",
        Url = "https://github.com/moonlight-stream/moonlight-qt/releases/download/v6.2.0/MoonlightPortable-x64-6.2.0.zip" };
#endif
}

static class Fetch
{
    const string Mark = "second-seat.sum";
    static readonly StringComparison Loose = StringComparison.OrdinalIgnoreCase;

    // The mark is written last, so a half-unpacked folder does not count.
    public static bool Here(Package p, string folder) { var mark = Path.Combine(folder, Mark); return File.Exists(mark) && File.ReadAllText(mark) == p.Sum && File.Exists(Path.Combine(folder, p.Main)); }

    // Leaves the finished folder or nothing. tell(percent)
    public static void Bring(Package p, string folder, Action<int> tell)
    {
        if (Here(p, folder)) return; var part = folder + ".part"; if (Directory.Exists(part)) Directory.Delete(part, true); Directory.CreateDirectory(part);
        try
        {
            // The file stays open and locked from the first byte to the last unpacked one, so nobody can change it after the check.
            using (var zip = new FileStream(part + ".zip", FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose))
            {
                Load(p, zip, tell); zip.Position = 0; string sum; using (var sha = SHA256.Create()) sum = string.Concat(sha.ComputeHash(zip).Select(b => b.ToString("x2")));
                if (sum != p.Sum) throw new IOException(p.Name + ": скачался не тот файл, который опубликован. Ничего не установлено."); zip.Position = 0; if (p.Whole) using (var to = File.Create(Path.Combine(part, p.Main))) zip.CopyTo(to); else Unpack(p, zip, part);
            }
            File.WriteAllText(Path.Combine(part, Mark), p.Sum); if (Directory.Exists(folder)) Directory.Delete(folder, true); Directory.Move(part, folder);
        }
        finally { try { if (Directory.Exists(part)) Directory.Delete(part, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static void Load(Package p, Stream to, Action<int> tell)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; var ask = (HttpWebRequest)WebRequest.Create(p.Url); ask.UserAgent = "second-seat"; ask.Timeout = ask.ReadWriteTimeout = 30000;
        try
        {
            using (var answer = ask.GetResponse()) using (var from = answer.GetResponseStream())
            {
                var b = new byte[1 << 16]; long got = 0; int n, told = -1;
                while ((n = from.Read(b, 0, b.Length)) > 0) { got += n; if (got > p.Size) throw new IOException(p.Name + ": файл больше, чем опубликован."); to.Write(b, 0, n); var now = (int)(got * 100 / p.Size); if (now != told) tell(told = now); }
                if (got != p.Size) throw new IOException(p.Name + ": скачивание оборвалось. Попробуйте ещё раз.");
            }
        }
        catch (WebException e) { throw new IOException("Не получилось скачать " + p.Name + " с GitHub: " + e.Message, e); }
    }

    static void Unpack(Package p, Stream zip, string folder)
    {
        using (var all = new ZipArchive(zip, ZipArchiveMode.Read, true))
        {
            var main = all.Entries.FirstOrDefault(e => e.Name.Equals(p.Main, Loose)); if (main == null) throw new IOException(p.Name + ": в архиве нет " + p.Main); var root = main.FullName.Substring(0, main.FullName.Length - main.Name.Length); var home = Path.GetFullPath(folder) + "\\";
            foreach (var e in all.Entries.Where(e => e.Name != "" && e.FullName.StartsWith(root, StringComparison.Ordinal)))
            {
                var inside = e.FullName.Substring(root.Length); if (p.Skip.Contains(inside.Split('/')[0], StringComparer.OrdinalIgnoreCase)) continue;
                var path = Path.GetFullPath(Path.Combine(folder, inside.Replace('/', '\\'))); if (!path.StartsWith(home, Loose)) throw new IOException(p.Name + ": странное имя в архиве, " + e.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)); using (var from = e.Open()) using (var to = File.Create(path)) from.CopyTo(to);
            }
        }
    }
}
