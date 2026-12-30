using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

// Two Steams at one PC, the owner's and the friend's.
// Steam allows itself one copy for the whole PC, whoever runs it. A running copy keeps an event with a global name and its process number in the common part of the
// registry. A new copy that finds the event kept from another session writes "-shutdown" there, rings the event and waits up to ten seconds until it is gone.
// So the event and that part of the registry are closed to the friend's account: their Steam finds nobody, sends nobody away and works without the event.
// While the owner's Steam is not running, the service keeps the event itself, or else the friend's Steam would take it. When the owner starts Steam, it asks the
// service to go away just as it would ask another Steam, and the service does. Neither Steam is changed or touched.
class TwoSteams : IDisposable
{
    // The tests use names of their own.
    public static string Name = @"Global\Valve_SteamIPC_Class", Folder = @"SOFTWARE\Valve\Steam", Links = @"SOFTWARE\Classes"; public static RegistryHive Hive = RegistryHive.LocalMachine; public static TimeSpan Patience = TimeSpan.FromSeconds(15);
    public const string Made = "FriendSteam"; const string Number = "SteamPID", Place = "InstallPath"; static readonly RegistryView[] Views = { RegistryView.Registry64, RegistryView.Registry32 };
    const RegistryRights Changing = RegistryRights.SetValue | RegistryRights.CreateSubKey | RegistryRights.CreateLink | RegistryRights.Delete | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership;

    readonly SecurityIdentifier guest; readonly uint owner; readonly string home; readonly Action<string> note; readonly Action evict; readonly int me = Process.GetCurrentProcess().Id; readonly Thread work;
    EventWaitHandle mine; volatile bool over; public volatile string[] Theirs; // folders the friend may change

    // home: the folder of the owner's Steam or null. evict: ends the friend's Steam
    public TwoSteams(SecurityIdentifier guest, uint owner, string home, string[] theirs, Action<string> note, Action evict)
    {
        this.guest = guest; this.owner = owner; this.home = home; Theirs = theirs; this.note = note; this.evict = evict; Bar(guest, true); Tidy(); if (!Taken()) Take(); if (mine == null) Guard();
        work = new Thread(() => { while (!over) try { Step(); } catch (Exception e) { note("two Steams: " + e.Message); Thread.Sleep(1000); } }) { IsBackground = true }; work.Start();
    }

