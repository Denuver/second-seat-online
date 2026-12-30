using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// A copy of a game for the friend alone, as in a sandbox: they may change everything in it and nothing in the owner's. Then both can run the same game at once,
// each with settings and saves of their own, and play it together. Made by the owner's panel with the owner's rights.
static class Twin
{
    public const string Home = "FriendGames"; public const long Spare = 5L << 30; const string Part = ".part"; const uint Folder = 0x10, Link = 0x400, Missing = uint.MaxValue; const int There = 183, NoFile = 2, NoPath = 3;
    delegate uint Step(long total, long done, long streamTotal, long streamDone, uint stream, uint why, IntPtr from, IntPtr to, IntPtr more);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CopyFileExW(string from, string to, Step step, IntPtr more, IntPtr cancel, uint how);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateDirectoryW(string path, IntPtr rights);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool RemoveDirectoryW(string path);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DeleteFileW(string path);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileExW(string from, string to, uint how);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetFileAttributesW(string path, uint what);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFileAttributesW(string path);

    static IOException Bad(string path) { var e = new Win32Exception(); return new IOException(path + ": " + e.Message, e); }
    static void Need(string folder) { if (!CreateDirectoryW(Item.Long(folder), IntPtr.Zero) && Marshal.GetLastWin32Error() != There) throw Bad(folder); }

