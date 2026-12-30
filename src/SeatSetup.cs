using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.DirectoryServices.AccountManagement;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Second seat setup")]
[assembly: AssemblyProduct("Second seat")]
[assembly: AssemblyVersion("0.9.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
// The setup runs as administrator from the downloads folder: a library somebody has put there must not be taken for one of Windows.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

class Choice
{
    public string Name, Value, Path; public Size Size; public int Scale = 100;
    public override string ToString() { return Name; }
}

static class Hardware
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Display { public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text; public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string screen, int index, ref Display display, int flags);
    [DllImport("user32")] static extern IntPtr MonitorFromPoint(Point at, int otherwise);
    [DllImport("shcore")] static extern int GetDpiForMonitor(IntPtr monitor, int kind, out int x, out int y);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetRawInputDeviceInfoW(IntPtr device, uint what, StringBuilder text, ref int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, int share, IntPtr security, int how, uint flags, IntPtr template);
    [DllImport("hid", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(Microsoft.Win32.SafeHandles.SafeFileHandle device, StringBuilder text, int bytes);

    static IEnumerable<KeyValuePair<string, string>> Present(string kind)
    {
        using (var found = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE Status='OK' AND PNPClass='" + kind + "'").Get())
            return found.Cast<ManagementObject>().Select(d => new KeyValuePair<string, string>((string)d["DeviceID"], (string)d["Name"])).ToList();
    }

    public static List<Choice> Sounds() { return Present("AudioEndpoint").Where(d => d.Key.Contains("{0.0.0.")).Select(d => new Choice { Name = d.Value, Value = d.Value }).OrderBy(c => c.Name).Concat(new[] { new Choice { Name = "The default output of this PC", Value = "" } }).ToList(); }

    static string PathOf(Screen screen) { var d = new Display { Size = Marshal.SizeOf(typeof(Display)) }; return EnumDisplayDevicesW(screen.DeviceName, 0, ref d, 1) ? d.Id : ""; }

    public static Screen ScreenOf(Choice monitor) { return Screen.AllScreens.FirstOrDefault(s => PathOf(s).IndexOf(monitor.Path, StringComparison.OrdinalIgnoreCase) >= 0); }

    public static List<Choice> SpareMonitors()
    {
        var all = Present("Monitor").Select(d => d.Key.Split('\\')).Where(id => id.Length == 3).ToList(); var main = PathOf(Screen.PrimaryScreen);
        return all.Select(id =>
        {
            var c = new Choice { Name = id[1], Path = id[1] + "#" + id[2] + "#", Size = new Size(1920, 1080) };
            c.Value = all.Count(other => other[1] == id[1]) > 1 ? c.Path : id[1]; ReadEdid(string.Join("\\", id), c); if (c.Size.Height >= 2160) c.Scale = 150;
            var screen = ScreenOf(c); if (screen == null) return c;
            int x, y; c.Size = screen.Bounds.Size; if (GetDpiForMonitor(MonitorFromPoint(screen.Bounds.Location, 2), 0, out x, out y) == 0) c.Scale = x * 100 / 96;
            return c;
        }).Where(c => main.IndexOf(c.Path, StringComparison.OrdinalIgnoreCase) < 0).OrderBy(c => c.Name).ToList();
    }

    static void ReadEdid(string id, Choice monitor)
    {
        using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters"))
        {
            var e = k == null ? null : k.GetValue("EDID") as byte[]; if (e == null || e.Length < 128) return;
            for (int at = 54; at < 126; at += 18)
                if (e[at] != 0 || e[at + 1] != 0) { if (at == 54) monitor.Size = new Size(e[at + 2] | e[at + 4] >> 4 << 8, e[at + 5] | e[at + 7] >> 4 << 8); }
                else if (e[at + 3] == 0xfc) monitor.Name = Encoding.ASCII.GetString(e, at + 5, 13).Split('\n')[0].Trim() + " (" + monitor.Name + ")";
        }
    }

    public static string InputPath(IntPtr device) { var size = 512; var name = new StringBuilder(size); GetRawInputDeviceInfoW(device, 0x20000007, name, ref size); return name.ToString(); }

    // null: not a USB device
    public static string UsbId(string path) { var m = Regex.Match(path, "VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase); return m.Success ? (m.Groups[1].Value + ":" + m.Groups[2].Value).ToUpperInvariant() : null; }

    public static string ProductName(string path)
    {
        using (var device = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) { var name = new StringBuilder(128); return !device.IsInvalid && HidD_GetProductString(device, name, 254) ? name.ToString().Trim() : ""; }
    }
}

static class Account
{
    [DllImport("wtsapi32")] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr answer, out int size);
    [DllImport("wtsapi32")] static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LogonUserW(string user, string domain, string password, int kind, int provider, out IntPtr token);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    static string Ask(int what) { IntPtr answer; int size; if (!WTSQuerySessionInformationW(IntPtr.Zero, Process.GetCurrentProcess().SessionId, what, out answer, out size)) return ""; try { return Marshal.PtrToStringUni(answer); } finally { WTSFreeMemory(answer); } }

    // The administrator who answered the UAC prompt can be someone else.
    public static SecurityIdentifier AtTheScreen()
    {
        const int UserName = 5, Domain = 7; var name = Ask(UserName); if (name == "") throw new Exception("Run the setup from the desktop of the person who owns the first seat.");
        return (SecurityIdentifier)new NTAccount(Ask(Domain), name).Translate(typeof(SecurityIdentifier));
    }

    static List<KeyValuePair<string, string>> Local()
    {
        using (var found = new ManagementObjectSearcher("SELECT Name, SID FROM Win32_UserAccount WHERE LocalAccount=True AND Disabled=False").Get()) return found.Cast<ManagementObject>().Select(u => new KeyValuePair<string, string>((string)u["Name"], (string)u["SID"])).ToList();
    }

    public static string[] Others(SecurityIdentifier owner) { return Local().Where(u => u.Value != owner.Value).Select(u => u.Key).ToArray(); }

    public static void Ready(string name, string password, SecurityIdentifier owner)
    {
        var known = Local().FirstOrDefault(u => u.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (known.Value == owner.Value) throw new Exception("The second seat needs an account of its own, not the one you are using now.");
        if (known.Key == null) Create(name, password);
        IntPtr token; if (!LogonUserW(name, ".", password, 2, 0, out token)) throw new Exception("Windows did not accept this account: " + new Win32Exception().Message + "."); CloseHandle(token);
    }

    public const string GuestName = RemoteConfig.Guest; const string Mark = "Second seat: friend over the network";

    // An account only for the friend, with a password that nobody has to know. A real person's account is never turned into it.
    public static string Guest()
    {
        var password = Handshake.NewPassword() + "-" + Handshake.NewPassword().ToLowerInvariant() + "!";
        using (var here = new PrincipalContext(ContextType.Machine)) using (var old = UserPrincipal.FindByIdentity(here, IdentityType.SamAccountName, GuestName))
        {
            if (old != null && old.Description != Mark) throw new Exception("Учётная запись " + GuestName + " уже есть, и создала её другая программа.");
            if (old != null) { old.SetPassword(password); return password; }
            using (var who = new UserPrincipal(here) { SamAccountName = GuestName, Description = Mark, PasswordNeverExpires = true, UserCannotChangePassword = true })
            { who.SetPassword(password); who.Save(); using (var users = GroupPrincipal.FindByIdentity(here, IdentityType.Sid, "S-1-5-32-545")) { users.Members.Add(who); users.Save(); } }
        }
        return password;
    }

    static void Create(string name, string password)
    {
        using (var here = new PrincipalContext(ContextType.Machine)) using (var who = new UserPrincipal(here) { SamAccountName = name, PasswordNeverExpires = true })
        {
            who.SetPassword(password); who.Save();
            using (var users = GroupPrincipal.FindByIdentity(here, IdentityType.Sid, "S-1-5-32-545")) { users.Members.Add(who); users.Save(); }
        }
    }
}

static class Setup
{
    const string Dumps = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\svchost.exe", Programs = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SecondSeat", Autostart = @"\Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly string Bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Seat"), Me = Assembly.GetExecutingAssembly().Location, Kept = Path.Combine(Bin, "Setup.exe");
    static readonly string Crash = Path.Combine(Files.Data, "crash"), Settings = Path.Combine(Files.Data, "seat.json");
    static readonly SecurityIdentifier LocalSystem = Sid("S-1-5-18"), Admins = Sid("S-1-5-32-544"), Users = Sid("S-1-5-32-545"), Network = Sid("S-1-5-20");
    static readonly JavaScriptSerializer json = new JavaScriptSerializer();
    static readonly string Journal = Path.Combine(Path.GetTempPath(), "second-seat-setup.log");

    // Everybody can guess this name, so the file is made anew and never written through a link that waits there.
    public static void Log(string text) { try { File.Delete(Journal); using (var f = new StreamWriter(new FileStream(Journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))) f.Write(text); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static SecurityIdentifier Sid(string s) { return new SecurityIdentifier(s); }
    static ServiceController Service() { return ServiceController.GetServices().FirstOrDefault(s => s.ServiceName == "Seat"); }
    public static bool Installed { get { return Service() != null; } }
    public static Dictionary<string, object> Read(string path) { return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path)); }
    public static Dictionary<string, object> Current { get { return File.Exists(Settings) ? Read(Settings) : new Dictionary<string, object> { { "tune", "gfx=1 ack=1" } }; } }
    public static bool KnowsPassword { get { return File.Exists(Path.Combine(Files.Data, "secret")); } }

    static void Run(string exe, string arguments)
    {
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
        { var said = p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) throw new Exception(exe + " " + arguments.Split(' ')[0] + ": " + said.Trim()); }
    }

    static void Allow(string folder, bool alone, params object[] who)
    {
        var rights = alone ? new DirectorySecurity() : Directory.GetAccessControl(folder); if (alone) rights.SetAccessRuleProtection(true, false);
        for (int i = 0; i < who.Length; i += 2) rights.AddAccessRule(new FileSystemAccessRule((SecurityIdentifier)who[i], (FileSystemRights)who[i + 1], InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.SetAccessControl(folder, rights);
    }

    static void Patiently(Action work) { for (int i = 0; ; i++) try { work(); return; } catch (Exception e) { if (i == 20 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(250); } }

    // The service has just stopped and its process may be exiting right now. Unpack waits until its files are free.
    static void End(Process p)
    {
        try { if (p.MainModule.FileName.StartsWith(Bin, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(10000); } }
        catch (Exception e) { if (!(e is InvalidOperationException || e is Win32Exception)) throw; }
    }

    static void Quiet()
    {
        if (Files.Changed() != null) throw new Exception("The second seat is open. Close it from the tray icon and try again.");
        var service = Service(); if (service != null && service.Status != ServiceControllerStatus.Stopped) { service.Stop(); service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
        foreach (var p in Process.GetProcessesByName("Seat").Concat(Process.GetProcessesByName("seatview")).Concat(Process.GetProcessesByName("sunshine")).Concat(Process.GetProcessesByName("seatmoat")).Concat(Process.GetProcessesByName("seatlook"))) End(p);
    }

    // The installed Setup.exe carries nothing inside and only changes the settings or removes the program.
    static void Unpack()
    {
        var inside = Assembly.GetExecutingAssembly().GetManifestResourceStream("dist"); if (inside == null) return;
        Directory.CreateDirectory(Bin); foreach (var old in Directory.GetFiles(Bin)) Patiently(() => File.Delete(old));
        using (var zip = new ZipArchive(inside))
            foreach (var f in zip.Entries.Where(f => f.Name != ""))
            {
                var path = Path.GetFullPath(Path.Combine(Bin, f.FullName.Replace('/', '\\'))); if (!Fence.Inside(path, Bin)) throw new Exception("Bad file name " + f.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)); using (var from = f.Open()) using (var to = File.Create(path)) from.CopyTo(to);
            }
    }

    static readonly string Stream = Path.Combine(Bin, "sunshine");

    static bool Remote(Dictionary<string, object> settings) { object r; return settings != null && settings.TryGetValue("remote", out r) && r != null; }

    static void Save(Dictionary<string, object> settings, string password, SecurityIdentifier owner)
    {
        if (password != "") Files.Lock(Path.Combine(Files.Data, "secret"), password);
        File.WriteAllText(Settings, "{\r\n" + string.Join(",\r\n", settings.Where(s => s.Key != "password").Select(s => "  " + json.Serialize(s.Key) + ": " + json.Serialize(s.Value))) + "\r\n}\r\n");
        var rights = File.GetAccessControl(Settings); rights.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.Modify, AccessControlType.Allow)); File.SetAccessControl(Settings, rights);
    }

    // settings == null: only the program is replaced. tell: what is going on, for the window
    public static void Install(Dictionary<string, object> settings, string password, Action<string, int> tell)
    {
        var owner = Account.AtTheScreen(); if (settings == null && !File.Exists(Settings)) throw new Exception("Nothing is installed yet, settings are needed.");
        var remote = Remote(settings ?? Current); if (remote && Files.Changed() != null) Quiet(); // says that the seat is open
        if (remote) { Directory.CreateDirectory(Bin); if (!Fetch.Here(Package.Sunshine, Stream)) foreach (var p in Process.GetProcessesByName("sunshine")) End(p); Fetch.Bring(Package.Sunshine, Stream, n => tell("Скачиваю Sunshine", n)); Directory.CreateDirectory(Path.Combine(Stream, "config")); } // Sunshine looks for that folder and the friend's account may not create it
        tell("Устанавливаю", -1);
        if (settings != null && remote) { password = Account.Guest(); settings["user"] = Account.GuestName; }
        if (settings != null && password != "") Account.Ready((string)settings["user"], password, owner);
        Quiet(); Unpack();
        Directory.CreateDirectory(Files.Log); Allow(Files.Data, true, LocalSystem, FileSystemRights.FullControl, Admins, FileSystemRights.FullControl, owner, FileSystemRights.ReadAndExecute);
        // The second person gets only the files handed to them.
        if (remote) Allow(Files.Log, true, LocalSystem, FileSystemRights.FullControl, Admins, FileSystemRights.FullControl, owner, FileSystemRights.Modify);
        else Allow(Files.Log, true, LocalSystem, FileSystemRights.FullControl, Admins, FileSystemRights.FullControl, Users, FileSystemRights.Modify);
        Directory.CreateDirectory(Crash); Allow(Crash, true, LocalSystem, FileSystemRights.FullControl, Admins, FileSystemRights.FullControl, Network, FileSystemRights.Modify);
        // (the crash folder holds the memory of a Windows service, with other people's secrets in it)
        if (settings != null) Save(settings, password, owner);
        using (var k = Registry.LocalMachine.OpenSubKey(Dumps)) if (k == null) using (var fresh = Registry.LocalMachine.CreateSubKey(Dumps)) { fresh.SetValue("DumpFolder", Crash); fresh.SetValue("DumpType", 2); fresh.SetValue("DumpCount", 2); }

        var exe = Path.Combine(Bin, "Seat.exe");
        Run("sc.exe", (Installed ? "config" : "create") + " Seat binPath= \"\\\"" + exe + "\\\" service " + owner.Value + "\" start= auto DisplayName= \"Second seat\"");
        Run("sc.exe", "failure Seat reset= 86400 actions= restart/2000/restart/5000/restart/30000");
        using (var k = Registry.Users.CreateSubKey(owner.Value + Autostart)) k.SetValue("Seat", "\"" + exe + "\"");
        using (var k = Registry.LocalMachine.CreateSubKey(Programs))
        {
            foreach (var v in new Dictionary<string, string> { { "DisplayName", "Second seat" }, { "DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3) }, { "DisplayIcon", exe }, { "Publisher", "second-seat contributors" },
                { "URLInfoAbout", "https://github.com/Denuver/second-seat-online" }, { "HelpLink", "https://github.com/Denuver/second-seat-online/issues" }, { "ModifyPath", "\"" + Kept + "\"" }, { "UninstallString", "\"" + Kept + "\" /remove" }, { "QuietUninstallString", "\"" + Kept + "\" /remove /quiet" } }) k.SetValue(v.Key, v.Value);
            k.SetValue("NoRepair", 1); k.SetValue("EstimatedSize", (int)(Directory.GetFiles(Bin, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024));
        }
        Shortcut(exe); Service().Start(); Process.Start("explorer.exe", "\"" + exe + "\""); if (remote) Process.Start("explorer.exe", "\"" + Link + "\""); // through Explorer, so that neither gets our administrator rights
    }

    static readonly string Link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Second seat.lnk");
    static void Shortcut(string exe) { dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic link = shell.CreateShortcut(Link); link.TargetPath = exe; link.Arguments = "panel"; link.Description = "Second seat: control panel"; link.Save(); }

    public static void Remove(Action<string, int> tell)
    {
        tell("Останавливаю", -1); var owner = Account.AtTheScreen(); Quiet(); Wall.Down(); FreeFrames(); OpenFence(t => tell(t, -1)); tell("Удаляю программу", -1); if (Installed) Run("sc.exe", "delete Seat");
        bool ours; using (var k = Registry.LocalMachine.OpenSubKey(Dumps)) ours = k != null && (string)k.GetValue("DumpFolder") == Crash; if (ours) Registry.LocalMachine.DeleteSubKey(Dumps);
        using (var k = Registry.Users.OpenSubKey(owner.Value + Autostart, true)) if (k != null) k.DeleteValue("Seat", false); Registry.Users.DeleteSubKeyTree(owner.Value + @"\Software\SecondSeat", false); Registry.LocalMachine.DeleteSubKey(Programs, false); File.Delete(Link); StepOut();
        foreach (var folder in new[] { Bin, Files.Data }) if (Directory.Exists(folder)) Patiently(() => Directory.Delete(folder, true));
    }

    // Usually closing the seat has done it already.
    static void FreeFrames() { var f = Path.Combine(Files.Data, "limits.json"); if (File.Exists(f)) try { FrameCap.Back(Path.Combine(Bin, "Seat.exe"), json.Deserialize<List<Limit>>(File.ReadAllText(f)), t => { }); } catch (ArgumentException) { } catch (InvalidOperationException) { } }

    // Gives the disks back their old permissions.
    static void OpenFence(Action<string> tell)
    {
        try { var who = (SecurityIdentifier)new NTAccount(Environment.MachineName, Account.GuestName).Translate(typeof(SecurityIdentifier)); TwoSteams.Bar(who, false); Fence.Down(who, tell); } catch (IdentityNotMappedException) { }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool MoveFileExW(string from, string to, int how);

    // A running exe cannot be deleted, but it can be moved out of the folder being deleted.
    static void StepOut()
    {
        if (!Me.Equals(Kept, StringComparison.OrdinalIgnoreCase)) return; const int AfterReboot = 4;
        var aside = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", Path.GetRandomFileName()); File.Move(Me, aside); MoveFileExW(aside, null, AfterReboot);
    }

    [STAThread] static int Main(string[] args)
    {
        var quiet = args.Contains("/quiet"); var remove = args.Contains("/remove"); Log(""); Action<string, int> silent = (text, percent) => { };
        try
        {
            if (!quiet) { Application.EnableVisualStyles(); if (SetupStart.Run(remove)) Application.Run(new SetupForm()); return 0; }
            if (remove) Remove(silent);
            else
            {
                var file = args.FirstOrDefault(a => !a.StartsWith("/")); var settings = file == null ? null : Read(file);
                Install(settings, settings == null || !settings.ContainsKey("password") ? "" : (string)settings["password"], silent); if (file != null) File.Delete(file);
            }
            Log(remove ? "removed" : "installed"); return 0;
        }
        catch (Exception e) { Log("FAILED " + e); if (!quiet) MessageBox.Show(e.Message, "Second seat", MessageBoxButtons.OK, MessageBoxIcon.Warning); return 1; }
    }
}

class SetupForm : Form
{
    [StructLayout(LayoutKind.Sequential)] struct Watch { public ushort Page, Usage; public int Flags; public IntPtr Window; }
    [DllImport("user32", SetLastError = true)] static extern bool RegisterRawInputDevices(Watch[] what, int count, int size);
    [DllImport("user32")] static extern int GetRawInputData(IntPtr input, uint what, byte[] data, ref int size, int header);

    readonly TableLayoutPanel table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Padding = new Padding(18, 14, 18, 14) };
    readonly ComboBox monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, sound = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, user = new ComboBox();
    readonly TextBox password = new TextBox { UseSystemPasswordChar = true }; readonly Label mouse = new Label(), keyboard = new Label(), said = new Label { AutoSize = true }, about = new Label { ForeColor = SystemColors.GrayText, AutoSize = true, Margin = new Padding(3, 0, 3, 8) };
    readonly Button findMouse = new Button { Text = Lang.T("Найти" )}, findKeyboard = new Button { Text = Lang.T("Найти" )}, go = new Button { Text = Lang.T(Setup.Installed ? "Обновить" : "Установить" )};
    readonly Dictionary<string, object> settings = Setup.Current; readonly SecurityIdentifier owner = Account.AtTheScreen();
    string mouseId, keyboardId; IntPtr clicked; Label wanted; int moved; bool done;

    static readonly Font Big = new Font("Segoe UI", 15), Usual = new Font("Segoe UI", 10);

    public SetupForm()
    {
        Text = "Second seat"; Font = Usual; AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);

        Wide(new Label { Text = Lang.T("Что получит второй человек?"), Font = Big, AutoSize = true, Margin = new Padding(3, 0, 3, 10) });
        Row("Монитор", monitor, null); Row("Звук", sound, null); Row("Мышь", mouse, findMouse); Row("Клавиатура", keyboard, findKeyboard); Row("Учётная запись", user, null); Row("Пароль", password, null);
        Wide(about); user.TextChanged += (s, e) => Explain();
        Wide(said); go.AutoSize = true; go.Padding = new Padding(14, 3, 14, 3); go.Anchor = AnchorStyles.Right; table.Controls.Add(go); table.SetColumnSpan(go, 3); Controls.Add(table);

        monitor.DropDown += (s, e) => Fill(monitor, Hardware.SpareMonitors(), null); sound.DropDown += (s, e) => Fill(sound, Hardware.Sounds(), null); monitor.SelectionChangeCommitted += (s, e) => Flash((Choice)monitor.SelectedItem);
        findMouse.Click += (s, e) => Find(mouse, "Теперь подвигайте мышь второго человека, а не ту, что у вас в руке."); findKeyboard.Click += (s, e) => Find(keyboard, "Теперь нажмите любую клавишу на клавиатуре второго человека.");
        go.Click += async (s, e) => { if (done) Close(); else await Install(); };

        Fill(monitor, Hardware.SpareMonitors(), Was("monitor")); Fill(sound, Hardware.Sounds(), Was("sound")); user.Items.AddRange(Account.Others(owner)); user.Text = Was("user") ?? ""; if (user.Text == "" && user.Items.Count == 1) user.SelectedIndex = 0; Explain();
        var devices = settings.ContainsKey("devices") ? ((System.Collections.IEnumerable)settings["devices"]).Cast<string>().ToList() : new List<string>();
        mouse.Text = Lang.T(keyboard.Text = Lang.T("нажмите «Найти»")); if (devices.Count > 0) { mouseId = devices[0]; keyboardId = devices[devices.Count - 1]; mouse.Text = mouseId; keyboard.Text = keyboardId; }
        if (monitor.Items.Count == 0) Say("Второй монитор не найден. Подключите и включите его.", true);
    }

    string Was(string key) { return settings.ContainsKey(key) ? settings[key] as string : null; }

    bool Remembered { get { return Setup.KnowsPassword && user.Text.Trim() == Was("user"); } }

    void Explain()
    {
        var name = user.Text.Trim(); var exists = user.Items.Cast<string>().Any(u => u.Equals(name, StringComparison.OrdinalIgnoreCase));
        about.Text = Lang.T(name == "" ? "Выберите локальную учётную запись или введите новое имя и пароль, она будет создана." : !exists ? "Учётной записи " + name + " ещё нет. Она будет создана с введённым паролем." : Remembered ? "Оставьте пароль пустым, чтобы не менять сохранённый." : "Введите пароль, с которым входит " + name + ".");
    }

    void Row(string name, Control what, Button button)
    {
        table.Controls.Add(new Label { Text = Lang.T(name), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 16, 6) }); what.Width = 400; what.Anchor = AnchorStyles.Left; what.Margin = new Padding(3, 5, 3, 5); table.Controls.Add(what);
        if (button == null) table.SetColumnSpan(what, 2); else { button.AutoSize = true; table.Controls.Add(button); var label = (Label)what; label.AutoEllipsis = true; label.TextAlign = ContentAlignment.MiddleLeft; }
    }

    void Wide(Label label) { label.MaximumSize = new Size(620, 0); table.Controls.Add(label); table.SetColumnSpan(label, 3); }

    void Fill(ComboBox box, List<Choice> choices, string chosen)
    {
        if (box.SelectedItem != null) chosen = ((Choice)box.SelectedItem).Value;
        var same = chosen == null ? null : choices.FirstOrDefault(c => chosen == "" ? c.Value == "" : ((c.Path ?? "") + c.Value).IndexOf(chosen, StringComparison.OrdinalIgnoreCase) >= 0);
        if (same == null && chosen != null) choices.Insert(0, same = new Choice { Name = chosen + " (off)", Value = chosen, Path = chosen });
        box.Items.Clear(); box.Items.AddRange(choices.ToArray()); box.SelectedItem = same ?? (choices.Count == 1 ? choices[0] : null);
    }

    void Say(string text, bool bad) { said.Text = Lang.T(text); said.ForeColor = bad ? Color.Firebrick : SystemColors.ControlText; }

    void Flash(Choice choice)
    {
        var screen = choice == null ? null : Hardware.ScreenOf(choice); if (screen == null) return;
        var sign = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = screen.Bounds, BackColor = Color.FromArgb(24, 60, 40), TopMost = true, ShowInTaskbar = false };
        sign.Controls.Add(new Label { Text = "Second seat", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 60) });
        var end = new System.Windows.Forms.Timer { Interval = 1500, Enabled = true }; end.Tick += (s, e) => { end.Dispose(); sign.Dispose(); }; sign.Show(this); Activate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e); const int EvenInBackground = 0x100; const ushort Mouse = 2, Keyboard = 6;
        RegisterRawInputDevices(new[] { Mouse, Keyboard }.Select(u => new Watch { Page = 1, Usage = u, Flags = EvenInBackground, Window = Handle }).ToArray(), 2, Marshal.SizeOf(typeof(Watch)));
    }

    void Find(Label what, string how) { wanted = what; moved = 0; if (what == mouse) mouseId = null; else keyboardId = null; what.Text = Lang.T("жду…"); Say(how, false); ActiveControl = null; }

    protected override void WndProc(ref Message m) { if (m.Msg == 0xff) Heard(m.LParam); base.WndProc(ref m); }

    // In the find mode the second keyboard must not press the buttons of this window.
    protected override bool ProcessCmdKey(ref Message m, Keys key) { return wanted == keyboard || base.ProcessCmdKey(ref m, key); }

    void Heard(IntPtr input)
    {
        const int Header = 24; var size = 256; var data = new byte[size]; if (GetRawInputData(input, 0x10000003, data, ref size, Header) <= Header) return;
        var isMouse = BitConverter.ToInt32(data, 0) == 0; var device = (IntPtr)BitConverter.ToInt64(data, 8); if (device == IntPtr.Zero) return;
        if (isMouse)
        {
            if ((BitConverter.ToUInt16(data, Header + 4) & 1) != 0 && wanted != mouse) clicked = device;
            if (wanted != mouse || device == clicked) return;
            moved += Math.Abs(BitConverter.ToInt32(data, Header + 12)) + Math.Abs(BitConverter.ToInt32(data, Header + 16)); if (moved < 40) return;
        }
        else if (wanted != keyboard) return;
        Found(device);
    }

    void Found(IntPtr device)
    {
        var what = wanted; wanted = null; var path = Hardware.InputPath(device); var id = Hardware.UsbId(path); var name = Hardware.ProductName(path); var count = id == null ? 0 : UsbDevice.Count(id); what.Text = Lang.T("нажмите «Найти»");
        if (id == null) Say((name == "" ? "This device" : name) + " is not connected through USB. Bluetooth does not work, a cable or a USB receiver does.", true);
        else if (count != 1) Say("Windows sees " + count + " devices of this model (" + id + ") and cannot tell them apart. The second seat needs a different model.", true);
        else if (id == Hardware.UsbId(Hardware.InputPath(clicked))) Say("This device shares a USB receiver with your own mouse, and the second seat takes the whole receiver.", true);
        else { what.Text = (name == "" ? "" : name + " ") + "(" + id + ")"; Say("", false); if (what == mouse) mouseId = id; else keyboardId = id; }
    }

    string Missing(Choice screen, Choice ear)
    {
        if (screen == null) return "Выберите монитор."; if (ear == null) return "Выберите, куда выводить звук."; if (mouseId == null) return "Найдите мышь."; if (keyboardId == null) return "Найдите клавиатуру.";
        if (user.Text.Trim() == "") return "Выберите учётную запись."; if (password.Text == "" && !Remembered) return "Введите пароль. Без пароля Windows такую учётную запись не пустит.";
        return ear.Value != "" && Hardware.Sounds().Count(s => s.Name.Contains(ear.Name)) > 1 ? "Two sound outputs are called " + ear.Name + ". Rename one in Settings > System > Sound." : null;
    }

    async Task Install()
    {
        var screen = monitor.SelectedItem as Choice; var ear = sound.SelectedItem as Choice; var missing = Missing(screen, ear); if (missing != null) { Say(missing, true); return; } if (settings.Remove("remote")) settings.Remove("user");
        if (Was("monitor") != screen.Value) { settings["size"] = screen.Size.Width + "x" + screen.Size.Height; settings["scale"] = screen.Scale; }
        settings["monitor"] = screen.Value; settings["sound"] = ear.Value; settings["user"] = user.Text.Trim(); settings["devices"] = new[] { mouseId, keyboardId }.Distinct().ToArray();
        await Go(password.Text);
    }

    async Task Go(string secret)
    {
        table.Enabled = false; Say("Устанавливаю…", false);
        try { await Task.Run(() => Setup.Install(settings, secret, (t, n) => BeginInvoke((Action)(() => { if (!done) Say(t, false); })))); done = true; go.Text = Lang.T("Закрыть"); Say("Готово. Значок с двумя мониторами возле часов (или под стрелкой ^) открывает и закрывает второе место.", false); }
        catch (Exception e) { Setup.Log("FAILED " + e); Say(e.Message, true); }
        table.Enabled = true;
    }
}
