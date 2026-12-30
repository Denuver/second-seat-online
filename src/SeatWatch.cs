using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

// Watches the friend's session: ends programs that were not given to them and keeps their games from slowing the owner down.
class Watch : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Basic { public long ProcessTime, JobTime; public uint Flags; public UIntPtr Least, Most; public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] struct Extended { public Basic Basic; public ulong a, b, c, d, e, f; public UIntPtr g, h, i, j; }
    [StructLayout(LayoutKind.Sequential)] struct Spent { public long User, Kernel, PeriodUser, PeriodKernel; public uint Faults, Total, Active, Ended; }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObjectW(IntPtr security, string name);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int what, ref Extended limits, int size);
    [DllImport("kernel32", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int what, out Spent spent, int size, IntPtr got);
    [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", SetLastError = true)] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool inside);
    [DllImport("kernel32")] static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32", SetLastError = true)] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("ntdll")] static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll")] static extern int NtResumeProcess(IntPtr process);
    [DllImport("gdi32")] static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    // Programs of Windows that open a way around the list of games.
    static readonly HashSet<string> Doors = new HashSet<string>(("cmd powershell powershell_ise pwsh wt openconsole explorer regedit reg regedt32 mmc taskmgr control wscript cscript mshta msconfig notepad write bash wsl wslhost ftp curl tar ssh scp sftp certutil bitsadmin schtasks at runas msiexec " +
        "installutil msbuild csc vbc regsvcs regasm wmic forfiles hh mstsc iexplore msra psr odbcad32 perfmon resmon eventvwr dxdiag robocopy xcopy net net1 netsh sc cmstp presentationhost systemsettings").Split(' '), StringComparer.OrdinalIgnoreCase);
    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), Files64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Files32 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    static readonly string[] Writable = { "Temp", "Tasks", "Tracing", "debug", @"System32\spool", @"System32\Tasks", @"SysWOW64\Tasks", @"System32\Microsoft\Crypto", @"Registration\CRMLog" };
    static readonly string[] Helpers = { Path.Combine(Files32, @"Common Files\Steam"), Path.Combine(Files32, "EasyAntiCheat"), Path.Combine(Files32, "EasyAntiCheat_EOS"), Path.Combine(Files32, @"Common Files\BattlEye"), Path.Combine(Files32, @"Microsoft\EdgeWebView"), Path.Combine(Files64, "NVIDIA Corporation") };

    public static bool IsHelper(string folder) { return Helpers.Any(h => Fence.Inside(folder, h) || Fence.Inside(h, folder)); }

    // A list for people, not a wall against an attacker: what really keeps the friend out are the rights of their account and the closed disks.
    public static bool Allowed(string path, IEnumerable<string> games)
    {
        if (games.Any(g => Fence.Inside(path, g)) || Fence.Inside(path, Fence.Clean(Files.Bin)) || Helpers.Any(h => Fence.Inside(path, h))) return true;
        return Fence.Inside(path, Win) && !Writable.Any(w => Fence.Inside(path, Path.Combine(Win, w))) && !Doors.Contains(Path.GetFileNameWithoutExtension(path));
    }

    // Windows and antiviruses start helpers of their own in every session. What did not come from the friend's screen and lies where only an administrator can put it is left alone.
    static readonly string[] Installed = { Files64, Files32, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender") };
    public static bool Allowed(string path, IEnumerable<string> games, bool fromFriend) { return Allowed(path, games) || !fromFriend && Installed.Any(i => Fence.Inside(path, i)); }

    // The last threads of the processor: the owner's programs and Windows itself mostly start from the first ones.
    public static ulong Threads(int percent, int all) { int n = Math.Max(Math.Min(2, all), all * Math.Max(1, Math.Min(100, percent)) / 100); if (n % 2 == 1 && n < all) n++; return (n >= 64 ? ulong.MaxValue : (1UL << n) - 1) << (all - n); }

    // Programs that ran out of a lent folder: a Steam brings games nobody has named beforehand.
    public readonly HashSet<string> Met = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly uint session; readonly IntPtr job; readonly Action<string> note; readonly Thread work; readonly HashSet<int> calmed = new HashSet<int>();
    volatile RemoteConfig c; volatile bool over, paused; long before; readonly Stopwatch clock = Stopwatch.StartNew();
    public volatile string Playing = ""; public volatile int Cpu, Memory; public bool Paused { get { return paused; } }

    // alone: only holds and pauses what it is told to, ends nothing. For the tests.
    public Watch(uint session, RemoteConfig c, Action<string> note, bool alone = false)
    {
        this.session = session; this.note = note; job = CreateJobObjectW(IntPtr.Zero, null); if (job == IntPtr.Zero) throw new Win32Exception(); Limit(c);
        over = alone; work = new Thread(() => { while (!over) { try { Look(); } catch (Exception e) { this.note("watch: " + e.Message); } Thread.Sleep(400); } }) { IsBackground = true }; work.Start();
    }

    public void Limit(RemoteConfig fresh)
    {
        const uint Affinity = 0x10, Priority = 0x20, BelowNormal = 0x4000; const int ExtendedLimits = 9;
        var limits = new Extended { Basic = new Basic { Flags = Affinity | Priority, Priority = BelowNormal, Affinity = new UIntPtr(Threads(fresh.cpu, Environment.ProcessorCount)) } };
        if (!SetInformationJobObject(job, ExtendedLimits, ref limits, Marshal.SizeOf(typeof(Extended)))) throw new Win32Exception(); c = fresh; lock (calmed) calmed.Clear();
    }

    // Everything the friend starts comes from the screen with the games, so it inherits the limits.
    public void Hold(IntPtr process) { if (!AssignProcessToJobObject(job, process)) throw new Win32Exception(); }

    static string PathOf(IntPtr process) { var b = new StringBuilder(1024); int n = b.Capacity; return QueryFullProcessImageNameW(process, 0, b, ref n) ? b.ToString() : null; }

    // Numbers of processes are given out again. Everything is asked and done through one handle: while it is open, the number cannot pass to another program.
    int Each(uint access, Action<IntPtr, int, string, long> work)
    {
        const uint Ask = 0x1000; int seen = 0;
        foreach (var p in Process.GetProcesses())
        {
            int pid = p.Id; long memory; try { memory = p.WorkingSet64; } catch (InvalidOperationException) { memory = 0; } finally { p.Dispose(); }
            uint where; if (!ProcessIdToSessionId(pid, out where) || where != session) continue; var h = OpenProcess(Ask | access, false, pid); if (h == IntPtr.Zero) h = OpenProcess(Ask, false, pid); if (h == IntPtr.Zero) continue;
            try { if (!ProcessIdToSessionId(pid, out where) || where != session) continue; var path = PathOf(h); if (path == null) continue; seen++; work(h, pid, path, memory); } finally { CloseHandle(h); }
        }
        return seen;
    }

    void Look()
    {
        const uint Terminate = 1, SetInformation = 0x200, Query = 0x400; const int GpuBelowNormal = 1, GpuNormal = 2; long memory = 0; var games = c.Games; var roots = games.Select(g => g.Root).ToList(); string playing = ""; var here = new HashSet<int>();
        Each(Terminate | SetInformation | Query, (h, pid, path, size) =>
        {
            bool his; if (!IsProcessInJob(h, job, out his)) his = false; here.Add(pid); if (!Allowed(path, roots, his)) { Tell(path); TerminateProcess(h, 1); return; }
            var g = games.FirstOrDefault(x => Fence.Inside(path, x.Root)); if (g == null) return; lock (Met) if (Met.Count < 500) Met.Add(path); playing = g.name; memory += size;
            lock (calmed) if (calmed.Add(pid)) D3DKMTSetProcessSchedulingPriorityClass(h, c.gpu ? GpuBelowNormal : GpuNormal);
        });
        lock (calmed) calmed.IntersectWith(here);
        Playing = playing; Memory = (int)(memory >> 20); if (playing == "") paused = false;
        Spent spent; if (clock.ElapsedMilliseconds < 1500 || !QueryInformationJobObject(job, 1, out spent, Marshal.SizeOf(typeof(Spent)), IntPtr.Zero)) return;
        var total = spent.User + spent.Kernel; Cpu = (int)Math.Min(100, (total - before) / (clock.ElapsedMilliseconds * 100.0 * Environment.ProcessorCount)); before = total; clock.Restart();
    }

    // A program started in a loop must not flood the log.
    void Tell(string path) { int n; ended.TryGetValue(path, out n); if (ended.Count > 200) ended.Clear(); ended[path] = n + 1; if (n < 3 || n % 1000 == 0) note("not given to the friend, ended: " + path + (n < 3 ? "" : ", " + n + " times")); }
    readonly Dictionary<string, int> ended = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    void Games(uint access, Action<IntPtr> work) { var roots = c.Games.Select(g => g.Root).ToList(); Each(access, (h, pid, path, size) => { if (roots.Any(r => Fence.Inside(path, r))) work(h); }); }

    public void Pause(bool on) { const uint SuspendResume = 0x800; if (on == paused) return; paused = on; Games(SuspendResume, h => { if (on) NtSuspendProcess(h); else NtResumeProcess(h); }); note(on ? "paused" : "resumed"); }
    // One program of the friend's, wherever it was started from the lent folders.
    public void Quit(string name) { var roots = c.Games.Select(g => g.Root).ToList(); Each(1, (h, pid, path, size) => { if (Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase) && roots.Any(r => Fence.Inside(path, r))) TerminateProcess(h, 1); }); }

    public void Stop() { Games(1, h => TerminateProcess(h, 1)); paused = false; note("games stopped"); }
    // A paused game cannot close itself and would hold up the sign-out.
    public void Dispose() { over = true; if (work.IsAlive) work.Join(3000); if (paused) Pause(false); CloseHandle(job); }
}