    // The disk of the game itself if it has room, otherwise the one with the most. null: no room anywhere
    public static string Place(string root, string name, long size, IEnumerable<KeyValuePair<string, long>> disks)
    {
        var fit = disks.Where(d => d.Value >= size + Spare).ToList(); if (fit.Count == 0) return null; var disk = fit.Where(d => Fence.Inside(root, d.Key)).Concat(fit.OrderByDescending(d => d.Value)).First().Key;
        var clean = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray()).Trim(' ', '.'); if (clean.Length > 60) clean = clean.Substring(0, 60).TrimEnd(' ', '.'); if (clean == "") clean = "Game";
        for (int i = 1; ; i++) { var to = Path.Combine(disk, Home, i == 1 ? clean : clean + " " + i); if (!Directory.Exists(to) && !File.Exists(to)) return to; }
    }

    public static List<KeyValuePair<string, long>> Disks() { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS").Select(d => new KeyValuePair<string, long>(d.Name, d.AvailableFreeSpace)).ToList(); }

    // What the original looked like when it was copied last. It lies with the owner, not next to the copy, where the friend could change it.
    public static string List(string copy) { using (var h = System.Security.Cryptography.SHA256.Create()) return Path.Combine(Lists, BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(copy.ToUpperInvariant())), 0, 8).Replace("-", "") + ".txt"); }
    public static string Lists = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"SecondSeat\copies");
    static void Write(string copy, List<Walk.Thing> all) { Directory.CreateDirectory(Lists); File.WriteAllLines(List(copy), all.Where(t => !t.Folder).Select(t => t.Size + "|" + t.Written + "|" + t.Path)); }

    static void Copy(string from, string to, Action<long> came, Func<bool> stop)
    {
        const uint Go = 0, Cancel = 1, NotOver = 1; const int Stopped = 1235; long before = 0; Step step = (total, done, x, y, stream, why, a, b, c) => { came(done - before); before = done; return stop() ? Cancel : Go; };
        bool ok = CopyFileExW(Item.Long(from), Item.Long(to), step, IntPtr.Zero, IntPtr.Zero, NotOver); var e = Marshal.GetLastWin32Error(); GC.KeepAlive(step); if (ok) return; if (e == Stopped) throw new OperationCanceledException(); throw new IOException(from + ": " + new Win32Exception(e).Message, new Win32Exception(e));
    }

    // All or nothing: until the last file is there, the folder has another name.
    public static void Make(string from, string to, List<Walk.Thing> all, Action<long> came, Func<bool> stop)
    {
        var home = Path.GetDirectoryName(to); Need(home); if (!Item.RealPath(home).Equals(home, StringComparison.OrdinalIgnoreCase)) throw new IOException(home + " ведёт в другую папку"); if (GetFileAttributesW(Item.Long(to)) != Missing) throw new IOException(to + " уже есть"); var part = to + Part; if (GetFileAttributesW(Item.Long(part)) != Missing) Clear(part);
        try
        {
            if (!CreateDirectoryW(Item.Long(part), IntPtr.Zero)) throw Bad(part); foreach (var f in all.Where(t => t.Folder)) Need(Path.Combine(part, f.Path));
            try { Parallel.ForEach(all.Where(t => !t.Folder), new ParallelOptions { MaxDegreeOfParallelism = 3 }, (t, state) => { if (stop()) throw new OperationCanceledException(); Copy(Path.Combine(from, t.Path), Path.Combine(part, t.Path), came, stop); }); }
            catch (AggregateException e) { var first = e.Flatten().InnerExceptions.OrderBy(x => x is OperationCanceledException ? 0 : 1).First(); if (first is OperationCanceledException) throw new OperationCanceledException(); throw new IOException(first.Message, first); }
            Write(to, all); if (!MoveFileExW(Item.Long(part), Item.Long(to), 0)) throw Bad(to);
        }
        catch { try { if (GetFileAttributesW(Item.Long(part)) != Missing) Clear(part); } catch (IOException) { } File.Delete(List(to)); throw; }
    }

    // Brings over what has changed in the original since, for example after an update of the game. What the friend's game has changed stays, unless the original changed, too.
    // Only while the friend is not signed in: they could put a link in the place of a folder and lead us elsewhere.
    public static int Renew(string from, string to, Action<long> came, Func<bool> stop)
    {
        var was = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); if (File.Exists(List(to))) foreach (var l in File.ReadAllLines(List(to))) { var p = l.Split(new[] { '|' }, 3); if (p.Length == 3) was[p[2]] = p[0] + "|" + p[1]; }
        var all = Walk.All(from); if (!all.Any(t => !t.Folder)) throw new IOException("В папке " + from + " нет игры"); var safe = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int n = 0;
        Action<string> check = null; check = folder => { if (safe.Contains(folder)) return; if (folder.Length > to.Length) check(Path.GetDirectoryName(folder)); var a = GetFileAttributesW(Item.Long(folder)); if (a == Missing) Need(folder); else if ((a & Link) != 0 || (a & Folder) == 0) throw new IOException(folder + " ведёт в другое место, обновлять копию нельзя. Удалите её и сделайте новую"); safe.Add(folder); };
        foreach (var t in all.Where(t => !t.Folder))
        {
            if (stop()) throw new OperationCanceledException(); var target = Path.Combine(to, t.Path); string old; bool there = GetFileAttributesW(Item.Long(target)) != Missing; if (there && was.TryGetValue(t.Path, out old) && old == t.Size + "|" + t.Written) continue;
            check(Path.GetDirectoryName(target)); if (there) Drop(target); Copy(Path.Combine(from, t.Path), target, came, stop); n++;
        }
        Write(to, all); return n;
    }

    static void Drop(string file) { const uint Normal = 0x80; SetFileAttributesW(Item.Long(file), Normal); if (!DeleteFileW(Item.Long(file))) { var e = Marshal.GetLastWin32Error(); if (e != NoFile && e != NoPath) throw new IOException(file + ": " + new Win32Exception(e).Message, new Win32Exception(e)); } }

    // Links are removed, never followed.
    static void Clear(string folder)
    {
        if ((GetFileAttributesW(Item.Long(folder)) & Link) == 0) foreach (var t in Walk.Here(folder)) { var path = Path.Combine(folder, t.Path); if (t.Folder) Clear(path); else Drop(path); }
        SetFileAttributesW(Item.Long(folder), Folder); if (!RemoveDirectoryW(Item.Long(folder))) throw Bad(folder);
    }

    public static void Remove(string copy) { if (!Path.GetFileName(Path.GetDirectoryName(copy) ?? "").Equals(Home, StringComparison.OrdinalIgnoreCase)) throw new IOException(copy + " не копия"); if (GetFileAttributesW(Item.Long(copy)) != Missing) Clear(copy); File.Delete(List(copy)); }
}
