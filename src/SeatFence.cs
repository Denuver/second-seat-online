using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

// What the friend's account can reach on the disks. By default Windows lets every account read and change nearly everything on the second disk.
static class Fence
{
    static readonly string Home = Path.GetPathRoot(Environment.SystemDirectory), Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), Journal = Path.Combine(Files.Data, "fence.txt");
    static readonly string[] Windows = { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "$WinREAgent", "$SysReset", "Config.Msi", "Documents and Settings", "Boot", "EFI" };
    static readonly string[] Programs = { Path.Combine(Home, "Program Files"), Path.Combine(Home, "Program Files (x86)") }; static readonly string Common = Path.Combine(Home, "ProgramData");
    static readonly string[] Shared = { "Microsoft", "Microsoft OneDrive", "Packages", "Package Cache", "Seat", "SoftwareDistribution", "ssh", "USOPrivate", "USOShared", "WindowsHolographicDevices", "Riot Vanguard", "EasyAntiCheat", "BattlEye", "FACEIT" };
    // Groups that every account signed in at this PC belongs to, whether it wants to or not.
    static readonly HashSet<string> Everybody = new HashSet<string> { "S-1-1-0", "S-1-2-0", "S-1-2-1", "S-1-5-4", "S-1-5-11", "S-1-5-14", "S-1-5-15", "S-1-5-113", "S-1-5-32-545", "S-1-5-32-555" };

    public static string Clean(string folder) { return string.IsNullOrEmpty(folder) ? "" : Path.GetFullPath(folder).TrimEnd('\\'); }
    public static bool Inside(string path, string folder) { return folder != "" && (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

    static IEnumerable<DriveInfo> Disks(bool closable) { return DriveInfo.GetDrives().Where(d => (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady && closable == (d.DriveFormat == "NTFS" || d.DriveFormat == "ReFS")); }

    // Other disks as a whole, and on the Windows disk the folders that do not belong to Windows.
    public static List<string> Private()
    {
        var found = Disks(true).Select(d => d.Name).Where(d => !d.Equals(Home, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var f in new DirectoryInfo(Home).GetDirectories()) if ((f.Attributes & FileAttributes.ReparsePoint) == 0 && !Windows.Contains(f.Name, StringComparer.OrdinalIgnoreCase)) found.Add(f.FullName);
        return found;
    }

    public static List<string> Disks() { return Disks(true).Select(d => d.Name).ToList(); }

    // Disks that cannot be closed because their file system has no permissions, for example a memory stick.
    public static List<string> Open() { return Disks(false).Select(d => d.Name).ToList(); }

    // Folders of the owner's programs that any account may change. Steam makes its own folder like this: a stranger could put a program of theirs where the owner's Steam starts it.
    public static List<string> Weak()
    {
        var found = new List<string>(); var groups = Everybody;
        foreach (var p in Programs.Where(Directory.Exists)) Walk.Through(p, false, (f, folder) => { try { using (var i = new Item(f, false, false)) if ((Item.Granted(i.Now, groups) & Item.Writing) != 0) { lock (found) found.Add(f); return false; } return true; } catch (IOException) { return false; } }, n => { });
        return found;
    }

    // Folders of programs in ProgramData. Every account may add files there, and programs of the owner may load them.
    public static List<string> Vendors() { return !Directory.Exists(Common) ? new List<string>() : new DirectoryInfo(Common).GetDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && !Shared.Contains(d.Name, StringComparer.OrdinalIgnoreCase) && !d.Name.StartsWith("regid.", StringComparison.OrdinalIgnoreCase)).Select(d => d.FullName).ToList(); }

    // Everything. The tests, which play the friend themselves, keep the two rights they need to clean up.
    public static int Shut = Item.Everything;

    static bool Set(string path, SecurityIdentifier who, int deny, int allow, bool below) { using (var i = new Item(path, true, true)) return i.Set(who, deny, allow, below); }

    public static bool Close(string folder, SecurityIdentifier who) { return Set(folder, who, Shut, 0, true); }
    public static bool Freeze(string folder, SecurityIdentifier who) { return Set(folder, who, Item.Writing, 0, true); }
    // Read-only means it even where the folder itself is open to everybody, otherwise the friend could change a game that the owner starts too.
    public static bool Lend(string folder, SecurityIdentifier who, bool writes) { return Set(folder, who, writes ? 0 : Item.Writing, writes ? Item.Using : Item.Reading, true); }
    public static void Clear(string folder, SecurityIdentifier who) { Set(folder, who, 0, 0, false); }

    // Windows keeps these in order itself, and calls the recycle bin damaged when its permissions are not the usual ones. What lies inside is closed to strangers anyway.
    static bool OfWindows(string path) { var name = Path.GetFileName(path); return Path.GetDirectoryName(path) == Path.GetPathRoot(path) && new[] { "$RECYCLE.BIN", "System Volume Information", "WindowsApps", "Recovery", "WpSystem", "WUDownloadCache", "Config.Msi" }.Contains(name, StringComparer.OrdinalIgnoreCase); }

    static bool Image(string folder) { return Directory.Exists(folder + @"\Windows\System32"); }

    // Closing a disk is passed down to what lies on it, but not to everything: a file may have been copied together with its permissions, or have an entry
    // of its own that stands above the one from the disk. So what the friend could really do is reckoned for each file, and whatever is still open is closed by itself.
    // lent: folders they were given. frozen: here they may read, only not change anything.
    // Returns how many were closed now. some: a few of all, to try later whether the friend really cannot open them. doubt: those that would not close, all of them are tried.
    // count(done, of): while looking around the second number is 0.
    public static int CloseLoners(string root, SecurityIdentifier who, IDictionary<string, bool> lent, List<string> some, List<string> doubt, Action<int, int> count, bool frozen = false)
    {
        int closed = 0, met = 0; var groups = Groups(who); var random = new Random(); var todo = new List<Loner>(); Func<IOException, bool> gone = e => e.InnerException is Win32Exception && Gone(((Win32Exception)e.InnerException).NativeErrorCode);
        Func<Item, bool, bool> open = (i, isLent) => { var g = Item.Granted(i.Now, groups); return isLent ? (g & Item.Writing) != 0 || (g & Seeing) == 0 : (g & (frozen ? Item.Writing : Item.Writing | Seeing)) != 0; };
        Walk.Through(root, true, (path, folder) =>
        {
            // Never into a folder the friend can change: whatever lies there is theirs.
            var home = lent.Keys.FirstOrDefault(l => Inside(path, l)); if (home != null && lent[home] || folder && OfWindows(path)) return false;
            try
            {
                using (var i = new Item(path, false, false))
                {
                    // A copy of Windows, for example a mounted image, is closed from outside only: changes inside would end up in the image.
                    bool image = folder && Image(path); if (home == null) lock (some) { met++; if (some.Count < 400) some.Add(path); else { var n = random.Next(met); if (n < 400) some[n] = path; } }
                    if (open(i, home != null)) lock (todo) todo.Add(new Loner { Path = path, Folder = folder, Image = image, Lent = home != null }); return !image;
                }
            }
            catch (IOException e) { if (gone(e)) return false; lock (doubt) doubt.Add(path); return true; }
        }, n => count(n, 0));
        Action<Loner> close = l =>
        {
            if (Walk.Stop) return; try
            {
                // Its folder may have been closed a moment ago and have passed that on, then nothing is left to do.
                using (var i = new Item(l.Path, true, false)) { if (!open(i, l.Lent)) return; if (l.Lent ? i.Set(who, Item.Writing, Item.Reading, l.Folder) : i.Set(who, frozen ? Item.Writing : Shut, 0, l.Folder && !l.Image)) { var n = Interlocked.Increment(ref closed); if (n % 500 == 0) count(n, todo.Count); } if (open(i, l.Lent)) lock (doubt) doubt.Add(l.Path); }
            }
            catch (IOException e) { if (!gone(e)) lock (doubt) doubt.Add(l.Path); }
        };
        foreach (var l in todo.Where(l => l.Folder).OrderBy(l => l.Path.Length)) close(l); System.Threading.Tasks.Parallel.ForEach(todo.Where(l => !l.Folder), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Math.Min(8, Environment.ProcessorCount)) }, close); if (Walk.Stop) throw new OperationCanceledException();
        return closed;
    }

    const int Seeing = 1; // reading a file, listing a folder
    class Loner { public string Path; public bool Folder, Image, Lent; }
    static HashSet<string> Groups(SecurityIdentifier who) { var g = new HashSet<string>(Everybody) { who.Value }; if (who.AccountDomainSid != null) g.Add(who.AccountDomainSid + "-513"); return g; }

    static bool Gone(int error) { return error == 2 || error == 3 || error == 32 || error == 1920; }

    // null: this folder may be lent
    public static string Objection(Game g)
    {
        if (string.IsNullOrEmpty(g.name) || g.name.Length > 80) return "У игры нет названия или оно слишком длинное"; if (string.IsNullOrEmpty(g.exe) || !File.Exists(g.exe)) return g.name + ": нет файла " + g.exe;
        if (!Path.IsPathRooted(g.exe) || g.exe.StartsWith(@"\\") || !Inside(Path.GetFullPath(g.exe), g.Root)) return g.name + ": программа должна лежать внутри своей папки на этом ПК";
        var root = g.Root; if (root.Length < 4) return g.name + ": нельзя открыть другу целый диск, положите игру в отдельную папку";
        try { using (new Item(root, false, true)) { } using (new Item(Path.GetFullPath(g.exe), false, true)) { } } catch (IOException e) { return g.name + ": " + e.Message; }
        var users = Path.Combine(Home, "Users"); var parts = root.Split('\\').Length;
        if (Inside(root, Win) || Inside(Win, root) || Inside(root, Files.Data) || Inside(root, Clean(Files.Bin)) || Programs.Concat(new[] { Common }).Any(p => Inside(p, root))) return g.name + ": это системная папка";
        if (g.writes && Programs.Concat(new[] { Common }).Any(p => Inside(root, p))) return g.name + ": папку, которую друг может менять, нельзя держать среди ваших программ";
        if (g.writes && File.Exists(Path.Combine(root, @"config\loginusers.vdf")) && !root.EndsWith("FriendSteam", StringComparison.OrdinalIgnoreCase)) return g.name + ": в этот Steam уже входили. Другу нужен свой";
        if (Inside(users, root) || Inside(root, users) && parts < 5) return g.name + ": это личная папка, положите игру в отдельную"; return null;
    }

    public static string Objection(Game[] games)
    {
        var one = games.Select(Objection).FirstOrDefault(o => o != null); if (one != null) return one;
        // Inside a folder the friend can change, the path to another game could be replaced with a link.
        foreach (var a in games.Where(g => g.writes)) foreach (var b in games) if (!a.Root.Equals(b.Root, StringComparison.OrdinalIgnoreCase) && (Inside(b.Root, a.Root) || Inside(a.Root, b.Root))) return b.name + " и " + a.name + ": одна папка лежит внутри другой, разнесите их"; return null;
    }

    static Dictionary<string, bool> Lent(Game[] games) { var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); foreach (var g in games) { bool was; d.TryGetValue(g.Root, out was); d[g.Root] = was || g.writes; } return d; }

    static void Write(IEnumerable<string> folders) { var fresh = Journal + ".new"; File.WriteAllLines(fresh, folders.Distinct(StringComparer.OrdinalIgnoreCase)); if (File.Exists(Journal)) File.Replace(fresh, Journal, null); else File.Move(fresh, Journal); }
    static List<string> Read() { return File.Exists(Journal) ? File.ReadAllLines(Journal).Where(l => l != "").ToList() : new List<string>(); }

    // The homes of the other people hold a million files and more. Windows closes them by itself, except for single files that brought permissions of their own along.
    // Going through all of them takes a minute, so it is done once a week, and again when somebody new has a home here.
    static readonly string Homes = Path.Combine(Files.Data, "homes.txt"); static string walked;
    public static bool Due(string file, string what, DateTime now) { if (!File.Exists(file)) return true; var age = now - File.GetLastWriteTimeUtc(file); return age < TimeSpan.Zero || age > TimeSpan.FromDays(7) || File.ReadAllText(file) != what; }
    // The friend has really tried and could not open anything. Only now does the look into the homes count.
    public static void Passed() { if (walked != null) File.WriteAllText(Homes, walked); walked = null; }

    // Writes down every folder before it is touched, so that uninstalling can put it back. Returns things the friend must not be able to open.
    public static List<string> Up(SecurityIdentifier who, Game[] games, Action<string> tell, Action<string> progress)
    {
        Item.Master(); tell("Закрываю от друга диски и папки"); var before = Read(); var closed = Private(); var lent = Lent(games); var weak = Weak(); var frozen = weak.Where(w => Watch.IsHelper(w)).Concat(Vendors()).ToList(); weak = weak.Where(w => !Watch.IsHelper(w)).ToList(); Write(before.Concat(closed).Concat(weak).Concat(frozen).Concat(Profiles()).Concat(lent.Keys)); var some = new List<string>(); var doubt = new List<string>();
        foreach (var f in before.Where(f => !lent.ContainsKey(f) && !closed.Concat(weak).Concat(frozen).Concat(Profiles()).Contains(f, StringComparer.OrdinalIgnoreCase) && Directory.Exists(f))) try { Clear(f, who); } catch (IOException e) { Files.Note("left as it is: " + e.Message); } // a link the friend has put there leads to nothing of ours
        foreach (var f in closed.Concat(weak)) { if (Walk.Stop) throw new OperationCanceledException(); progress("Закрываю от друга ваши файлы, в первый раз это дольше: " + f); Try(f, () => Close(f, who)); }
        foreach (var f in frozen) Try(f, () => Freeze(f, who)); foreach (var g in lent) Try(g.Key, () => Lend(g.Key, who, g.Value));
        // The same in the folders of programs, and in the homes of the other people: there a file is reached by whoever knows its name.
        foreach (var f in frozen) Try(f, () => CloseLoners(f, who, lent, new List<string>(), doubt, (n, of) => { }, true)); closed.AddRange(weak);
        var homes = Profiles().Where(Directory.Exists).ToList(); var what = who.Value + "|" + string.Join("|", homes); walked = Due(Homes, what, DateTime.UtcNow) ? what : null; if (walked != null) closed.AddRange(homes);
        closed.AddRange(lent.Keys.Where(l => !closed.Any(f => Inside(l, f))).ToList()); // a game that lies where nothing else is gone through
        foreach (var f in closed) { int done = 0; Try(f, () => done = CloseLoners(f, who, lent, some, doubt, (n, of) => progress(of == 0 ? "Проверяю " + f + ": просмотрено " + n.ToString("N0") : "Закрываю от друга файлы на " + f + ": " + n.ToString("N0") + " из " + of.ToString("N0") + ". Это только в первый раз"))); if (done > 0) Files.Note(f + ": closed one by one " + done); }
        if (doubt.Count > 0) Files.Note("could not be closed, will be tried in the friend's name: " + doubt.Count + ", for example " + doubt[0]); return some.Concat(doubt).ToList();
    }

    // Folders that have appeared while the seat is open. Their Steam, for example, makes a library on the Windows disk when it is told to. They are closed like the
    // others; until now the check found them open and the friend was shown out.
    public static List<string> Late(IEnumerable<string> known, IEnumerable<string> now) { var had = known.ToList(); return now.Where(f => !had.Any(k => Inside(f, k))).ToList(); }

    // The owner has given or taken away a game while the friend is here: only these folders change, the disks were gone through when the seat was opened.
    public static List<string> Change(SecurityIdentifier who, Game[] was, Game[] now)
    {
        Item.Master(); var old = Lent(was); var fresh = Lent(now); var some = new List<string>(); var doubt = new List<string>(); var none = new Dictionary<string, bool>(); var known = Read(); var late = Late(known, Private()).Where(f => !fresh.Keys.Concat(old.Keys).Any(g => Inside(f, g) || Inside(g, f))).ToList(); Write(known.Concat(late).Concat(fresh.Keys));
        foreach (var f in late) { Files.Note("new since the seat was opened, closed now: " + f); Try(f, () => { Close(f, who); CloseLoners(f, who, none, some, doubt, (n, of) => { }); }); }
        foreach (var f in old.Keys.Where(f => !fresh.ContainsKey(f) && Directory.Exists(f))) { bool closed = Private().Any(p => Inside(f, p)); Try(f, () => { if (closed) Clear(f, who); else Close(f, who); CloseLoners(f, who, none, some, doubt, (n, of) => { }); }); some.Add(f); }
        foreach (var f in fresh.Where(f => !old.ContainsKey(f.Key) || old[f.Key] != f.Value)) Try(f.Key, () => { Lend(f.Key, who, f.Value); CloseLoners(f.Key, who, fresh, some, doubt, (n, of) => { }); }); return some.Concat(doubt).ToList();
    }
    public static bool Same(Game[] a, Game[] b) { var x = Lent(a); var y = Lent(b); return x.Count == y.Count && x.All(p => y.ContainsKey(p.Key) && y[p.Key] == p.Value); }

    static void Try(string folder, Action work) { try { work(); } catch (AggregateException e) { throw new Exception("Не получилось закрыть " + folder + ", поэтому друга пускать нельзя. " + e.InnerException.Message, e); } catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; throw new Exception("Не получилось закрыть " + folder + ", поэтому друга пускать нельзя. " + e.Message, e); } }

    // The folders of the other people at this PC. Windows closes them by itself, see Homes.
    static IEnumerable<string> Profiles() { return new DirectoryInfo(Path.Combine(Home, "Users")).GetDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && !new[] { "Public", "Default", "Default User", "All Users", RemoteConfig.Guest }.Contains(d.Name, StringComparer.OrdinalIgnoreCase) && !d.Name.StartsWith(RemoteConfig.Guest + ".", StringComparison.OrdinalIgnoreCase)).Select(d => d.FullName); }

    public class Proof { public List<string> Closed, Frozen; }
    public static Proof Prepare(Game[] games, List<string> some) { var lent = Lent(games).Keys.ToList(); return new Proof { Closed = Private().Concat(Profiles()).Concat(some).Where(p => !lent.Any(l => Inside(p, l))).ToList(), Frozen = Weak().Concat(Vendors()).Concat(games.Where(g => !g.writes).Select(g => g.Root)).ToList() }; }

    // Adding a file, adding a folder, deleting, changing the permissions. The owner of a file always may do the last one, so the tests leave it out.
    public static int[] Changes = { 2, 4, 0x10000, 0x40000 };

    // Runs in the friend's name after they have signed in. Whatever opens here is a hole, and the door stays shut. null: all is closed
    public static string Hole(Proof p)
    {
        const int Read = 1; return p.Closed.FirstOrDefault(f => Item.Can(f, Read) || Changes.Any(c => Item.Can(f, c))) ?? p.Frozen.FirstOrDefault(f => Changes.Any(c => Item.Can(f, c)));
    }

    // Takes back everything that was ever set for this account.
    public static void Down(SecurityIdentifier who, Action<string> tell)
    {
        Item.Master(); foreach (var f in Read().Where(Directory.Exists))
        {
            tell("Возвращаю права: " + f); try { Clear(f, who); } catch (IOException) { }
            Walk.Through(f, true, (path, folder) => { try { using (var i = new Item(path, false, false)) { if (i.Now.DiscretionaryAcl != null && i.Now.DiscretionaryAcl.Cast<GenericAce>().OfType<CommonAce>().Any(e => Item.Own(e, who))) using (var c = new Item(path, true, false)) c.Set(who, 0, 0, false); return !(folder && Image(path)); } } catch (IOException) { return false; } }, n => { });
        }
        File.Delete(Journal); File.Delete(Homes);
    }
}

