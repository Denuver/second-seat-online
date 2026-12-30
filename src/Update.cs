using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Collections.Generic;

// The friend's program gets its new version from the host, over the connection that is already there. The host may be anybody who knows a password,
// so that is not enough: only a file signed on the PC where these programs are built is taken. The key stays there, here is its other half.
static class Update
{
    public static string Key = UpdateKey.Public;

    public static bool Genuine(byte[] program, byte[] signature)
    {
        try { using (var k = CngKey.Import(Convert.FromBase64String(Key), CngKeyBlobFormat.EccPublicBlob)) using (var e = new ECDsaCng(k) { HashAlgorithm = CngAlgorithm.Sha256 }) return e.VerifyData(program, signature); } catch (CryptographicException) { return false; } catch (FormatException) { return false; }
    }

    // null: not a program of ours
    public static Version Of(byte[] program)
    {
        // Only its name is read, from a file: a program can be loaded once, but looked at as often as one likes.
        var file = Path.Combine(Path.GetTempPath(), "seat-" + Guid.NewGuid().ToString("N") + ".tmp"); try { File.WriteAllBytes(file, program); var n = AssemblyName.GetAssemblyName(file); return n.Name == "SecondSeatConnect" ? n.Version : null; } catch (BadImageFormatException) { return null; } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; } finally { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    // The file to be replaced; the tests have one of their own.
    public static string Me = Assembly.GetExecutingAssembly().Location;
    public static Version Mine { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

    // Puts the new file in the place of the running one, which only has to step aside. Returns where the new one lies.
    public static string Replace(string me, byte[] program, string elsewhere)
    {
        var fresh = me + ".new"; var old = me + ".old";
        try { File.WriteAllBytes(fresh, program); if (File.Exists(old)) File.Delete(old); File.Move(me, old); try { File.Move(fresh, me); } catch { File.Move(old, me); throw; } return me; }
        catch (UnauthorizedAccessException) { } catch (IOException) { } try { if (File.Exists(fresh)) File.Delete(fresh); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Directory.CreateDirectory(elsewhere); var there = Path.Combine(elsewhere, "SecondSeatConnect.exe"); File.WriteAllBytes(there, program); return there; // a folder we may not write to
    }
}

// Asks GitHub, at most once a day, whether somebody has found a serious hole in the programs we bring along. Nothing is said about this PC.
static class News
{
    // Holes published after our version was chosen. null: nothing to worry about
    public static string Read(string answer, string name, DateTime chosen)
    {
        var all = new JavaScriptSerializer { MaxJsonLength = 1 << 24 }.DeserializeObject(answer) as object[]; if (all == null) return null; Func<object, string, object> of = (o, k) => { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) ? v : null; };
        var bad = all.Where(a => { DateTime when; var s = of(a, "severity") as string; return (s == "high" || s == "critical") && DateTime.TryParse(of(a, "published_at") as string, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out when) && when > chosen; }).ToList();
        return bad.Count == 0 ? null : "В " + name + " нашли серьёзную уязвимость (" + bad.Count + "), а у вас версия старше исправления. Пока не обновите программу, пускайте только тех, кому доверяете.";
    }

    public static string Look(string memory)
    {
        try
        {
            if (File.Exists(memory) && File.GetLastWriteTimeUtc(memory) > DateTime.UtcNow.AddHours(-20)) { var was = File.ReadAllText(memory); return was == "" ? null : was; } ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; var found = new List<string>();
            foreach (var p in new[] { Package.Sunshine, Package.Moonlight }) { var ask = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + p.Home + "/security-advisories?per_page=30"); ask.UserAgent = "second-seat"; ask.Timeout = ask.ReadWriteTimeout = 15000; using (var a = ask.GetResponse()) using (var r = new StreamReader(a.GetResponseStream())) { var n = Read(r.ReadToEnd(), p.Name, p.Chosen); if (n != null) found.Add(n); } }
            Directory.CreateDirectory(Path.GetDirectoryName(memory)); File.WriteAllText(memory, string.Join("\r\n", found)); return found.Count == 0 ? null : string.Join("\r\n", found);
        }
        catch (WebException) { return null; } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; } catch (ArgumentException) { return null; } catch (InvalidOperationException) { return null; }
    }
}
