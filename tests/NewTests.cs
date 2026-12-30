using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

static class NewTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static string Temp(string name) { var f = Path.Combine(Path.GetTempPath(), "seat-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(f); return f; }
    static void Drop(string folder) { for (int i = 0; i < 20; i++) try { Directory.Delete(folder, true); return; } catch (Exception) { Thread.Sleep(100); } }

    // Sets a limit in the driver for a program that exists only for this test, and takes it away again.
    public static void Limits()
    {
        var folder = Temp("frames"); var exe = Path.Combine(folder, "SeatTestGame.exe"); File.WriteAllText(exe, ""); var me = Assembly.GetExecutingAssembly().Location; var said = new List<string>(); Action<string> note = s => said.Add(s);
        try
        {
            var plan = FrameCap.Look(me, new[] { exe, exe.ToUpperInvariant() }, note); if (plan == null) { Console.WriteLine("    no NVIDIA driver here, left out: " + string.Join("; ", said)); return; } Is(plan.Count == 1 && plan[0].own && plan[0].was == null && plan[0].profile.StartsWith("Second seat: "), "looking changes nothing and names what would be changed");
            try { Is(FrameCap.Set(me, plan, 60, note), "the limit is set"); using (var n = new Nvidia()) Is((uint?)typeof(Nvidia).GetMethod("Value", Hidden).Invoke(n, new[] { typeof(Nvidia).GetMethod("Of", Hidden).Invoke(n, new object[] { exe, null }) }) == 60, "the driver knows it for this very file"); Is(FrameCap.Look(me, new[] { Path.Combine(folder, @"other\SeatTestGame.exe") }, note)[0].profile != plan[0].profile, "a program of the same name elsewhere is another one"); Is(FrameCap.Set(me, plan, 30, note), "set twice, for example after a crash"); }
            finally { Is(FrameCap.Back(me, plan, note), "taken back"); } using (var n = new Nvidia()) Is((IntPtr)typeof(Nvidia).GetMethod("Of", Hidden).Invoke(n, new object[] { exe, null }) == IntPtr.Zero, "nothing is left in the driver"); Is(FrameCap.Back(me, plan, note), "taken back twice"); Is(FrameCap.Look(me + ".nothing.exe", new string[0], note) == null, "a missing helper is not a disaster");
        }
        finally { Drop(folder); }
    }

    static byte[] Program(string folder, string name, string version) { var to = Path.Combine(folder, name + "-" + version, name + ".exe"); Directory.CreateDirectory(Path.GetDirectoryName(to)); using (var c = CodeDomProvider.CreateProvider("CSharp")) { var r = c.CompileAssemblyFromSource(new CompilerParameters { GenerateExecutable = true, OutputAssembly = to }, "[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] static class P { static void Main() { } }"); if (r.Errors.HasErrors) throw new Exception(r.Errors[0].ErrorText); } return File.ReadAllBytes(to); }

    // The whole renewal: a host that offers a new version, the question, the click, the file.
    public static void Renewal()
    {
        var folder = Temp("update"); var was = Update.Key; try
        {
            using (var key = CngKey.Create(CngAlgorithm.ECDsaP256)) using (var other = CngKey.Create(CngAlgorithm.ECDsaP256))
            {
                Update.Key = Convert.ToBase64String(key.Export(CngKeyBlobFormat.EccPublicBlob)); Func<CngKey, byte[], byte[]> sign = (k, d) => { using (var e = new ECDsaCng(k)) return e.SignData(d); }; var fresh = Program(folder, "SecondSeatConnect", "99.1.0.0"); var stale = Program(folder, "SecondSeatConnect", "0.0.0.0"); var alien = Program(folder, "Something", "99.1.0.0"); var changed = (byte[])fresh.Clone(); changed[changed.Length / 2] ^= 1;
                Is(Update.Genuine(fresh, sign(key, fresh)) && !Update.Genuine(changed, sign(key, fresh)) && !Update.Genuine(fresh, sign(other, fresh)) && !Update.Genuine(fresh, new byte[64]) && !Update.Genuine(fresh, new byte[3]), "only a file signed with our key is genuine"); Is(Update.Of(fresh) == new Version(99, 1, 0, 0) && Update.Of(alien) == null && Update.Of(new byte[500]) == null, "and only our own program counts");
                var place = Path.Combine(folder, "here"); Directory.CreateDirectory(place); var mine = Path.Combine(place, "SecondSeatConnect.exe"); File.WriteAllText(mine, "old"); using (File.Open(mine, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) Is(Update.Replace(mine, fresh, folder) == mine && File.ReadAllBytes(mine).SequenceEqual(fresh) && File.ReadAllText(mine + ".old") == "old" && !File.Exists(mine + ".new"), "the running file steps aside for the new one"); using (File.Open(mine, FileMode.Open, FileAccess.Read, FileShare.Read)) Is(Update.Replace(mine, stale, Path.Combine(folder, "else")) == Path.Combine(folder, @"else\SecondSeatConnect.exe") && File.ReadAllBytes(mine).SequenceEqual(fresh), "where that is impossible, the new one goes elsewhere and the old one stays whole");

                Look.Start(); const int Port = 47921; var password = Handshake.NewPassword(); byte[][] offer = null; typeof(Connect).GetField("Home", Hidden).SetValue(null, Path.Combine(folder, "home")); typeof(Connect).GetField("Journal", Hidden).SetValue(null, Path.Combine(folder, "line.log")); Directory.CreateDirectory(Path.Combine(folder, "home"));
                using (var gate = new SeatGate(Port, password, () => "{\"port\":47989,\"app\":\"Second seat\",\"size\":\"1920x1080\",\"fps\":60,\"kbps\":30000,\"seal\":\"" + new string('a', 64) + "\",\"program\":\"99.1.0.0\"}", (a, b, c) => false, (a, b) => { }, s => { }) { Program = () => offer })
                {
                    // click: which button of the question is pressed. Returns what Renew has answered and where the new program was started from.
                    Func<string, object[]> go = click =>
                    {
                        string started = null; var program = new Connect { Restart = f => started = f }; object answer = null; Exception wrong = null; bool asked = false; var t = new Thread(() => { try { using (var line = new Caller(IPAddress.Loopback, Port, password)) answer = typeof(Connect).GetMethod("Renew", Hidden).Invoke(program, new object[] { line, Welcome.Of(line.Welcome) }); } catch (Exception e) { wrong = e; } }); t.Start(); var clock = Stopwatch.StartNew();
                        while (t.IsAlive && clock.ElapsedMilliseconds < 15000) { var f = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => { foreach (Window x in Application.Current.Windows) { var b = x.FindName(click) as Button; if (x.IsVisible && x.FindName("Body") != null && b != null) { asked = true; x.Left = -9000; b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); } } f.Continue = false; })); Dispatcher.PushFrame(f); Thread.Sleep(30); } if (wrong != null) throw wrong; return new[] { answer, started, asked };
                    };
                    var real = Path.Combine(folder, "running.exe"); File.WriteAllText(real, "the running one"); Update.Me = real; var before = File.ReadAllBytes(real); offer = new[] { fresh, sign(other, fresh) }; var r = go("Yes"); Is(!(bool)r[0] && r[1] == null && File.ReadAllBytes(real).SequenceEqual(before), "a program signed by somebody else is not taken, even when the friend agrees"); offer = new[] { stale, sign(key, stale) }; r = go("Yes"); Is(!(bool)r[0] && r[1] == null, "an old one with an old signature is not taken either"); offer = null; r = go("Yes"); Is(!(bool)r[0], "a host without the file is no harm");
                    offer = new[] { fresh, sign(key, fresh) }; r = go("Yes"); if (!(bool)r[0]) Console.WriteLine("    answer " + r[0] + ", started " + r[1] + ", asked " + r[2] + ", journal " + (File.Exists(Path.Combine(folder, "line.log")) ? File.ReadAllText(Path.Combine(folder, "line.log")) : "none")); Is((bool)r[0] && (string)r[1] == real && File.ReadAllBytes(real).SequenceEqual(fresh), "one click, and the new version is in place"); File.Delete(real); File.Move(real + ".old", real); r = go("No"); Is(!(bool)r[0] && (bool)r[2], "the friend may say no"); r = go("No"); Is(!(bool)r[0] && !(bool)r[2], "and is not asked about the same version again");
                }
            }
        }
        finally { Update.Key = was; Drop(folder); }