// The friend's account gets our screen instead of the desktop, and no way to the command line, the registry or the task manager.
static class Kiosk
{
    [DllImport("userenv", CharSet = CharSet.Unicode)] static extern int CreateProfile(string sid, string name, StringBuilder path, uint size);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern int RegLoadKeyW(IntPtr root, string key, string file);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern int RegUnLoadKeyW(IntPtr root, string key);
    [DllImport("ntdll")] static extern int RtlAdjustPrivilege(int privilege, bool on, bool thread, out bool was);

    public static List<KeyValuePair<string, object[]>> Orders(string shell)
    {
        const string Policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\"; const int EveryDisk = 0x3ffffff;
        Func<string, object[], KeyValuePair<string, object[]>> o = (k, v) => new KeyValuePair<string, object[]>(k, v);
        return new List<KeyValuePair<string, object[]>> {
            o(Policies + "System", new object[] { "Shell", shell, "DisableTaskMgr", 1, "DisableRegistryTools", 1, "DisableLockWorkstation", 1, "DisableChangePassword", 1 }),
            o(Policies + "Explorer", new object[] { "NoRun", 1, "NoDrives", EveryDisk, "NoViewOnDrive", EveryDisk, "NoControlPanel", 1, "NoTrayContextMenu", 1, "NoWinKeys", 1 }),
            o(@"Software\Policies\Microsoft\Windows\System", new object[] { "DisableCMD", 1 }), o(@"Software\Policies\Microsoft\Windows\OOBE", new object[] { "DisablePrivacyExperience", 1 }) };
    }

