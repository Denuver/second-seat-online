using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// What happens to the programs we download when the network or somebody on it misbehaves. The server is on 127.0.0.1.
static class FetchTests
{
    static void Is(bool ok, string what) { if (!ok) throw new Exception("FAILED: " + what); Console.WriteLine("ok  " + what); }
    static string Refusal(Action work) { try { work(); return null; } catch (IOException e) { return e.Message; } }

    static byte[] Zip(params string[] names) { var m = new MemoryStream(); using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var n in names) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("inside " + n); return m.ToArray(); }

    static int Serve(byte[] body, int send, string status)
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); new Thread(() =>
        {
            while (true) using (var c = l.AcceptTcpClient())
                try { var s = c.GetStream(); while (Handshake.Hear(s).TrimEnd('\r') != "") { } var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n"); s.Write(head, 0, head.Length); s.Write(body, 0, send); s.Flush(); c.Client.Shutdown(SocketShutdown.Send); }
                catch (Exception) { }
        }) { IsBackground = true }.Start(); return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    static Package Of(byte[] real, int port) { using (var sha = SHA256.Create()) return new Package { Name = "Test", Main = "app.exe", Size = real.Length, Sum = string.Concat(sha.ComputeHash(real).Select(b => b.ToString("x2"))), Url = "http://127.0.0.1:" + port + "/x.zip", Skip = new[] { "scripts" } }; }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "seat-fetch-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(root); var folder = Path.Combine(root, "app"); Func<bool> nothing = () => !Directory.EnumerateFileSystemEntries(root).Any();
        try
        {
            var good = Zip("Top/app.exe", "Top/data/a.txt", "Top/scripts/run.bat", "Top/data/empty/"); var other = Zip("Top/app.exe", "Top/data/b.txt", "Top/scripts/run.bat", "Top/data/empty/"); Is(good.Length == other.Length, "the forged file has the same size");
            Is(Refusal(() => Fetch.Bring(Of(good, Serve(other, other.Length, "200 OK")), folder, n => { })).Contains("не тот файл") && nothing(), "a forged file is refused and leaves nothing behind");
            Is(Refusal(() => Fetch.Bring(Of(good, Serve(good, good.Length / 2, "200 OK")), folder, n => { })) != null && nothing(), "a broken download leaves nothing behind"); var big = good.Concat(new byte[5000]).ToArray(); Is(Refusal(() => Fetch.Bring(Of(good, Serve(big, big.Length, "200 OK")), folder, n => { })).Contains("больше") && nothing(), "a file larger than published is cut off");
            Is(Refusal(() => Fetch.Bring(Of(good, Serve(good, good.Length, "404 Not Found")), folder, n => { })).Contains("Не получилось скачать") && nothing(), "a missing file is reported");
            var slip = Zip("Top/app.exe", "Top/../../../evil.txt"); Is(Refusal(() => Fetch.Bring(Of(slip, Serve(slip, slip.Length, "200 OK")), folder, n => { })).Contains("странное имя") && nothing() && !File.Exists(Path.Combine(Path.GetTempPath(), "evil.txt")), "an archive cannot write outside its folder");
            var told = new List<int>(); var p = Of(good, Serve(good, good.Length, "200 OK")); Fetch.Bring(p, folder, told.Add); Is(File.ReadAllText(Path.Combine(folder, "app.exe")) == "inside Top/app.exe" && File.Exists(Path.Combine(folder, @"data\a.txt")) && !Directory.Exists(Path.Combine(folder, "scripts")) && told.Last() == 100 && Directory.EnumerateFileSystemEntries(root).Count() == 1, "the published file is unpacked");
            told.Clear(); Fetch.Bring(p, folder, told.Add); Is(told.Count == 0, "the second time nothing is downloaded"); File.Delete(Path.Combine(folder, "app.exe")); Is(!Fetch.Here(p, folder), "a damaged copy is noticed"); Fetch.Bring(p, folder, told.Add); Is(Fetch.Here(p, folder), "and brought again");
        }
        finally { Directory.Delete(root, true); }
    }
}
