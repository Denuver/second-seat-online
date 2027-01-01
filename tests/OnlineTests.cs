using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

// Run tests\online.cmd. Works on 127.0.0.1, in the temp folder and on its own processes; the firewall, the disks and the accounts stay as they are.
static class OnlineTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static bool Denied(Action work) { try { work(); return false; } catch (UnauthorizedAccessException) { return true; } }
    static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static string Temp(string name) { var f = Path.Combine(Path.GetTempPath(), "seat-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(f); return f; }

    static void Cmd(string line) { using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + line) { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(); if (p.ExitCode != 0) throw new Exception(line); } }

    // The person who runs the test plays the friend: what is closed to the friend must be closed to them.
    static void Disks()
    {
        Is(string.Join("|", Fence.Late(new[] { @"D:\", @"C:\Games" }, new[] { @"D:\", @"C:\games", @"C:\SteamLibrary", @"E:\" })) == @"C:\SteamLibrary|E:\", "a folder or a disk that has appeared while the seat is open is found");
        const int Read = 1, Write = 2, Look = 0x100080; Fence.Shut = Item.Everything & ~Look; Fence.Changes = new[] { 2, 4 }; var user = WindowsIdentity.GetCurrent().User; var me = new SecurityIdentifier(user.AccountDomainSid + "-513"); /* a group everybody at this PC is in, but nobody gives rights to */ var root = Item.RealPath(Temp("disk")); Func<string, string> at = f => Path.Combine(root, f); Action<string> file = f => { Directory.CreateDirectory(Path.GetDirectoryName(at(f))); File.WriteAllText(at(f), "x"); };
        foreach (var f in new[] { @"photos\private.txt", @"games\one\bin\game.exe", @"games\one\own\data.pak", @"projects\secret\plan.txt", @"projects\secret\alone.txt", @"image\Windows\System32\config\SYSTEM", @"image\readme.txt", @"other\a.txt", @"steam\steam.exe", "loose.jpg", @"shared\deep\inner.txt", @"games\one\mods\mod.dll", "open.txt" }) file(f);
        // ("ID" only marks an entry as passed down; Windows adds the mark to old folders the first time it passes something on.) Exactly what was found on the disk D: things that carry their own permissions and do not listen to the disk.
        foreach (var f in new[] { @"projects\secret", @"projects\secret\alone.txt", @"games\one\own", @"image", @"image\Windows", "loose.jpg" }) Cmd("icacls \"" + at(f) + "\" /inheritance:d >nul && icacls \"" + at(f) + "\" /grant *S-1-5-11:" + (Directory.Exists(at(f)) ? "(OI)(CI)" : "") + "M >nul");
        // And what was found on E: later: folders that do listen to the disk, but have an "everybody may" of their own, which stands above what comes from the disk.
        foreach (var f in new[] { "shared", @"games\one\mods", "open.txt" }) Cmd("icacls \"" + at(f) + "\" /grant *S-1-5-11:" + (Directory.Exists(at(f)) ? "(OI)(CI)" : "") + "F >nul");
        var all = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Concat(new[] { root }).ToList(); Func<string, string> rights = f => { using (var i = new Item(f, false, false)) return i.Now.GetSddlForm(System.Security.AccessControl.AccessControlSections.Access).Replace("D:AI(", "D:(").Replace("D:PAI(", "D:P(").Replace("ID;", ";"); }; var before = all.Select(rights).ToList();
        var lent = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { { at(@"games\one"), false }, { at("steam"), true } }; var some = new List<string>(); var doubt = new List<string>(); Func<string, bool> reads = f => Item.Can(at(f), Read), writes = f => Item.Can(at(f), Write);
        try
        {
            Is(Fence.Close(root, me) && !Fence.Close(root, me), "a disk is closed once, the second time nothing is rewritten"); Is(reads(@"projects\secret") && reads(@"projects\secret\alone.txt") && reads("loose.jpg"), "things with their own permissions stay open after that: this was the hole"); Is(reads("shared") && writes(@"shared\deep\inner.txt") && reads("open.txt"), "and so do those with an entry of their own: this was the second one");
            Fence.Clear(root, me); foreach (var l in lent) Fence.Lend(l.Key, me, l.Value); // unlike the service, this test cannot look inside a disk it has closed to itself, so the disk is closed last
             var n = Fence.CloseLoners(root, me, lent, some, doubt, (x, of) => { });   Is(n == 8 && Fence.CloseLoners(root, me, lent, some, doubt, (x, of) => { }) == 0 && doubt.Count == 0, "they are closed one by one (" + n + "), once"); Fence.Close(root, me); var open = all.Where(f => !Fence.Inside(f, at(@"games\one")) && !Fence.Inside(f, at("steam")) && !(Fence.Inside(f, at("image")) && f != at("image")) && (Item.Can(f, Read) || Item.Can(f, Write))).ToList();
            Is(open.Count == 0, "closed: now nothing on the disk opens" + string.Concat(open.Select(f => "\r\n    " + f))); Is(rights(at(@"image\Windows")) == before[all.IndexOf(at(@"image\Windows"))] && !reads("image"), "a copy of Windows is closed from outside and stays untouched inside");
            Is(reads(@"games\one\bin\game.exe") && !writes(@"games\one\bin\game.exe") && !writes(@"games\one\bin") && reads(@"games\one\own\data.pak") && !writes(@"games\one\own\data.pak") && !writes(@"games\one\own") && reads(@"games\one\mods\mod.dll") && !writes(@"games\one\mods\mod.dll") && !writes(@"games\one\mods"), "a lent game can be read but not changed, even where everybody may change it"); Is(writes(@"steam\steam.exe") && writes("steam"), "the friend's own Steam can be changed");
            Is(Fence.Hole(new Fence.Proof { Closed = some.Concat(new[] { root, at("photos"), at("loose.jpg") }).ToList(), Frozen = new List<string> { at(@"games\one") } }) == null && Fence.Hole(new Fence.Proof { Closed = new List<string> { at("photos"), at("steam") }, Frozen = new List<string>() }) == at("steam") && Fence.Hole(new Fence.Proof { Closed = new List<string>(), Frozen = new List<string> { at("steam") } }) == at("steam"), "the final check finds a hole when there is one");
        }
        finally { Fence.Clear(root, me); foreach (var f in lent.Keys) Fence.Clear(f, me); Walk.Through(root, true, (f, folder) => { using (var i = new Item(f, true, false)) i.Set(me, 0, 0, false); return true; }, x => { }); }
        var after = all.Select(rights).ToList(); for (int i = 0; i < all.Count; i++) if (after[i] != before[i]) Console.WriteLine("    " + all[i] + "\r\n    was " + before[i] + "\r\n    now " + after[i]); Is(after.SequenceEqual(before), "after uninstalling all " + all.Count + " permissions are the old ones");

        // The friend empties the folder they may change and puts a link to somebody else's folder in its place.
        Directory.Delete(at("steam"), true); Cmd("mklink /J \"" + at("steam") + "\" \"" + at("photos") + "\" >nul"); var victim = rights(at("photos")); string why = null; try { Fence.Lend(at("steam"), me, true); } catch (IOException e) { why = e.Message; } Is(why != null && rights(at("photos")) == victim, "a link in place of a lent folder is refused: " + (why ?? "").Replace(root, ""));
        why = null; try { Fence.Lend(at(@"steam\"), me, true); } catch (IOException e) { why = e.Message; } Directory.CreateDirectory(at(@"photos\deep")); string deep = null; try { Fence.Lend(at(@"steam\deep"), me, true); } catch (IOException e) { deep = e.Message; } Is(why != null && deep != null, "so is a link further up the path"); int seen = 0; Walk.Through(root, true, (f, folder) => { if (f.Contains("steam\\")) Interlocked.Increment(ref seen); return true; }, x => { }); Is(seen == 0, "the walk does not step through links");
        Directory.Delete(at("steam")); Directory.Delete(root, true);

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows); var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); Func<string, string, string> no = (e, f) => Fence.Objection(new Game { name = "g", exe = e, folder = f });
        Is(no(Path.Combine(windows, "notepad.exe"), "") != null && no(Path.Combine(windows, "notepad.exe"), Path.GetPathRoot(windows)) != null && no(Path.Combine(windows, @"System32\cmd.exe"), "") != null, "folders of Windows and whole disks cannot be lent");
        var own = Temp("own"); var any = Path.Combine(own, "a.exe"); File.WriteAllText(any, ""); any = Item.RealPath(any); own = Path.GetDirectoryName(any); Is(no(any, home) != null && no(any, Path.GetDirectoryName(home)) != null && no(any, windows) != null && no(@"C:\nothing\here.exe", "") != null && no(any, "") == null, "neither can the owner's profile; an ordinary folder can"); Directory.Delete(own, true);
        var clock = Stopwatch.StartNew(); var weak = Fence.Weak(); Console.WriteLine("    would be closed on this PC: " + string.Join(", ", Fence.Private().Concat(weak)) + (Fence.Open().Count > 0 ? "; cannot be closed: " + string.Join(", ", Fence.Open()) : "") + "\r\n    no more writing for the friend: " + string.Join(", ", Fence.Vendors()) + "\r\n    found in " + clock.ElapsedMilliseconds + " ms");
        var steam = @"C:\Program Files (x86)\Steam"; Is(!Directory.Exists(steam) || !Item.Can(steam, 2) || weak.Contains(steam, StringComparer.OrdinalIgnoreCase), "the owner's Steam, which any account could change, is among them");
        Is(Session.IsAdministrator(Environment.UserName) && !Session.IsAdministrator(((NTAccount)new SecurityIdentifier(WellKnownSidType.AccountGuestSid, user.AccountDomainSid).Translate(typeof(NTAccount))).Value.Split('\\')[1]), "administrators are recognised");

        var key = @"Software\SecondSeatTest"; try { typeof(Kiosk).GetMethod("Write", Hidden).Invoke(null, new object[] { user.Value + "\\" + key, "shell.exe" }); using (var k = Registry.CurrentUser.OpenSubKey(key + @"\Software\Microsoft\Windows\CurrentVersion\Policies\System")) Is((string)k.GetValue("Shell") == "shell.exe" && (int)k.GetValue("DisableTaskMgr") == 1, "the friend's account is told to show our screen"); } finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    // The weekly look into the homes, and the words on the friend's screen while the owner is looking.
    static void Eyes()
    {
        var folder = Temp("homes"); var file = Path.Combine(folder, "homes.txt"); var now = DateTime.UtcNow; Is(Fence.Due(file, "a", now), "the homes are gone through the first time"); File.WriteAllText(file, "a"); File.SetLastWriteTimeUtc(file, now.AddDays(-6));
        Is(!Fence.Due(file, "a", now) && Fence.Due(file, "a|b", now), "not again within a week, but at once when somebody new has a home here"); File.SetLastWriteTimeUtc(file, now.AddDays(-8)); bool old = Fence.Due(file, "a", now); File.SetLastWriteTimeUtc(file, now.AddDays(2)); Is(old && Fence.Due(file, "a", now), "again after a week, and when the clock was wrong"); Directory.Delete(folder, true);

        const string Name = @"Global\SeatViewReady"; Func<bool> watched = () => (bool)typeof(SeatPlay).GetMethod("Watched", Hidden).Invoke(null, null); EventWaitHandle real; if (EventWaitHandle.TryOpenExisting(Name, out real)) { real.Dispose(); Console.WriteLine("    skipped: somebody is looking right now"); return; }
        SeatPlay.List = Path.Combine(Path.GetTempPath(), "seat-no-list"); Look.Start(); var play = new SeatPlay(); var text = play.Bar.Find<System.Windows.Controls.TextBlock>("Eyes"); var look = typeof(SeatPlay).GetMethod("Look1", Hidden); look.Invoke(play, null); var calm = text.Text; bool before = watched(); string seen; using (new EventWaitHandle(false, EventResetMode.AutoReset, Name)) { look.Invoke(play, null); seen = text.Text; } look.Invoke(play, null);
        Is(!before && calm.Contains("может видеть") && seen.Contains("сейчас смотрит") && text.Text == calm, "the friend's screen says when the owner is looking, and when they have stopped");
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetFileSecurityW(string file, int what, byte[] sd);

    // Our reckoning of rights against Windows itself: hundreds of lists of entries in any order, and for each the question is put to both.
    static void Rights()
    {
        var me = WindowsIdentity.GetCurrent(); var mine = new HashSet<string>(me.Groups.Select(g => g.Value)) { me.User.Value }; var folder = Temp("rights"); var file = Path.Combine(folder, "a.txt"); File.WriteAllText(file, "x"); var random = new Random(11); var names = new[] { me.User.Value, "S-1-1-0", "S-1-5-11", "S-1-5-32-545", me.User.AccountDomainSid + "-513", "S-1-5-32-546", "S-1-5-21-1-2-3-1000" }; var bits = new[] { 1, 2, 4, 8, 0x10, 0x20 }; int asked = 0, wrong = 0, yes = 0;
        try
        {
            for (int round = 0; round < 700; round++)
            {
                var acl = new System.Security.AccessControl.RawAcl(2, 8); Action<System.Security.AccessControl.AceFlags, bool, int, string> add = (f, allow, mask, who) => acl.InsertAce(acl.Count, new System.Security.AccessControl.CommonAce(f, allow ? System.Security.AccessControl.AceQualifier.AccessAllowed : System.Security.AccessControl.AceQualifier.AccessDenied, mask, new SecurityIdentifier(who), false, null)); add(0, true, 0x120080, "S-1-1-0"); // the least that asking takes
                for (int k = random.Next(6); k > 0; k--) { int mask = random.Next(5) == 0 ? new[] { 0x10000000, unchecked((int)0x80000000), 0x40000000, 0x20000000 }[random.Next(4)] : random.Next(64); add(random.Next(4) == 0 ? System.Security.AccessControl.AceFlags.Inherited : 0, random.Next(2) == 0, mask == 0 ? 1 : mask, names[random.Next(names.Length)]); }
                var sd = new System.Security.AccessControl.RawSecurityDescriptor(System.Security.AccessControl.ControlFlags.DiscretionaryAclPresent | System.Security.AccessControl.ControlFlags.DiscretionaryAclProtected | System.Security.AccessControl.ControlFlags.SelfRelative, null, null, null, acl); var b = new byte[sd.BinaryLength]; sd.GetBinaryForm(b, 0); if (!SetFileSecurityW(file, 4, b)) throw new System.ComponentModel.Win32Exception(); int ours; using (var i = new Item(file, false, false)) ours = Item.Granted(i.Now, mine);
                foreach (var bit in bits) { bool windows = Item.Can(file, bit); asked++; if (windows) yes++; if (windows != ((ours & bit) != 0)) { if (wrong++ < 3) Console.WriteLine("    differs on " + bit.ToString("x") + ": " + sd.GetSddlForm(System.Security.AccessControl.AccessControlSections.Access)); } }
            }
        }
        finally { Cmd("icacls \"" + folder + "\" /reset /T >nul"); Directory.Delete(folder, true); }
        Is(wrong == 0 && yes > 500 && yes < asked - 500, "what we reckon and what Windows does agree in all " + asked + " cases (" + yes + " times yes)");
    }

    [DllImport("gdi32")] static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr process, out int priority);

    static void Load()
    {
        Is(Watch.Threads(50, 16) == 0xff00 && Watch.Threads(25, 16) == 0xf000 && Watch.Threads(100, 16) == 0xffff && Watch.Threads(25, 4) == 0xc && Watch.Threads(1, 2) == 3 && Watch.Threads(100, 64) == ulong.MaxValue, "the friend gets the last threads of the processor");
        var games = new[] { @"D:\Games\One" }; var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows); Func<string, bool> may = p => Watch.Allowed(p, games);
        Is(may(@"D:\Games\One\bin\x.exe") && may(@"d:\games\one\x.exe") && may(win + @"\System32\dwm.exe") && may(win + @"\System32\conhost.exe"), "games and Windows itself may run"); var defender = @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\DefenderSessionHelper.exe"; var tip = @"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe";
        Is(Watch.Allowed(defender, games, false) && Watch.Allowed(tip, games, false) && !Watch.Allowed(tip, games, true) && !Watch.Allowed(win + @"\explorer.exe", games, false) && !Watch.Allowed(@"C:\Users\SeatGuest\x.exe", games, false), "helpers of Windows and of the antivirus are left alone, unless the friend has started them");
        Is(!may(@"D:\Games\One2\x.exe") && !may(@"D:\Games\x.exe") && !may(win + @"\System32\cmd.exe") && !may(win + @"\explorer.exe") && !may(win + @"\System32\WindowsPowerShell\v1.0\powershell.exe") && !may(win + @"\Temp\x.exe") && !may(@"C:\Users\SeatGuest\Downloads\x.exe") && !may(@"C:\Program Files\Mozilla Firefox\firefox.exe"), "everything else may not");

        var folder = Temp("load"); var exe = Path.Combine(folder, "game.exe"); File.Copy(Assembly.GetExecutingAssembly().Location, exe); var c = new RemoteConfig { cpu = 50, games = new[] { new Game { name = "One", exe = exe } } };
        using (var me = Process.GetCurrentProcess()) using (var w = new Watch((uint)me.SessionId, c, t => { }, true)) using (var p = Process.Start(new ProcessStartInfo(exe, "spin") { UseShellExecute = false, CreateNoWindow = true }))
            try
            {
                Thread.Sleep(500); w.Hold(p.Handle); p.Refresh(); Is((ulong)p.ProcessorAffinity.ToInt64() == Watch.Threads(50, Environment.ProcessorCount) && p.PriorityClass == ProcessPriorityClass.BelowNormal, "a held game: threads " + p.ProcessorAffinity.ToInt64().ToString("x") + ", priority " + p.PriorityClass);
                c.cpu = 25; w.Limit(c); p.Refresh(); Is((ulong)p.ProcessorAffinity.ToInt64() == Watch.Threads(25, Environment.ProcessorCount), "the share changes while it runs: " + p.ProcessorAffinity.ToInt64().ToString("x"));
                int before, after; D3DKMTGetProcessSchedulingPriorityClass(p.Handle, out before); var set = (int)typeof(Watch).GetMethod("D3DKMTSetProcessSchedulingPriorityClass", Hidden).Invoke(null, new object[] { p.Handle, 1 }); D3DKMTGetProcessSchedulingPriorityClass(p.Handle, out after); Is(set == 0 && after == 1, "graphics priority " + before + " -> " + after + " (2 normal, 1 below)");
                Func<double> spent = () => { p.Refresh(); var a = p.TotalProcessorTime; Thread.Sleep(700); p.Refresh(); return (p.TotalProcessorTime - a).TotalMilliseconds; };
                var busy = spent(); w.Pause(true); Thread.Sleep(100); var still = spent(); w.Pause(false); var again = spent(); Is(busy > 200 && still < 20 && again > 200, "pause: " + (int)busy + " ms of work, " + (int)still + " while paused, " + (int)again + " after"); w.Stop(); Is(p.WaitForExit(3000), "the game is closed on request");
            }
            finally { if (!p.HasExited) p.Kill(); }
        for (int i = 0; i < 20; i++) try { Directory.Delete(folder, true); break; } catch (Exception) { Thread.Sleep(100); }
    }

    static void Settings()
    {
        // The answer that spares Sunshine eight seconds: the pipe is there again at once after each question, for the friend, and gone afterwards.
        var channel = "seat-test-" + Guid.NewGuid().ToString("N"); var nobody = new SecurityIdentifier("S-1-5-21-1-2-3-1002"); using (var none = new NoDriver(nobody, channel))
        {
            for (int i = 0; i < 5; i++) using (var ask = new System.IO.Pipes.NamedPipeClientStream(".", channel, System.IO.Pipes.PipeDirection.InOut)) { ask.Connect(400); if (i == 0) { var who = ask.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<System.IO.Pipes.PipeAccessRule>().Select(x => x.IdentityReference).ToList(); Is(who.Count == 2 && who.Contains(nobody) && who.Contains(System.Security.Principal.WindowsIdentity.GetCurrent().User), "only the friend and the service may open the pipe"); } }
            using (var second = new NoDriver(nobody, channel)) Thread.Sleep(50); Thread.Sleep(100); Is(none.Asked >= 5, "Sunshine gets its answer at once, every time");
        }
        bool still = true; try { using (var ask = new System.IO.Pipes.NamedPipeClientStream(".", channel, System.IO.Pipes.PipeDirection.InOut)) ask.Connect(500); } catch (TimeoutException) { still = false; } Is(!still, "and the pipe goes when the seat is closed");
        var c = new RemoteConfig(); var text = Sunshine.Text(c, @"C:\ProgramData\Seat\guest", @"C:\ProgramData\Seat\apps.json"); Func<string, bool> has = l => text.Split('\n').Contains(l);
        Is(has("lan_encryption_mode = 2") && has("wan_encryption_mode = 2") && has("origin_web_ui_allowed = pc") && has("upnp = disabled") && has("controller = disabled") && has("file_state = C:/ProgramData/Seat/guest/state.json"), "the stream is always encrypted, its settings page is for this PC only");
        Is(Net.Without(new[] { "192.168.0.0/16" }, IPAddress.Parse("192.168.1.5")) == "192.168.0.0-192.168.1.4,192.168.1.6-192.168.255.255" && Net.Without(new[] { "10.0.0.0/8" }, null) == "10.0.0.0-10.255.255.255" && Net.Without(new[] { "10.0.0.0/8" }, IPAddress.Parse("10.0.0.0")) == "10.0.0.1-10.255.255.255", "the home network without one address");
        var guest = new SecurityIdentifier("S-1-5-32-546"); var rules = Wall.Rules(c, @"C:\Program Files\Seat\Seat.exe", Sunshine.Exe, guest); Is(rules.Count == 5, "Windows accepts all five firewall rules (they are not added)");
        foreach (dynamic r in rules) Console.WriteLine("    " + (r.Direction == 1 ? "in " : "out") + (r.Action == 1 ? " allow " : " block ") + r.Name + " ports " + (r.LocalPorts ?? "any") + " addresses " + r.RemoteAddresses); dynamic home = rules[4]; Is(Net.Networks().All(n => ((string)home.RemoteAddresses).Contains(n.Split('/')[0])), "every network of this PC is in it: " + Net.Networks().Count); Is(((string)home.LocalUserAuthorizedList).Contains(guest.Value), "the home network is closed for the friend's account only");
        dynamic stream = rules[1]; stream.RemoteAddresses = "192.168.1.5"; Is(((string)stream.RemoteAddresses).StartsWith("192.168.1.5"), "a stream rule can be handed over to one address"); Wall.Check(); Is(true, "the firewall of this PC is on and refuses by default"); foreach (var a in Net.Addresses()) Is(SeatId.Address(SeatId.Of(a.Value)).Equals(a.Value), "this PC has an ID in: " + a.Key);
        var json = new System.Web.Script.Serialization.JavaScriptSerializer(); var seat = json.Deserialize<SeatConfig>("{\"user\":\"SeatGuest\",\"size\":\"1920x1080\",\"remote\":{\"cpu\":25,\"games\":[{\"name\":\"One\",\"exe\":\"D:\\\\G\\\\One\\\\b\\\\x.exe\",\"folder\":\"D:\\\\G\\\\One\",\"writes\":true}]}}"); Is(seat.remote.cpu == 25 && seat.remote.port == 47989 && seat.remote.Games[0].Root == @"D:\G\One" && seat.remote.Games[0].writes && !json.Serialize(seat.remote.Games).Contains("Root"), "settings are read");
        Is(json.Deserialize<SeatConfig>(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("SEAT_ROOT") ?? ".", "seat.example.json"))).remote == null, "the old settings still mean a second seat at the same PC");
    }

    // Answers like Sunshine does: a pending request on GET, its result on POST.
    static void FakeSunshine(int port, X509Certificate2 paper, List<string> heard)
    {
        var l = new TcpListener(IPAddress.Loopback, port); l.Start(); new Thread(() =>
        {
            while (true) using (var c = l.AcceptTcpClient()) using (var s = new SslStream(c.GetStream()))
                try
                {
                    s.AuthenticateAsServer(paper, false, SslProtocols.Tls12, false); var head = new List<string>(); string line; while ((line = Handshake.Hear(s).TrimEnd('\r')) != "") head.Add(line);
                    var size = head.Where(h => h.StartsWith("Content-Length:")).Select(h => int.Parse(h.Substring(15))).FirstOrDefault(); if (head.Any(h => h.StartsWith("Expect:"))) { var go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"); s.Write(go); s.Flush(); }
                    var body = size > 0 ? Encoding.UTF8.GetString(Handshake.Take(s, size)) : ""; lock (heard) heard.Add(head[0] + " " + (head.Any(h => h.StartsWith("Authorization: Basic ")) ? "auth " : "") + body);
                    var answer = head[0].StartsWith("GET") ? "{\"pairings\":[{\"id\":\"ffffffffffffffffffffffffffffffff\",\"name\":\"stranger\",\"address\":\"10.9.9.9\"},{\"id\":\"0123456789abcdef0123456789abcdef\",\"name\":\"x\",\"address\":\"127.0.0.1\"}]}" : "{\"status\":true}"; var b = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + answer.Length + "\r\nConnection: close\r\n\r\n" + answer); s.Write(b); s.Flush();
                }
                catch (Exception) { }
        }) { IsBackground = true }.Start();
    }

    static string Pem(X509Certificate2 c) { return "-----BEGIN CERTIFICATE-----\\n" + Convert.ToBase64String(c.RawData, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\\n") + "\\n-----END CERTIFICATE-----\\n"; }

    // The friend's program from the button to the game, with a Moonlight that only writes down what it was told.
    static void Friend()
    {
        var folder = Temp("friend"); var log = Path.Combine(folder, "log.txt"); File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(folder, "Moonlight.exe")); File.WriteAllText(Path.Combine(folder, "second-seat.sum"), Package.Moonlight.Sum); typeof(Connect).GetField("folder", Hidden).SetValue(null, folder); Look.Start(); Func<X509Certificate2> paper = () => (X509Certificate2)typeof(SeatGate).GetMethod("Paper", Hidden).Invoke(null, null);
        const int Port = 47931; Handshake.Door = 47941; var heard = new List<string>(); using (var web = paper()) using (var real = paper()) using (var stranger = paper())
        {
            FakeSunshine(Port + 1, web, heard); var c = new RemoteConfig { port = Port }; var sun = (Sunshine)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Sunshine)); foreach (var f in new Dictionary<string, object> { { "c", c }, { "name", "seat" }, { "password", "secret" }, { "json", new System.Web.Script.Serialization.JavaScriptSerializer() } }) typeof(Sunshine).GetField(f.Key, Hidden).SetValue(sun, f.Value);
            var password = Handshake.NewPassword(); var moves = new List<bool>(); var welcome = "{\"port\":" + Port + ",\"app\":\"Second seat\",\"size\":\"1920x1080\",\"fps\":60,\"kbps\":30000,\"seal\":\"" + Handshake.Seal(real.RawData) + "\"}";
            using (var gate = new SeatGate(Handshake.Door, password, () => welcome, sun.Pair, (who, came) => { lock (moves) moves.Add(came); }, x => { }))
            {
                var program = new Connect(); var session = typeof(Connect).GetMethod("Session", Hidden); Func<string> go = () => { try { session.Invoke(program, new object[] { IPAddress.Loopback, password }); return null; } catch (TargetInvocationException e) { return e.InnerException.Message; } };
                File.WriteAllText(Path.Combine(folder, "shows.txt"), Pem(stranger)); var why = go(); Is(why != null && why.StartsWith("Кто-то в сети выдаёт себя") && File.ReadAllLines(log).All(l => !l.StartsWith("stream")) && !File.Exists(Path.Combine(folder, @"Moonlight Game Streaming Project\Moonlight.ini")), "somebody who pretends to be the host during the first meeting is noticed, and no picture is opened");
                File.Delete(log); heard.Clear(); File.WriteAllText(Path.Combine(folder, "shows.txt"), Pem(real)); why = go(); var told = File.ReadAllLines(log); Is(why == null && told.Length == 2 && told[0].StartsWith("pair 127.0.0.1:47931 --pin ") && told[1].StartsWith("stream 127.0.0.1:47931 \"Second seat\" --resolution 1920x1080 --fps 60 --bitrate 30000"), "ID and password are enough: pair, stream " + why); Console.WriteLine("    " + told[1]);
                var pin = told[0].Substring(told[0].Length - 4); Is(heard.Any(x => x.StartsWith("POST /api/pin") && x.Contains(" auth ") && x.Contains("0123456789abcdef0123456789abcdef") && x.Contains("\"" + pin + "\"") && !x.Contains("ffffffff")), "the PIN went to the friend's own request, not to a stranger's");
                for (int i = 0; i < 40 && moves.Count < 4; i++) Thread.Sleep(50); Is(moves.SequenceEqual(new[] { true, false, true, false }), "the ports were opened for the game and closed after it"); File.Delete(log); Is(go() == null && File.ReadAllLines(log).Select(l => l.Split(' ')[0]).SequenceEqual(new[] { "list", "stream" }), "the second time there is nothing to pair");
                File.Delete(log); File.WriteAllText(Path.Combine(folder, "long"), ""); new Thread(() => { for (int i = 0; i < 150 && !(File.Exists(log) && File.ReadAllText(log).Contains("stream")); i++) Thread.Sleep(50); Thread.Sleep(200); gate.Kick(); }).Start(); var clock = Stopwatch.StartNew(); why = go(); Is(why != null && why.StartsWith("Хозяин отключил") && clock.Elapsed.TotalSeconds < 15, "when the owner disconnects the friend, the game on their side closes (" + clock.Elapsed.TotalSeconds.ToString("0.0") + " s)");
            }
        }
        for (int i = 0; i < 20; i++) try { Directory.Delete(folder, true); break; } catch (Exception) { Thread.Sleep(100); }
        var good = "{\"port\":47989,\"app\":\"Second seat\",\"size\":\"1920x1080\",\"fps\":60,\"kbps\":30000,\"seal\":\"" + new string('a', 64) + "\"}"; Is(Welcome.Of(good).Width == 1920, "what the host says is read"); int refused = 0; var bad = new[] { "", "null", "[]", "{", "{}", good.Replace("1920x1080", "1920x1080 --evil"), good.Replace("Second seat", "a\\\" --evil"), good.Replace(":60,", ":\"60\","), good.Replace(":60,", ":100000,"), good.Replace("47989", "80"), good.Replace("aaaa", "AAAA"), good.Replace("30000", "99999999999999999999") };
        foreach (var b in bad) try { Welcome.Of(b); Console.WriteLine("    taken: " + b); } catch (Refused) { refused++; } Is(refused == bad.Length, "a foreign host cannot add options to the command line or bring the program down (" + refused + " tries)");
        var aimed = Connect.Aim("[General]\r\nkey=x\r\nmdns=true\r\n\r\n[hosts]\r\n1\\localaddress=26.1.2.3\r\n1\\localport=47989\r\n1\\manualaddress=26.1.2.3\r\n1\\manualport=47989\r\n1\\srvcert=y\r\nsize=1", "127.0.0.1", 50000); Is(aimed == "[General]\r\nmdns=false\r\nkey=x\r\n\r\n[hosts]\r\n1\\localaddress=\r\n1\\localport=0\r\n1\\manualaddress=127.0.0.1\r\n1\\manualport=50000\r\n1\\srvcert=y\r\nsize=1" && Connect.Aim("", "a", 1) == "[General]\r\nmdns=false\r\n" && Connect.Aim(aimed, "127.0.0.1", 50000) == aimed, "Moonlight is given one address and nothing to look for");
        var said = Connect.Message("Second seat\r\nID: 323 223 581 05  (Домашняя сеть)\r\nID: 043 686 812 60  (Radmin)\r\nПароль: 7FAT-RXZ9-YTB2"); Is(said != null && said[0] == "323 223 581 05" && said[1] == "7FAT-RXZ9-YTB2" && Connect.Message("323 223 581 05") == null && Connect.Message("привет") == null, "the whole message of the owner can be pasted");
        Is(SeatPanel.Whole(@"D:\SteamLibrary\steamapps\common\My Game\bin\x64\g.exe") == @"D:\SteamLibrary\steamapps\common\My Game" && SeatPanel.Whole(@"D:\Games\One\Binaries\Win64\g.exe") == @"D:\Games\One" && SeatPanel.Whole(@"D:\Games\Two\g.exe") == @"D:\Games\Two" && SeatPanel.Whole(@"D:\bin\g.exe") == @"D:\bin", "the folder of the whole game is found, never a whole disk");
    }

    // The service itself cannot run here, but its small parts can.
    static void Inside()
    {
        var seat = new Seat(new Board()); Func<string, object> ask = m => typeof(Seat).GetMethod(m, Hidden).Invoke(seat, null); var asked = (Queue<string>)typeof(Seat).GetField("asked", Hidden).GetValue(seat); foreach (var x in new[] { "nonsense", "open; rm", "OPEN", "" }) seat.Command(x, 1); Is(asked.Count == 0, "only known requests are taken"); foreach (var x in new[] { "games", "close", "games" }) asked.Enqueue(x); Is((bool)ask("Cancelled") && asked.Count == 0 && !(bool)ask("Cancelled"), "a click on Close is not lost behind other requests");
        var board = new Board(); long a1 = 0, b1 = 0; board.Show(Phase.Open, "x\r\ny"); board.Tell("{}"); Is(board.Next(ref a1, ref b1, 0) == "Open|x  y" && board.Next(ref a1, ref b1, 0) == "+{}" && board.Next(ref a1, ref b1, 0) == null, "state and report travel side by side");
        if (Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith(@"\seat"))) Console.WriteLine("    the service is installed here, the test of a false one is left out");
        else using (var trap = new System.IO.Pipes.NamedPipeServerStream(SeatDoor.Name)) { string why = null; try { Pipes.ToService(1000).Dispose(); } catch (IOException e) { why = e.Message; } Is(why != null && why.StartsWith("Another program"), "a program that pretends to be the service is not believed"); }
        // The finished programs, not the test one: each has to bring every window it can open.
        var made = Environment.GetEnvironmentVariable("SEAT_ROOT") ?? "."; foreach (var p in new Dictionary<string, string[]> { { "SecondSeatConnect.exe", new[] { "Theme", "Connect", "Ask" } }, { @"dist\Seat.exe", new[] { "Theme", "Panel", "Play", "Ask" } }, { @"dist\Setup.exe", new[] { "Theme", "Setup", "Ask" } }, { "SecondSeatSetup.exe", new[] { "Theme", "Setup", "Ask", "" } } }) { var file = Path.Combine(made, p.Key); if (!File.Exists(file)) { Console.WriteLine("    " + p.Key + " is not built, left out"); continue; } var has = Assembly.ReflectionOnlyLoad(File.ReadAllBytes(file)).GetManifestResourceNames(); Is(p.Value.All(n => has.Contains(n == "" ? "dist" : n + ".xaml")), p.Key + " brings all its windows"); }
        var exe = Path.Combine(Environment.GetEnvironmentVariable("SEAT_ROOT") ?? ".", @"dist\seatmoat.exe"); if (!File.Exists(exe)) { Console.WriteLine("    seatmoat.exe is not built, its test is left out"); return; }
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port.ToString(); Func<string, string[]> closed = s => { using (var p = Process.Start(new ProcessStartInfo(exe, s) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true })) { var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return o.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries); } };
        int mine; using (var me = Process.GetCurrentProcess()) mine = me.SessionId; Is(closed("list 9999").Contains(port) && !closed("list " + mine).Contains(port), /* the words of its answer are: kind, address, port */ "programs of the owner that listen on this PC are found, the friend's own are left alone"); l.Stop(); var answer = string.Join(" ", closed("guard S-1-5-32-546 9999")); Is(answer.StartsWith("error") || answer.StartsWith("ready"), "the guard of the inner ports says how it went: " + answer);
    }

    static int Moonlight(string[] a)
    {
        var folder = AppDomain.CurrentDomain.BaseDirectory; var line = string.Join(" ", a.Select(x => x.Contains(" ") ? "\"" + x + "\"" : x)); for (int i = 0; ; i++) try { File.AppendAllText(Path.Combine(folder, "log.txt"), line + "\r\n"); break; } catch (IOException) { if (i > 50) throw; Thread.Sleep(20); }
        var ini = Path.Combine(folder, @"Moonlight Game Streaming Project\Moonlight.ini"); if (a[0] == "list") return File.Exists(ini) ? 0 : 1;
        if (a[0] == "pair") { Directory.CreateDirectory(Path.GetDirectoryName(ini)); Action<string> write = cert => File.WriteAllText(ini, "[General]\r\ncertificate=\"@ByteArray(-----BEGIN CERTIFICATE-----\\nAAAA\\n-----END CERTIFICATE-----\\n)\"\r\n\r\n[hosts]\r\n1\\hostname=PC\r\n1\\srvcert=\"@ByteArray(" + cert + ")\"\r\nsize=1\r\n"); write("-----BEGIN CERTIFICATE-----\\n-----END CERTIFICATE-----\\n"); Thread.Sleep(1500); write(File.ReadAllText(Path.Combine(folder, "shows.txt"))); }
        Thread.Sleep(a[0] == "pair" || File.Exists(Path.Combine(folder, "long")) ? 20000 : 1000); return 0;
    }

    [STAThread] static int Main(string[] a)
    {
        var me = Assembly.GetExecutingAssembly().Location; if (Path.GetFileName(me) == "Moonlight.exe") return Moonlight(a); if (Path.GetFileName(me) == "mullvad.exe") return LineTests.FakeMullvad(a); if (a.Length > 0 && a[0] == "relay") { Relay.Run(a); return 0; } if (a.Length > 1 && a[0] == "frames") return FrameCap.Run(a[1]); if (a.Length > 0 && a[0] == "listen") { TwinTests.Listen(); return 0; } if (a.Length > 0 && a[0] == "window") { SteamTests.Other(); return 0; } if (a.Length > 0 && a[0] == "spin") { for (var end = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < end;) { } return 0; }
        Console.OutputEncoding = new UTF8Encoding(false); var groups = new Dictionary<string, Action> { { "gate", GateTests.Run }, { "disks", Disks }, { "rights", Rights }, { "eyes", Eyes }, { "steam", SteamTests.Peace }, { "desk", SteamTests.Desk }, { "lang", LangTests.Run }, { "twin", TwinTests.Copies }, { "together", TwinTests.Together }, { "load", Load }, { "settings", Settings }, { "friend", Friend }, { "fetch", FetchTests.Run }, { "inside", Inside }, { "line", LineTests.Way }, { "speed", LineTests.Speed }, { "road", LineTests.Road }, { "linux", LineTests.Linux }, { "limits", NewTests.Limits }, { "renewal", NewTests.Renewal } };
        if (a.Length > 0) { try { Lang.Key = @"Software\SecondSeatTest-none"; Lang.Set("ru"); /* the other tests read the Russian texts */ SeatPlay.Tongue = Path.Combine(Path.GetTempPath(), "seat-no-language"); /* not the one a real friend has chosen on this PC */ groups[a[0]](); return 0; } catch (Exception e) { Console.WriteLine(e); return 1; } }
        // The groups do not depend on each other, so they run side by side.
        var all = groups.Keys.Select(g => new { g, p = Process.Start(new ProcessStartInfo(me, g) { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 }) }).Select(x => new { x.g, x.p, text = x.p.StandardOutput.ReadToEndAsync() }).ToList(); bool good = true;
        foreach (var x in all) { if (!x.p.WaitForExit(60000)) x.p.Kill(); Console.WriteLine("== " + x.g + "\r\n" + x.text.Result); good &= x.p.ExitCode == 0; } Console.WriteLine(good ? "Online tests passed." : "Online tests FAILED."); return good ? 0 : 1;
    }
}