    public static void Dress(SecurityIdentifier who, string name, string shell)
    {
        using (var on = Registry.Users.OpenSubKey(who.Value)) if (on != null) { Write(who.Value, shell); return; }
        const string List = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\"; const int Backup = 17, Restore = 18; string home;
        using (var k = Registry.LocalMachine.OpenSubKey(List + who.Value)) home = k == null ? null : k.GetValue("ProfileImagePath") as string;
        if (home == null || !File.Exists(Path.Combine(home, "NTUSER.DAT"))) { var b = new StringBuilder(260); var hr = CreateProfile(who.Value, name, b, 260); if (hr < 0) throw new Exception("Не создался профиль для " + name + ", код " + hr.ToString("x8")); home = b.ToString(); }
        bool was; RtlAdjustPrivilege(Backup, true, false, out was); RtlAdjustPrivilege(Restore, true, false, out was);
        var users = new IntPtr(unchecked((int)0x80000003)); const string At = "SeatGuestHive"; var e = RegLoadKeyW(users, At, Path.Combine(home, "NTUSER.DAT")); if (e != 0) throw new Exception("Не открылись настройки " + name + ": " + new Win32Exception(e).Message);
        try { Write(At, shell); } finally { GC.Collect(); GC.WaitForPendingFinalizers(); RegUnLoadKeyW(users, At); }
    }

    static void Write(string hive, string shell)
    {
        foreach (var o in Orders(shell)) using (var k = Registry.Users.CreateSubKey(hive + "\\" + o.Key)) for (int i = 0; i < o.Value.Length; i += 2) k.SetValue((string)o.Value[i], o.Value[i + 1]);
    }
}