    // Where the owner's own Steam lies, by the owner's part of the registry: the common part may already name the friend's.
    public static string Home(SecurityIdentifier owner, IEnumerable<string> theirs)
    {
        using (var k = Registry.Users.OpenSubKey(owner.Value + @"\Software\Valve\Steam"))
        {
            var path = k == null ? null : k.GetValue("SteamPath") as string; if (string.IsNullOrEmpty(path)) return null;
            try { path = Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\'); } catch (ArgumentException) { return null; } catch (NotSupportedException) { return null; }
            if (theirs.Any(t => Fence.Inside(path, t)) || !File.Exists(Path.Combine(path, "steam.exe"))) return null;
            var info = new DirectoryInfo(path); return info.Parent == null ? path : info.Parent.GetFileSystemInfos(info.Name).Select(f => f.FullName).FirstOrDefault() ?? path; // as it is written on the disk
        }
    }

    void Step()
    {
        const int Beat = 300;
        if (mine != null)
        {
            if (!mine.WaitOne(Beat)) { Say(me); Tidy(); return; }
            Leave(); note("the owner's Steam is starting, its name is free"); var end = DateTime.UtcNow + Patience; while (!over && !Taken() && DateTime.UtcNow < end) Thread.Sleep(20); if (Taken()) Guard(); return;
        }
        if (!Taken()) Take(); if (mine == null) { Guard(); Thread.Sleep(Beat); } Tidy();
    }

    bool Taken() { EventWaitHandle h; try { if (!EventWaitHandle.TryOpenExisting(Name, EventWaitHandleRights.Synchronize, out h)) return false; h.Dispose(); return true; } catch (UnauthorizedAccessException) { return true; } }

    // The number comes first: a Steam that finds the event must also find who keeps it, and that this is another session.
    void Take()
    {
        Say(me); var rights = new EventWaitHandleSecurity(); rights.AddAccessRule(Deny()); rights.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        bool fresh; EventWaitHandle h; try { h = new EventWaitHandle(false, EventResetMode.AutoReset, Name, out fresh, rights); } catch (UnauthorizedAccessException) { return; } catch (WaitHandleCannotBeOpenedException) { return; } if (fresh) mine = h; else h.Dispose();
    }

    void Leave() { if (mine == null) return; mine.Dispose(); mine = null; }
    EventWaitHandleAccessRule Deny() { return new EventWaitHandleAccessRule(guest, EventWaitHandleRights.FullControl, AccessControlType.Deny); }

    // The event belongs to a running Steam. It is never kept open here, or it would outlive that Steam.
    void Guard()
    {
        EventWaitHandle h; if (!EventWaitHandle.TryOpenExisting(Name, EventWaitHandleRights.ReadPermissions | EventWaitHandleRights.ChangePermissions, out h)) return; bool friends = false;
        using (h)
        {
            var s = h.GetAccessControl(); friends = guest.Equals(s.GetOwner(typeof(SecurityIdentifier)));
            if (!friends && !s.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<EventWaitHandleAccessRule>().Any(r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(guest))) { s.AddAccessRule(Deny()); h.SetAccessControl(s); note("the owner's Steam is closed to the friend"); }
        }
        // They started theirs in the blink of an eye when nobody kept the event. The owner's Steam could not start now, so theirs has to start once more.
        if (friends) { note("the friend's Steam took the name of the owner's, it starts again"); evict(); return; }
        // Both of us may have written the number at the same moment.
        if (Told() == me) { int real = 0; foreach (var p in Process.GetProcessesByName("steam")) using (p) try { if ((uint)p.SessionId == owner) real = p.Id; } catch (InvalidOperationException) { } if (real != 0) Say(real); }
    }

    static RegistryKey Open(RegistryView view, string path, bool write) { using (var root = RegistryKey.OpenBaseKey(Hive, view)) return root.OpenSubKey(path, write); }
    int Told() { using (var k = Open(Views[0], Folder, false)) return k == null ? 0 : k.GetValue(Number) as int? ?? 0; }
    void Say(int number) { foreach (var v in Views) using (var k = Open(v, Folder, true)) if (k != null && k.GetValue(Number) as int? != number) k.SetValue(Number, number, RegistryValueKind.DWord); }

    // Steam's own service, which runs as Windows itself, writes down the folder of whichever Steam asked last. Programs of the owner look there for Steam, and
    // steam:// links start what is named there. It must never be a folder the friend can change, nor a Steam made for the friend that they no longer have.
    void Tidy()
    {
        var theirs = Theirs; Func<string, bool> foreign = s => theirs.Any(t => s.Replace('/', '\\').IndexOf(t.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) >= 0 || s.TrimEnd('\\', '/').Replace('/', '\\').Equals(t.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) || (s.Replace('/', '\\') + "\\").IndexOf("\\" + Made + "\\", StringComparison.OrdinalIgnoreCase) >= 0;
        foreach (var v in Views)
        {
            Put(v, Folder, Place, foreign, home);
            foreach (var link in new[] { "steam", "steamlink" }) { Put(v, Links + "\\" + link + @"\Shell\Open\Command", "", foreign, home == null ? null : "\"" + home + "\\steam.exe\" -- \"%1\""); Put(v, Links + "\\" + link + @"\DefaultIcon", "", foreign, home == null ? null : home + "\\steam.exe"); }
        }
    }

    void Put(RegistryView view, string path, string name, Func<string, bool> foreign, string right)
    {
        using (var k = Open(view, path, false)) { var was = k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string; if (was == null || !foreign(was)) return; }
        using (var k = Open(view, path, true)) { if (k == null) return; if (right == null) k.DeleteValue(name, false); else k.SetValue(name, right); note("put back: " + path + (name == "" ? "" : "\\" + name)); }
    }

    // Steam lets every account write into its common part of the registry. The friend's need not. What lies below, the list of games, stays open.
    public static void Bar(SecurityIdentifier guest, bool on)
    {
        foreach (var v in Views) using (var root = RegistryKey.OpenBaseKey(Hive, v)) using (var k = root.OpenSubKey(Folder, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions))
        {
            if (k == null) continue; var s = k.GetAccessControl(AccessControlSections.Access); bool there = s.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().Any(r => r.IdentityReference.Equals(guest)); if (there == on) continue;
            if (on) s.AddAccessRule(new RegistryAccessRule(guest, Changing, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny)); else s.PurgeAccessRules(guest); k.SetAccessControl(s);
        }
    }

    public void Dispose() { over = true; if (work != null && work.IsAlive) work.Join(3000); try { Tidy(); } catch (IOException) { } catch (UnauthorizedAccessException) { } Leave(); if (Told() == me) if (Taken()) Guard(); else Say(0); }
}
