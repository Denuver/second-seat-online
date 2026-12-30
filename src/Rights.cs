using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// The permissions of one file or folder. Everything goes through a handle that refuses links: the friend may own a folder we have to touch
// and could put a link to somebody else's folder in its place.
class Item : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct About { public uint Attributes; public long Created, Read, Written; public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow; }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string path, uint access, int share, IntPtr security, int how, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle file, out About about);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int size, int how);
    [DllImport("advapi32", SetLastError = true)] static extern bool GetKernelObjectSecurity(SafeFileHandle file, int what, byte[] sd, int size, out int need);
    [DllImport("advapi32", SetLastError = true)] static extern bool SetKernelObjectSecurity(SafeFileHandle file, uint what, byte[] sd);
    [DllImport("advapi32")] static extern int SetSecurityInfo(SafeFileHandle file, int kind, uint what, IntPtr owner, IntPtr group, byte[] dacl, IntPtr sacl);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern int GetNamedSecurityInfoW(string path, int kind, uint what, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr sd);
    [DllImport("advapi32")] static extern int GetSecurityDescriptorLength(IntPtr sd);
    [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("ntdll")] static extern int RtlAdjustPrivilege(int privilege, bool on, bool thread, out bool was);

    const uint ReadControl = 0x20000, WriteDac = 0x40000, Backup = 0x2000000, NoLinks = 0x200000, Folder = 0x10, Link = 0x400, Dacl = 4, KeepProtected = 0x80000000; const int ShareAll = 7, Existing = 3, NoSpace = 122;
    const FileSystemRights Change = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
    public const int Everything = (int)FileSystemRights.FullControl, Writing = (int)Change, Reading = (int)(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize), Using = (int)(FileSystemRights.Modify | FileSystemRights.Synchronize);

    readonly SafeFileHandle file; readonly string path; public readonly bool IsFolder; RawSecurityDescriptor now;

    // The service may look at everything on the disk. Without administrator rights this does nothing.
    public static void Master() { const int BackupRight = 17, RestoreRight = 18; bool was; RtlAdjustPrivilege(BackupRight, true, false, out was); RtlAdjustPrivilege(RestoreRight, true, false, out was); }

    public static string Long(string path) { return path.StartsWith(@"\\?\") ? path : @"\\?\" + path; }

    // exact: the path itself must be the real one, without a link in any of its folders
    public Item(string path, bool change, bool exact)
    {
        this.path = path; file = CreateFileW(Long(path), ReadControl | (change ? WriteDac : 0), ShareAll, IntPtr.Zero, Existing, Backup | NoLinks, IntPtr.Zero); if (file.IsInvalid) throw Fault();
        About a; if (!GetFileInformationByHandle(file, out a)) { var e = Fault(); file.Dispose(); throw e; } IsFolder = (a.Attributes & Folder) != 0;
        if ((a.Attributes & Link) != 0 && (IsFolder || exact)) { file.Dispose(); throw new IOException(path + ": это ссылка на другое место"); }
        if (exact && !Real().TrimEnd('\\').Equals(Path.GetFullPath(path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { var real = Real(); file.Dispose(); throw new IOException(path + ": путь ведёт через ссылку, на самом деле это " + real); }
    }

    // Would Windows let the current account do this? Asks without doing anything.
    public static bool Can(string path, int rights) { using (var h = CreateFileW(Long(path), (uint)rights, ShareAll, IntPtr.Zero, Existing, Backup, IntPtr.Zero)) return !h.IsInvalid; }

    Exception Fault() { var e = new Win32Exception(); return new IOException(path + ": " + e.Message, e); }
    string Real() { var b = new StringBuilder(4096); if (GetFinalPathNameByHandleW(file, b, b.Capacity, 0) == 0) throw Fault(); var s = b.ToString(); return s.StartsWith(@"\\?\") ? s.Substring(4) : s; }
    public static string RealPath(string path) { using (var i = new Item(path, false, false)) return i.Real(); }

    public RawSecurityDescriptor Now
    {
        get
        {
            if (now != null) return now; var b = new byte[2048]; int need; if (!GetKernelObjectSecurity(file, (int)Dacl, b, b.Length, out need)) { if (Marshal.GetLastWin32Error() != NoSpace) throw Fault(); b = new byte[need]; if (!GetKernelObjectSecurity(file, (int)Dacl, b, b.Length, out need)) throw Fault(); }
            return now = new RawSecurityDescriptor(b, 0);
        }
    }

    // On folders made long ago nothing says which entries came from the folder above. This call works it out; without it they would turn into entries of the folder's own.
    RawAcl Marked()
    {
        IntPtr sd; if (GetNamedSecurityInfoW(path, 1, Dacl, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out sd) != 0) return Now.DiscretionaryAcl;
        try { var b = new byte[GetSecurityDescriptorLength(sd)]; Marshal.Copy(sd, b, 0, b.Length); var marked = new RawSecurityDescriptor(b, 0).DiscretionaryAcl; return Same(marked, Now.DiscretionaryAcl) ? marked : Now.DiscretionaryAcl; } finally { LocalFree(sd); }
    }

    // The name was read a second time, so make sure it is still about the same thing.
    static bool Same(RawAcl a, RawAcl b)
    {
        if (a == null || b == null || a.Count != b.Count) return false; Func<GenericAce, string> plain = e => { var c = e as CommonAce; return c == null ? e.AceType + "" + e.BinaryLength : c.AceType + " " + c.AccessMask + " " + c.SecurityIdentifier + " " + (c.AceFlags & ~AceFlags.Inherited); };
        return a.Cast<GenericAce>().Select(plain).SequenceEqual(b.Cast<GenericAce>().Select(plain));
    }

    public bool Alone { get { return (Now.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0; } }

    static IEnumerable<CommonAce> Entries(RawAcl acl) { return acl == null ? new CommonAce[0] : acl.Cast<GenericAce>().OfType<CommonAce>(); }

    // Do these entries let any of the given groups in? Conditional entries of store apps do not count.
    public static bool Opens(RawSecurityDescriptor sd, ICollection<string> groups, int rights)
    {
        if (sd.DiscretionaryAcl == null) return true; const int GenericAll = 0x10000000, GenericWrite = 0x40000000, GenericRead = unchecked((int)0x80000000), GenericRun = 0x20000000;
        return Entries(sd.DiscretionaryAcl).Any(e =>
        {
            if (e.AceQualifier != AceQualifier.AccessAllowed || e.IsCallback || !groups.Contains(e.SecurityIdentifier.Value)) return false; int m = e.AccessMask;
            if ((m & GenericAll) != 0) m |= Everything; if ((m & GenericWrite) != 0) m |= (int)FileSystemRights.Write; if ((m & (GenericRead | GenericRun)) != 0) m |= (int)FileSystemRights.ReadAndExecute; return (m & rights) != 0;
        });
    }

    // What somebody in these groups may really do, reckoned the way Windows does it: entry by entry from the top, and the first word on a right counts.
    // An own "everybody may" of a folder stands above a "this one may not" that comes from the disk, so looking for the refusal alone is not enough.
    public static int Granted(RawSecurityDescriptor sd, ICollection<string> groups)
    {
        if (sd.DiscretionaryAcl == null) return Everything; int yes = 0, no = 0; const int GenericAll = 0x10000000, GenericWrite = 0x40000000, GenericRead = unchecked((int)0x80000000), GenericRun = 0x20000000;
        foreach (var e in Entries(sd.DiscretionaryAcl))
        {
            if ((e.AceFlags & AceFlags.InheritOnly) != 0 || e.IsCallback || !groups.Contains(e.SecurityIdentifier.Value)) continue; int m = e.AccessMask;
            if ((m & GenericAll) != 0) m |= Everything; if ((m & GenericWrite) != 0) m |= (int)FileSystemRights.Write; if ((m & GenericRead) != 0) m |= (int)FileSystemRights.Read; if ((m & GenericRun) != 0) m |= (int)FileSystemRights.ExecuteFile;
            if (e.AceQualifier == AceQualifier.AccessAllowed) yes |= m & ~no; else if (e.AceQualifier == AceQualifier.AccessDenied) no |= m & ~yes;
        }
        return yes & Everything;
    }

    public static bool Own(CommonAce e, SecurityIdentifier who) { return (e.AceFlags & AceFlags.Inherited) == 0 && e.SecurityIdentifier.Equals(who); }

    // Replaces our own entries for this account with the wanted ones and leaves all the others alone. false: it was so already.
    // below: things inside inherit it, and Windows passes it on to them
    public bool Set(SecurityIdentifier who, int deny, int allow, bool below)
    {
        var old = Now.DiscretionaryAcl; var pass = IsFolder && below ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None; var wanted = new List<CommonAce>();
        if (deny != 0) wanted.Add(new CommonAce(pass, AceQualifier.AccessDenied, deny, who, false, null)); if (allow != 0) wanted.Add(new CommonAce(pass, AceQualifier.AccessAllowed, allow, who, false, null));
        var ours = Entries(old).Where(e => Own(e, who)).ToList(); if (ours.Count == wanted.Count && ours.Zip(wanted, (a, b) => a.AceQualifier == b.AceQualifier && a.AccessMask == b.AccessMask && a.AceFlags == b.AceFlags).All(x => x)) return false;

        if (IsFolder && !Alone && old != null) old = Marked();
        var fresh = new RawAcl(old == null ? GenericAcl.AclRevision : old.Revision, 8); foreach (var w in wanted) fresh.InsertAce(fresh.Count, w);
        if (old == null) fresh.InsertAce(fresh.Count, new CommonAce(IsFolder ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None, AceQualifier.AccessAllowed, Everything, new SecurityIdentifier(WellKnownSidType.WorldSid, null), false, null)); // no list at all meant "everybody"
        else foreach (GenericAce e in old) { var c = e as CommonAce; if (c == null || !Own(c, who)) fresh.InsertAce(fresh.Count, e); }
        if (IsFolder && below || IsFolder && ours.Any(e => (e.AceFlags & AceFlags.InheritanceFlags) != 0))
        {
            var list = new byte[fresh.BinaryLength]; fresh.GetBinaryForm(list, 0); var bad = SetSecurityInfo(file, 1, Dacl | (Alone ? KeepProtected : 0), IntPtr.Zero, IntPtr.Zero, list, IntPtr.Zero); if (bad != 0) throw new IOException(path + ": " + new Win32Exception(bad).Message);
        }
        else
        {
            var sd = new RawSecurityDescriptor(Now.ControlFlags | ControlFlags.DiscretionaryAclPresent, null, null, null, fresh); var all = new byte[sd.BinaryLength]; sd.GetBinaryForm(all, 0); if (!SetKernelObjectSecurity(file, Dacl | (Alone ? KeepProtected : 0), all)) throw Fault();
        }
        now = null; return true;
    }

    public void Dispose() { file.Dispose(); }
}

// Goes through a whole disk with several threads and never steps through a link.
static class Walk
{
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)] struct Found { public uint Attributes; public long Created, Read, Written; public uint SizeHigh, SizeLow, a, b; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Short; }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileExW(string path, int level, out Found f, int how, IntPtr filter, int flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileW(IntPtr find, out Found f);
    [DllImport("kernel32")] static extern bool FindClose(IntPtr find);
    // Set when the owner has changed their mind: a walk over a big disk takes a while.
    public static volatile bool Stop;
    const uint Folder = 0x10, Link = 0x400; static readonly IntPtr Nothing = new IntPtr(-1);

    public class Thing { public string Path; public long Size, Written; public bool Folder, Link; }

    // What lies directly in a folder, links included.
    public static List<Thing> Here(string folder)
    {
        var all = new List<Thing>(); Found f; var find = FindFirstFileExW(Item.Long(folder).TrimEnd('\\') + @"\*", 1, out f, 0, IntPtr.Zero, 2); if (find == Nothing) throw new IOException(folder + ": " + new Win32Exception().Message);
        try { do if (f.Name != "." && f.Name != "..") all.Add(new Thing { Path = f.Name, Size = ((long)f.SizeHigh << 32) | f.SizeLow, Written = f.Written, Folder = (f.Attributes & Folder) != 0, Link = (f.Attributes & Link) != 0 }); while (FindNextFileW(find, out f)); } finally { FindClose(find); } return all;
    }

    // Everything below a folder, named from there on, folders before what is in them. Links are left out.
    public static List<Thing> All(string root)
    {
        var all = new List<Thing>(); Action<string> into = null; into = below => { foreach (var t in Here(below == "" ? root : System.IO.Path.Combine(root, below)).Where(t => !t.Link)) { t.Path = System.IO.Path.Combine(below, t.Path); all.Add(t); if (t.Folder) into(t.Path); } }; into(""); return all;
    }

    // visit(path, is a folder) says whether to go into this folder. count: how many were seen so far
    public static void Through(string root, bool files, Func<string, bool, bool> visit, Action<int> count)
    {
        int pending = 1, seen = 0; Exception broken = null;
        using (var queue = new BlockingCollection<string>(new ConcurrentStack<string>()))
        {
            queue.Add(Item.Long(root).TrimEnd('\\')); var threads = Enumerable.Range(0, Math.Max(2, Math.Min(8, Environment.ProcessorCount))).Select(_ => new Thread(() =>
            {
                foreach (var folder in queue.GetConsumingEnumerable())
                {
                    try
                    {
                        Found f; var find = FindFirstFileExW(folder + @"\*", 1, out f, 0, IntPtr.Zero, 2);
                        if (find != Nothing) try
                            {
                                do
                                {
                                    if (f.Name == "." || f.Name == ".." || broken != null || Stop) continue; bool inner = (f.Attributes & Folder) != 0; if (!inner && !files) continue; if (inner && (f.Attributes & Link) != 0) continue;
                                    var path = folder + "\\" + f.Name; var n = Interlocked.Increment(ref seen); if (n % 20000 == 0) count(n); if (visit(path.Substring(4), inner) && inner) { Interlocked.Increment(ref pending); queue.Add(path); }
                                } while (FindNextFileW(find, out f));
                            }
                            finally { FindClose(find); }
                    }
                    catch (Exception e) { Interlocked.CompareExchange(ref broken, e, null); }
                    if (Interlocked.Decrement(ref pending) == 0) queue.CompleteAdding();
                }
            }) { IsBackground = true }).ToList();
            threads.ForEach(t => t.Start()); threads.ForEach(t => t.Join());
        }
        if (Stop) throw new OperationCanceledException(); if (broken != null) throw new IOException(broken.Message, broken);
    }
}
