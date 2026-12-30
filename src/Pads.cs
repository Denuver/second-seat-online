using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

// The friend's gamepad. The driver ViGEmBus makes a virtual one, and Windows shows a gamepad to every session, the owner's game included.
// So each virtual gamepad is handed over to the friend's account alone, and then it is tried whether the owner really cannot open it.
class Pads
{
    [StructLayout(LayoutKind.Sequential)] struct Node { public int Size; public Guid Class; public uint Inst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct Face { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, string enumerator, IntPtr parent, int flags);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr node, ref Guid cls, int index, ref Face face);
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref Face face, IntPtr detail, int size, out int needed, ref Node node);
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref Node node, int property, IntPtr type, byte[] value, int size, out int needed);
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref Node node, int property, string value, int size);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32")] static extern int CM_Get_Parent(out uint parent, uint node, int flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint node, StringBuilder id, int size, int flags);

    static readonly Guid Xbox = new Guid("EC87F1E3-C13B-4100-B5F7-8B84D54260CB"); const string Bus = "ViGEmBus"; const int Security = 0x18, SecurityText = 0x18, ReadWrite = unchecked((int)0xC0000000);
    public static bool Driver { get { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Bus)) return k != null; } }

    public class Pad { public string Path, Id; public bool Handed; }
    readonly SecurityIdentifier friend; readonly uint owner; readonly Action<string> note; readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase); DateTime next; public string Trouble = "";
    public Pads(SecurityIdentifier friend, uint owner, Action<string> note) { this.friend = friend; this.owner = owner; this.note = note; }

    static string Service(string id) { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id)) return k == null ? "" : k.GetValue("Service") as string ?? ""; }
    static string IdOf(uint node) { var b = new StringBuilder(400); return CM_Get_Device_IDW(node, b, b.Capacity, 0) == 0 ? b.ToString() : ""; }

    // Only gamepads that hang on the virtual bus. The owner's real ones are never touched.
    static void Each(Action<IntPtr, Node, string, string> work)
    {
        var cls = Xbox; const int PresentFaces = 0x12; var set = SetupDiGetClassDevsW(ref cls, null, IntPtr.Zero, PresentFaces); if (set == new IntPtr(-1)) return; var b = Marshal.AllocHGlobal(2048);
        try { var f = new Face { Size = Marshal.SizeOf(typeof(Face)) }; for (int i = 0, n; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cls, i, ref f); i++) { var node = new Node { Size = Marshal.SizeOf(typeof(Node)) }; Marshal.WriteInt32(b, 8); if (!SetupDiGetDeviceInterfaceDetailW(set, ref f, b, 2048, out n, ref node)) continue; uint up; if (CM_Get_Parent(out up, node.Inst, 0) != 0 || !Service(IdOf(up)).Equals(Bus, StringComparison.OrdinalIgnoreCase)) continue; work(set, node, Marshal.PtrToStringUni(b + 4), IdOf(node.Inst)); } }
        finally { Marshal.FreeHGlobal(b); SetupDiDestroyDeviceInfoList(set); }
    }

    public static string Rule(SecurityIdentifier friend) { return "D:P(A;;GA;;;SY)(A;;GA;;;" + friend.Value + ")"; }

    public void Check()
    {
        if (DateTime.UtcNow < next) return; next = DateTime.UtcNow.AddSeconds(2); var fresh = new List<string>();
        try
        {
            Each((set, node, path, id) => { if (!done.Add(path)) return; var b = new byte[2048]; int n; var rule = Rule(friend); var now = SetupDiGetDeviceRegistryPropertyW(set, ref node, SecurityText, IntPtr.Zero, b, b.Length, out n) ? Encoding.Unicode.GetString(b, 0, n).Split('\0')[0] : ""; if (now.Contains(friend.Value)) return; if (!SetupDiSetDeviceRegistryPropertyW(set, ref node, Security, rule, (rule.Length + 1) * 2)) { note("gamepad " + id + ": " + new System.ComponentModel.Win32Exception().Message); return; } fresh.Add(id); });
            // The device takes its new rights when it starts, so it is started again once. Windows remembers them for the next time.
            foreach (var id in fresh) using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), "/restart-device \"" + id + "\"") { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(15000); note("gamepad handed to the friend: " + id); }
            if (fresh.Count > 0) { next = DateTime.UtcNow.AddSeconds(3); return; }
            var paths = new List<string>(); Each((set, node, path, id) => paths.Add(path)); var seen = paths.Count > 0 && Session.As(owner, () => paths.Any(p => Item.Can(p, ReadWrite))); var trouble = seen ? "Геймпад друга виден и вашим играм. Если он мешает, выключите его в настройках." : ""; if (trouble != Trouble) note(seen ? "the owner can open the friend's gamepad" : "the owner cannot open the friend's gamepad"); Trouble = trouble;
        }
        catch (Exception e) { if (!(e is IOException || e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is UnauthorizedAccessException)) throw; note("gamepad: " + e.Message); next = DateTime.UtcNow.AddSeconds(30); }
    }
}
