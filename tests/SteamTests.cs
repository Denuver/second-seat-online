using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

// Two Steams, and the friend's desktop. The event and the registry keys have names of their own here, no real Steam is started or touched.
static class SteamTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static bool Until(Func<bool> f, int ms) { var c = Stopwatch.StartNew(); while (c.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(10); } return f(); }
    static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static object Value(string name, string sub = "") { using (var k = Registry.CurrentUser.OpenSubKey(TwoSteams.Folder + sub)) return k == null ? null : k.GetValue(name); }
    static void Put(string path, string name, object v) { using (var k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue(name, v); }

    // What steam.exe does when it starts, as read from the real one: look for the event, compare the sessions, ask the other to go, wait, make an event of its own that everybody may use.
    static EventWaitHandle Begin(int number, bool otherSession)
    {
        EventWaitHandle h; bool there; try { there = EventWaitHandle.TryOpenExisting(TwoSteams.Name, EventWaitHandleRights.Modify, out h); } catch (UnauthorizedAccessException) { there = false; h = null; }
        if (there) { Put(TwoSteams.Folder, "TempAppCmdLine", otherSession ? "steam.exe -shutdown" : "steam.exe -foreground"); h.Set(); h.Dispose(); if (!otherSession) return null; if (!Until(() => { EventWaitHandle x; if (!EventWaitHandle.TryOpenExisting(TwoSteams.Name, EventWaitHandleRights.Modify, out x)) return true; x.Dispose(); return false; }, 10000)) return null; }
        var open = new EventWaitHandleSecurity(); open.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier("S-1-1-0"), EventWaitHandleRights.FullControl, AccessControlType.Allow)); bool fresh;
        try { h = new EventWaitHandle(false, EventResetMode.AutoReset, TwoSteams.Name, out fresh, open); } catch (UnauthorizedAccessException) { return null; } Put(TwoSteams.Folder, "SteamPID", number); return h;
    }

    static List<string> Closed() { EventWaitHandle h; if (!EventWaitHandle.TryOpenExisting(TwoSteams.Name, EventWaitHandleRights.ReadPermissions, out h)) return new List<string>(); using (h) return h.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<EventWaitHandleAccessRule>().Where(r => r.AccessControlType == AccessControlType.Deny && r.EventWaitHandleRights == EventWaitHandleRights.FullControl).Select(r => r.IdentityReference.Value).ToList(); }

    public static void Peace()
    {
        var id = Guid.NewGuid().ToString("N").Substring(0, 8); var root = @"Software\SecondSeatTest-" + id; TwoSteams.Hive = RegistryHive.CurrentUser; TwoSteams.Name = @"Global\SeatTestSteam-" + id; TwoSteams.Folder = root + @"\Steam"; TwoSteams.Links = root + @"\Classes"; TwoSteams.Patience = TimeSpan.FromSeconds(2);
        var friend = new SecurityIdentifier("S-1-5-21-1-2-3-4567"); var me = Process.GetCurrentProcess().Id; uint session = (uint)Process.GetCurrentProcess().SessionId; var said = new List<string>(); int evicted = 0; Action<string> note = t => { lock (said) said.Add(t); }; Func<string, bool> heard = t => { lock (said) return said.Any(s => s.Contains(t)); };
        var folder = Path.Combine(Path.GetTempPath(), "seat-steam-" + id); Directory.CreateDirectory(folder); Process fake = null;
        try
        {
            const string Mine = @"C:\Program Files (x86)\Steam", His = @"E:\FriendSteam"; string link = root + @"\Classes\steam\Shell\Open\Command", icon = root + @"\Classes\steam\DefaultIcon", other = root + @"\Classes\steamlink\Shell\Open\Command";
            Put(TwoSteams.Folder, "InstallPath", His); Put(TwoSteams.Folder + @"\Apps\10", "Name", "x"); Put(link, "", "\"" + His + "\\steam.exe\" -- \"%1\""); Put(icon, "", "e:/friendsteam/steam.exe"); Put(other, "", "\"E:\\FriendSteam2\\steam.exe\" -- \"%1\"");
            Func<string> rights = () => { using (var k = Registry.CurrentUser.OpenSubKey(TwoSteams.Folder)) return k.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access).Replace("D:AI", "D:"); }; /* Windows adds this mark by itself */ var before = rights();
            using (var keeper = new TwoSteams(friend, session, Mine, new[] { His }, note, () => evicted++))
            {
                Is(Closed().SequenceEqual(new[] { friend.Value }) && (int)Value("SteamPID") == me, "while the owner's Steam is not running, the service keeps its name, closed to the friend");
                using (var k = Registry.CurrentUser.OpenSubKey(TwoSteams.Folder)) { var r = k.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>().Single(x => x.IdentityReference.Equals(friend)); Is(r.AccessControlType == AccessControlType.Deny && (r.RegistryRights & RegistryRights.SetValue) != 0 && (r.RegistryRights & RegistryRights.QueryValues) == 0 && r.InheritanceFlags == InheritanceFlags.None, "the friend may read Steam's common registry, but not write there"); }
                Func<string, string> link1 = p => { using (var k = Registry.CurrentUser.OpenSubKey(p)) return (string)k.GetValue(""); };
                Is((string)Value("InstallPath") == Mine && link1(link) == "\"" + Mine + "\\steam.exe\" -- \"%1\"" && link1(icon) == Mine + "\\steam.exe" && link1(other).Contains("FriendSteam2"), "a path into the friend's folder is put back to the owner's Steam, a similar name is left alone");
                Put(TwoSteams.Folder, "InstallPath", "e:\\friendsteam\\"); Is(Until(() => (string)Value("InstallPath") == Mine, 1500), "and once more when it is written again later"); keeper.Theirs = new string[0]; Put(TwoSteams.Folder, "InstallPath", @"D:\Games\FriendSteam"); Is(Until(() => (string)Value("InstallPath") == Mine, 1500), "also when the friend has been given no Steam any more"); keeper.Theirs = new[] { His };

                var clock = Stopwatch.StartNew(); var own = Begin(4242, true); Is(own != null && clock.ElapsedMilliseconds < 2000 && (int)Value("SteamPID") == 4242, "the owner's Steam starts at once (" + clock.ElapsedMilliseconds + " ms) and gets the name");
                Is(Until(() => Closed().Contains(friend.Value), 1500), "its name is closed to the friend, too"); Thread.Sleep(700); Is((int)Value("SteamPID") == 4242 && !own.WaitOne(0) && evicted == 0, "after that it is left in peace");
                Is(Begin(1, false) == null && own.WaitOne(500), "a second click on Steam still reaches the owner's own Steam");
                own.Dispose(); Is(Until(() => (int)Value("SteamPID") == me && Closed().Count == 1, 1500), "it ends: the name does not outlive it, and the service keeps it again");
                var again = Begin(4343, true); Is(again != null && (int)Value("SteamPID") == 4343, "it can start again and again");

                // The number can be overwritten when both write in the same moment. Then it is looked up among the running programs of the owner.
                var exe = Path.Combine(folder, "steam.exe"); File.Copy(Assembly.GetExecutingAssembly().Location, exe); fake = Process.Start(new ProcessStartInfo(exe, "spin") { UseShellExecute = false, CreateNoWindow = true }); Put(TwoSteams.Folder, "SteamPID", me);
                Is(Until(() => { var n = (int)Value("SteamPID"); return n != me && Process.GetProcessesByName("steam").Any(p => p.Id == n); }, 2500), "a wrong number is put right, otherwise the owner's second click would close their Steam"); again.Dispose(); Until(() => (int)Value("SteamPID") == me, 1500);
            }
            EventWaitHandle left; Is(!EventWaitHandle.TryOpenExisting(TwoSteams.Name, EventWaitHandleRights.Synchronize, out left) && (int)Value("SteamPID") == 0, "the seat is closed: the name is free"); TwoSteams.Bar(friend, false); if (rights() != before) Console.WriteLine("    was " + before + "\r\n    now " + rights()); Is(rights() == before, "after uninstalling the registry has its old permissions");

            // Now the person who runs the test is the friend. Without the common registry, or the test would shut itself out of it.
            TwoSteams.Folder = root + @"\Nowhere"; var self = WindowsIdentity.GetCurrent().User; var quick = new EventWaitHandle(false, EventResetMode.AutoReset, TwoSteams.Name);
            using (var keeper = new TwoSteams(self, session, null, new[] { His }, note, () => { evicted++; if (quick != null) quick.Dispose(); quick = null; }))
            {
                Is(Until(() => evicted > 0 && quick == null, 1500) && heard("took the name"), "should the friend's Steam be quicker, it has to start again"); bool shut = false; Is(Until(() => { try { EventWaitHandle x; if (EventWaitHandle.TryOpenExisting(TwoSteams.Name, EventWaitHandleRights.Modify, out x)) x.Dispose(); } catch (UnauthorizedAccessException) { shut = true; } return shut; }, 1500), "then it cannot ring the owner's Steam");
                bool made = true, fresh; try { new EventWaitHandle(false, EventResetMode.AutoReset, TwoSteams.Name, out fresh).Dispose(); } catch (UnauthorizedAccessException) { made = false; } Is(!made && evicted == 1, "and cannot take the name");
            }
            Is(TwoSteams.Home(self, new[] { @"C:\Nobody" }) == null || File.Exists(Path.Combine(TwoSteams.Home(self, new string[0]), "steam.exe")), "the owner's Steam is found by their own registry: " + (TwoSteams.Home(self, new string[0]) ?? "none")); var found = TwoSteams.Home(self, new string[0]); Is(found == null || TwoSteams.Home(self, new[] { found }) == null, "a folder the friend may change is never taken for it");
        }
        finally { if (fake != null && !fake.HasExited) { fake.Kill(); fake.WaitForExit(); } Registry.CurrentUser.DeleteSubKeyTree(root, false); Directory.Delete(folder, true); }
    }

    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr w, int which);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // A window of another program, for the test of the taskbar. Far away from the screen, so nobody sees it.
    public static void Other() { using (var f = new System.Windows.Forms.Form { Text = "SeatTestWindow", StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = -9000, Top = -9000, Width = 300, Height = 200, ShowInTaskbar = true }) { var end = new System.Windows.Forms.Timer { Interval = 25000 }; end.Tick += (s, e) => f.Close(); end.Start(); System.Windows.Forms.Application.Run(f); } }
    static void Pump(int ms) { var f = new System.Windows.Threading.DispatcherFrame(); var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += (s, e) => { t.Stop(); f.Continue = false; }; t.Start(); System.Windows.Threading.Dispatcher.PushFrame(f); }

    public static void Desk()
    {
        Is(Opened.Covers(0, 0, 1920, 1080, 1920, 1080) && Opened.Covers(-1, -1, 1921, 1081, 1920, 1080) && !Opened.Covers(-8, -8, 1928, 1040, 1920, 1080) && !Opened.Covers(100, 0, 1920, 1080, 1920, 1080), "the taskbar gives way to a game on the whole screen, not to a large window");
        SeatPlay.List = Path.Combine(Path.GetTempPath(), "seat-no-list"); Look.Start(); var p = new SeatPlay(); p.Fill(new[] { new Game { name = "One", exe = @"C:\Windows\System32\nothing.exe" }, new Game { name = "Two", exe = Assembly.GetExecutingAssembly().Location, args = "window" } }); var shelf = p.Window.Find<ListBox>("Shelf");
        shelf.SelectedIndex = 1; p.Fill(new[] { new Game { name = "Two", exe = Assembly.GetExecutingAssembly().Location, args = "window" }, new Game { name = "One", exe = @"C:\Windows\System32\nothing.exe" } }); Is(shelf.Items.Count == 2 && shelf.SelectedIndex == 0 && p.Window.Find<TextBlock>("Empty").Visibility == Visibility.Collapsed, "a shortcut for every game, the chosen one stays chosen when the list changes");
        p.Window.WindowStartupLocation = WindowStartupLocation.Manual; p.Window.Left = p.Window.Top = -9000; p.Window.ShowActivated = false; p.Window.Show(); Pump(200); Process game = null;
        try
        {
            var play = typeof(SeatPlay).GetMethod("Play", Hidden); play.Invoke(p, new object[] { ((ListBoxItem)shelf.Items[1]).Tag }); Is(p.Window.Find<TextBlock>("Said").Text.Contains("One не запустилась"), "a game that does not start says so");
            play.Invoke(p, new object[] { ((ListBoxItem)shelf.Items[0]).Tag }); game = ((Dictionary<string, Process>)typeof(SeatPlay).GetField("running", Hidden).GetValue(p))["Two"]; Func<List<Opened>> open = () => Opened.All(x => x != game.Id); Is(Until(() => open().Count == 1, 8000) && open()[0].Title == "SeatTestWindow", "a game starts and its window is on the taskbar");
            var row = p.Bar.Find<StackPanel>("Open"); p.Fill(open()); Is(row.Children.Count == 1, "one button for one window"); var desk = new System.Windows.Interop.WindowInteropHelper(p.Window).Handle; const uint KeepPlace = 0x13; SetWindowPos(desk, IntPtr.Zero, 0, 0, 0, 0, KeepPlace); // HWND_TOP
            bool below = false; for (var w = GetWindow(open()[0].Window, 2); w != IntPtr.Zero && !below; w = GetWindow(w, 2)) below = w == desk; Is(below, "the desktop stays under the windows, even when it is brought to the front");
            open()[0].Hide(); Is(Until(() => open().Count == 1 && open()[0].Small, 3000), "a window is minimised"); play.Invoke(p, new object[] { ((ListBoxItem)shelf.Items[0]).Tag }); Is(Until(() => !open()[0].Small, 3000) && Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location)).Count(x => x.Id == game.Id) == 1, "a second double click shows the running game instead of starting another");
            open()[0].Close(); Is(game.WaitForExit(4000), "closing from the taskbar closes the window"); p.Fill(open()); Is(row.Children.Count == 0, "and its button goes");
        }
        finally { if (game != null && !game.HasExited) game.Kill(); p.Window.Hide(); }
    }
}
