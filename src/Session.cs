using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

class Child
{
    [DllImport("kernel32", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint wait);
    [DllImport("kernel32", SetLastError = true)] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    readonly IntPtr handle; public readonly uint Pid;
    public Child(IntPtr handle, uint pid) { this.handle = handle; Pid = pid; }
    ~Child() { CloseHandle(handle); }

    public IntPtr Handle { get { return handle; } }
    public int Code { get { int code; GetExitCodeProcess(handle, out code); return code; } }
    public bool Alive { get { return WaitForSingleObject(handle, 0) != 0; } }
    public void Kill() { TerminateProcess(handle, 1); WaitForSingleObject(handle, 3000); }
}

static class Session
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Startup { public int Size; public string Reserved, Desktop, Title; public int X, Y, W, H, CharsX, CharsY, Fill, Flags; public short Show, More; public IntPtr Extra, In, Out, Err; }
    [StructLayout(LayoutKind.Sequential)] struct Started { public IntPtr Process, Thread; public uint Pid, Tid; }

    [DllImport("wtsapi32", SetLastError = true)] static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("wtsapi32", SetLastError = true)] static extern bool WTSLogoffSession(IntPtr server, uint session, bool wait);
    [DllImport("wtsapi32", SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, uint session, int what, out IntPtr answer, out int size);
    [DllImport("wtsapi32")] static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32", SetLastError = true)] static extern bool WTSEnableChildSessions(bool enable);
    [DllImport("netapi32", CharSet = CharSet.Unicode)] static extern int NetLocalGroupAddMembers(string server, string group, int level, ref IntPtr sid, int count);
    [DllImport("netapi32", CharSet = CharSet.Unicode)] static extern int NetUserGetLocalGroups(string server, string user, int level, int flags, out IntPtr groups, int size, out int read, out int total);
    [DllImport("netapi32")] static extern int NetApiBufferFree(IntPtr memory);
    [DllImport("wtsapi32", SetLastError = true)] static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("userenv", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr block, IntPtr token, bool inherit);
    [DllImport("userenv")] static extern bool DestroyEnvironmentBlock(IntPtr block);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessAsUserW(IntPtr token, string exe, StringBuilder line, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref Startup how, out Started started);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    static void Check(bool ok, string what) { if (!ok) { var e = new Win32Exception(); throw new Exception(what + ": " + e.Message); } }

    public static bool ChildrenAllowed
    {
        get { bool on; Check(WTSIsChildSessionsEnabled(out on), "WTSIsChildSessionsEnabled"); return on; }
        set { Check(WTSEnableChildSessions(value), "WTSEnableChildSessions"); }
    }

    public static SecurityIdentifier User(uint session)
    {
        IntPtr token; if (!WTSQueryUserToken(session, out token)) return null;
        try { using (var who = new WindowsIdentity(token)) return who.User; } finally { CloseHandle(token); }
    }

    // Does something on the disk with the rights of the person in that session instead of ours.
    public static T As<T>(uint session, Func<T> work)
    {
        IntPtr token; Check(WTSQueryUserToken(session, out token), "WTSQueryUserToken " + session);
        try { using (var who = new WindowsIdentity(token)) using (who.Impersonate()) return work(); } finally { CloseHandle(token); }
    }

    public static bool Disconnected(uint session)
    {
        const int State = 8, Off = 4; IntPtr answer; int size; if (!WTSQuerySessionInformationW(IntPtr.Zero, session, State, out answer, out size)) return false;
        try { return Marshal.ReadInt32(answer) == Off; } finally { WTSFreeMemory(answer); }
    }

    // Signing in works without this group, but unlocking the seat after a dropped connection does not.
    public static void AllowUnlock(SecurityIdentifier who)
    {
        const int AlreadyThere = 1378; var group = ((NTAccount)new SecurityIdentifier(WellKnownSidType.BuiltinRemoteDesktopUsersSid, null).Translate(typeof(NTAccount))).Value.Split('\\')[1];
        var raw = new byte[who.BinaryLength]; who.GetBinaryForm(raw, 0); var sid = Marshal.AllocHGlobal(raw.Length); Marshal.Copy(raw, 0, sid, raw.Length);
        var answer = NetLocalGroupAddMembers(null, group, 0, ref sid, 1); Marshal.FreeHGlobal(sid);
        if (answer != AlreadyThere) Files.Note(who + " added to " + group + ": " + answer);
    }

    public static bool Locked(uint session)
    {
        const int Extended = 25, Flags = 16, Lock = 0; IntPtr answer; int size; if (!WTSQuerySessionInformationW(IntPtr.Zero, session, Extended, out answer, out size)) return false;
        try { return Marshal.ReadInt32(answer, Flags) == Lock; } finally { WTSFreeMemory(answer); }
    }

    public static bool IsAdministrator(string user)
    {
        const int Indirect = 1; IntPtr groups; int read, total; var e = NetUserGetLocalGroups(null, user, 0, Indirect, out groups, -1, out read, out total); if (e != 0) throw new Win32Exception(e);
        var admins = ((NTAccount)new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Translate(typeof(NTAccount))).Value.Split('\\')[1];
        try { for (int i = 0; i < read; i++) if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(groups, i * IntPtr.Size)).Equals(admins, StringComparison.OrdinalIgnoreCase)) return true; return false; } finally { NetApiBufferFree(groups); }
    }

    public static void LogOff(uint session) { WTSLogoffSession(IntPtr.Zero, session, false); }

    public static Child Start(uint session, string exe, string arguments, bool hidden = false)
    {
        IntPtr token, environment = IntPtr.Zero; Check(WTSQueryUserToken(session, out token), "WTSQueryUserToken " + session);
        try
        {
            Check(CreateEnvironmentBlock(out environment, token, false), "CreateEnvironmentBlock");
            const uint UnicodeEnvironment = 0x400, NoWindow = 0x8000000; Started started; var how = new Startup { Size = Marshal.SizeOf(typeof(Startup)), Desktop = @"winsta0\default" };
            Check(CreateProcessAsUserW(token, exe, new StringBuilder("\"" + exe + "\" " + arguments), IntPtr.Zero, IntPtr.Zero, false, UnicodeEnvironment | (hidden ? NoWindow : 0), environment, Path.GetDirectoryName(exe), ref how, out started), "CreateProcessAsUser " + exe);
            CloseHandle(started.Thread); return new Child(started.Process, started.Pid);
        }
        finally { if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment); CloseHandle(token); }
    }
}