        var memo = Path.Combine(Path.GetTempPath(), "seat-road-" + Guid.NewGuid().ToString("N") + ".txt"); try { var m = new Memo { Seal = "s", Way = "напрямую", Through = 12000, Ping = 50, When = DateTime.UtcNow }; m.Save(memo); var l = Memo.Load(memo, "s"); Is(l != null && l.Holds("напрямую", 60) && !l.Holds("напрямую", 100) && !l.Holds("через общую сеть", 50) && Memo.Load(memo, "другой ПК") == null, "last evening's way counts only while it is the same way"); m.When = DateTime.UtcNow.AddHours(-13); m.Save(memo); Is(!Memo.Load(memo, "s").Holds("напрямую", 50), "and not for ever"); foreach (var x in new[] { "", "s", "s\r\na\r\nx\r\n1\r\n1", "s\r\na\r\n99999999999999\r\n1\r\n1", "s\r\na\r\n5\r\n5\r\n-5" }) { File.WriteAllText(memo, x); var d = Memo.Load(memo, "s"); if (d != null && d.Holds("a", 5)) throw new Exception("FAILED: damaged memory taken " + x); } Is(true, "a damaged memory is forgotten"); } finally { File.Delete(memo); }
        var news = "[{\"severity\":\"high\",\"published_at\":\"2027-01-05T00:00:00Z\"},{\"severity\":\"low\",\"published_at\":\"2027-02-05T00:00:00Z\"},{\"severity\":\"critical\",\"published_at\":\"2026-09-07T00:00:00Z\"},{\"x\":1},5]"; Is(News.Read(news, "Sunshine", new DateTime(2026, 12, 30)).Contains("(1)") && News.Read(news, "Sunshine", new DateTime(2027, 3, 1)) == null && News.Read("{}", "x", DateTime.Now) == null, "only serious holes found after our version make a warning");
        var rule = new System.Security.AccessControl.RawSecurityDescriptor(Pads.Rule(new System.Security.Principal.SecurityIdentifier("S-1-5-32-546"))); Is(rule.DiscretionaryAcl.Count == 2 && (rule.ControlFlags & System.Security.AccessControl.ControlFlags.DiscretionaryAclProtected) != 0, "a gamepad of the friend is for the friend and Windows only"); var heard = new List<string>(); new Pads(new System.Security.Principal.SecurityIdentifier("S-1-5-32-546"), 1, heard.Add).Check(); Is(Pads.Driver || heard.Count == 0, "without the driver nothing is touched");
        var salt = Handshake.Random(32); Is(Handshake.Same(Handshake.Key("AB2D-EFGH", salt), Handshake.Slow("ab2defgh", salt)), "the faster check of the password gives the same");
    }
}