// Runs seatmoat.exe, which closes the owner's programs on 127.0.0.1 to the friend. A process of its own: if it falls, nothing else does, and Windows takes its filters away.
class Moat : IDisposable
{
    readonly SecurityIdentifier who; readonly uint session; Process p; DateTime next; int falls; string reach = ""; public volatile string Trouble = "";
    public Moat(SecurityIdentifier who, uint session) { this.who = who; this.session = session; Try(); }

    void Try() { try { Start(); } catch (Win32Exception e) { p = null; Trouble = "Не удалось закрыть от друга внутренние порты ваших программ: " + e.Message; Files.Note(Trouble); } }

    void Start()
    {
        p = Process.Start(new ProcessStartInfo(Files.Bin + "seatmoat.exe", "guard " + who.Value + " " + session + " " + Process.GetCurrentProcess().Id) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true });
        var first = p.StandardOutput.ReadLineAsync(); var said = first.Wait(10000) ? first.Result : "no answer"; if (said == null) said = "ended"; Files.Note("inner ports: " + said);
        Trouble = said.StartsWith("ready") ? "" : "Не удалось закрыть от друга внутренние порты ваших программ (" + said + "). Пока он играет, закройте Steam, Discord и инструменты разработчика."; if (Trouble != "") End(); else Tell();
    }

    // The owner's programs in these folders are the games both play together, the friend may connect to them.
    public void Reach(uint owner, IEnumerable<string> folders) { reach = "games|" + owner + string.Concat(folders.Select(f => "|" + f)); Files.Note("the friend may join the owner in: " + (folders.Any() ? string.Join(", ", folders) : "nothing")); Tell(); }
    void Tell() { if (p == null || reach == "") return; try { var b = Encoding.UTF8.GetBytes(reach + "\n"); p.StandardInput.BaseStream.Write(b, 0, b.Length); p.StandardInput.BaseStream.Flush(); } catch (IOException) { } catch (InvalidOperationException) { } }

    void End() { if (p == null) return; try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { } }
    public void Check() { if (p != null && !p.HasExited || falls >= 5 || DateTime.UtcNow < next) return; falls++; next = DateTime.UtcNow.AddSeconds(5); Try(); }
    public void Dispose() { End(); if (p != null) p.Dispose(); }
}
