using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

// A limit on the frames of one game in the settings of the NVIDIA driver. own: we have made the whole profile. was: what stood there before, null for nothing.
class Limit { public string exe, profile; public bool own; public uint? was; }

// Talks to nvapi64.dll, always in a process of its own: a slip in somebody else's library must not take the service down.
class Nvidia : IDisposable
{
    [DllImport("nvapi64", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int None();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Make(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int One(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Two(IntPtr session, IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Find(IntPtr session, byte[] name, out IntPtr profile, byte[] application);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FindName(IntPtr session, byte[] name, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Create(IntPtr session, byte[] info, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int With(IntPtr session, IntPtr profile, byte[] data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Get(IntPtr session, IntPtr profile, uint id, byte[] setting, IntPtr spare);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Drop(IntPtr session, IntPtr profile, uint id);

    // Sizes and places from NVIDIA's nvapi.h: names are 2048 characters of 16 bits, everything is packed by 4.
    const int Name = 4096, ProfileSize = 4 + Name + 16, ApplicationSize = 4 + 4 + 4 * Name + 4 + Name, SettingSize = 4 + Name + 20 + 2 * 4100, SettingId = 4 + Name, SettingType = SettingId + 4, SettingPlace = SettingId + 8, SettingNow = SettingId + 20 + 4100, ProfileOwn = 4 + Name + 4;
    const uint FrameLimit = 0x10835002; const int NotFound = -166, NoSetting = -160, NoProfile = -163; readonly IntPtr session;

    static T Call<T>(uint id) where T : class { var at = Query(id); if (at == IntPtr.Zero) throw new IOException("the driver does not know " + id.ToString("x8")); return (T)(object)Marshal.GetDelegateForFunctionPointer(at, typeof(T)); }
    static int Check(int status, string what) { if (status != 0) throw new IOException(what + ": nvapi " + status); return status; }
    static byte[] Text(string s) { var b = new byte[Name]; if (s.Length > 2047) throw new ArgumentException("name"); Encoding.Unicode.GetBytes(s, 0, s.Length, b, 0); return b; }
    static byte[] Block(int size, int version) { var b = new byte[size]; BitConverter.GetBytes((uint)(size | version << 16)).CopyTo(b, 0); return b; }
    static string Read(byte[] b, int at) { return Encoding.Unicode.GetString(b, at, Name).Split('\0')[0]; }

    public Nvidia() { Check(Call<None>(0x0150e828)(), "start"); Check(Call<Make>(0x0694d52e)(out session), "session"); Check(Call<One>(0x375dbd6b)(session), "load"); }
    public void Save() { Check(Call<One>(0xfcbc7e14)(session), "save"); }
    public void Dispose() { Call<One>(0xdad9cff8)(session); Call<None>(0xd22bdd7e)(); }

    // The driver keeps its paths like this.
    static string Path1(string exe) { return exe.Replace('\\', '/').ToLowerInvariant(); }
    static string Ours(string exe) { return "Second seat: " + System.IO.Path.GetFileName(exe) + " " + ((uint)Path1(exe).Aggregate(5381, (h, c) => unchecked(h * 33 + c))).ToString("x8"); }

    // IntPtr.Zero: the driver has no profile for this very file
    IntPtr Of(string exe, out string name)
    {
        IntPtr p; name = null; int r = Call<Find>(0xeee566b2)(session, Text(Path1(exe)), out p, Block(ApplicationSize, 4)); if (r == NotFound || r == NoProfile) return IntPtr.Zero; Check(r, "find"); var info = Block(ProfileSize, 1); Check(Call<With>(0x61cd6fd6)(session, p, info), "profile"); name = Read(info, 4); return p;
    }

    uint? Value(IntPtr profile) { var s = Block(SettingSize, 1); int r = Call<Get>(0x73bf8338)(session, profile, FrameLimit, s, IntPtr.Zero); if (r == NoSetting) return null; Check(r, "read"); const int Here = 0; return BitConverter.ToInt32(s, SettingPlace) == Here ? BitConverter.ToUInt32(s, SettingNow) : (uint?)null; }
    void Write(IntPtr profile, uint value) { var s = Block(SettingSize, 1); BitConverter.GetBytes(FrameLimit).CopyTo(s, SettingId); BitConverter.GetBytes(value).CopyTo(s, SettingNow); Check(Call<With>(0x577dd202)(session, profile, s), "write"); }

    // What would be changed for these programs. Nothing is.
    public List<Limit> Look(IEnumerable<string> exes) { return exes.Distinct(StringComparer.OrdinalIgnoreCase).Select(e => { string name; var p = Of(e, out name); return p == IntPtr.Zero ? new Limit { exe = e, profile = Ours(e), own = true } : new Limit { exe = e, profile = name, own = name == Ours(e), was = name == Ours(e) ? null : Value(p) }; }).ToList(); }

    public void Set(IEnumerable<Limit> limits, uint fps)
    {
        foreach (var l in limits)
        {
            IntPtr p; if (l.own)
            {
                string name; p = Of(l.exe, out name); if (p == IntPtr.Zero)
                {
                    if (Call<FindName>(0x7e4a9a0b)(session, Text(l.profile), out p) != 0) { var info = Block(ProfileSize, 1); Text(l.profile).CopyTo(info, 4); Check(Call<Create>(0xcc176068)(session, info, out p), "new profile"); }
                    var app = Block(ApplicationSize, 4); Text(Path1(l.exe)).CopyTo(app, 8); Text(System.IO.Path.GetFileName(l.exe)).CopyTo(app, 8 + Name); Check(Call<With>(0x4347a9de)(session, p, app), "new program");
                }
                else if (name != l.profile) continue; // somebody has made a profile for it in the meantime
            }
            else if (Call<FindName>(0x7e4a9a0b)(session, Text(l.profile), out p) != 0) continue; Write(p, fps);
        }
    }

    // Puts everything back. Two games may share a profile of the driver, so the oldest value is the one that counts.
    public void Back(IEnumerable<Limit> limits)
    {
        foreach (var l in limits.GroupBy(x => x.profile).Select(g => g.First())) { IntPtr p; if (Call<FindName>(0x7e4a9a0b)(session, Text(l.profile), out p) != 0) continue; if (l.own) Check(Call<Two>(0x17093206)(session, p), "delete"); else if (l.was != null) Write(p, l.was.Value); else { int r = Call<Drop>(0xe4a26362)(session, p, FrameLimit); if (r != 0 && r != NoSetting) Check(r, "delete setting"); } }
    }
}

// Seat.exe frames look|set|back: one line of JSON in, one line out.
static class FrameCap
{
    class Ask { public string[] exes; public Limit[] limits; public uint fps; }

    public static int Run(string what)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = 1 << 24 }; Console.SetIn(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))); var to = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try { var a = json.Deserialize<Ask>(Console.In.ReadLine() ?? "{}"); using (var n = new Nvidia()) { if (what == "look") to.WriteLine(json.Serialize(n.Look(a.exes))); else { if (what == "set") n.Set(a.limits, a.fps); else n.Back(a.limits); n.Save(); to.WriteLine("[]"); } } return 0; }
        catch (Exception e) { to.WriteLine("error " + e.Message.Replace("\r", " ").Replace("\n", " ")); return 1; }
    }

    static List<Limit> Call(string program, string what, object ask, Action<string> note)
    {
        try { return Talk(program, what, ask, note); } catch (System.ComponentModel.Win32Exception e) { note("frames " + what + ": " + e.Message); } catch (IOException e) { note("frames " + what + ": " + e.Message); } catch (AggregateException e) { note("frames " + what + ": " + e.InnerException.Message); } catch (ArgumentException e) { note("frames " + what + ": " + e.Message); } catch (InvalidOperationException e) { note("frames " + what + ": " + e.Message); } return null;
    }

    static List<Limit> Talk(string program, string what, object ask, Action<string> note)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = 1 << 24 }; using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, "frames " + what) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) }))
        {
            var b = new UTF8Encoding(false).GetBytes(json.Serialize(ask) + "\n"); p.StandardInput.BaseStream.Write(b, 0, b.Length); p.StandardInput.BaseStream.Flush(); var said = p.StandardOutput.ReadLineAsync(); if (!said.Wait(20000)) { p.Kill(); note("frames " + what + ": no answer"); return null; }
            if (said.Result == null || !said.Result.StartsWith("[")) { note("frames " + what + ": " + (said.Result ?? "ended")); return null; } return json.Deserialize<List<Limit>>(said.Result);
        }
    }

    // null: this PC has no NVIDIA driver, or it would not have it
    public static List<Limit> Look(string program, IEnumerable<string> exes, Action<string> note) { return Call(program, "look", new Dictionary<string, object> { { "exes", exes.ToArray() } }, note); }
    public static bool Set(string program, List<Limit> limits, int fps, Action<string> note) { return Call(program, "set", new Dictionary<string, object> { { "limits", limits }, { "fps", fps } }, note) != null; }
    public static bool Back(string program, List<Limit> limits, Action<string> note) { return Call(program, "back", new Dictionary<string, object> { { "limits", limits } }, note) != null; }
}
