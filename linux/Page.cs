using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;

// The window of the friend's program: a page in the browser, served to this PC only.
// Other people at this PC and other pages in the same browser must not get in. The address with a key opens it once and leaves a cookie that no script can read and
// no other page can send; requests that change something need a header that a foreign page cannot add; and only our own address is answered, not another name for it.
class Page : IDisposable
{
    readonly TcpListener door = new TcpListener(IPAddress.Loopback, 0); readonly Connect c; readonly string cookie = Hex(32), host; string key; volatile bool over; long seen = Environment.TickCount64; volatile bool hidden; readonly Action menu;
    readonly object asking = new object(); string[] question; int answer; readonly ManualResetEventSlim answered = new ManualResetEventSlim(); int number;
    public readonly ManualResetEventSlim Closed = new ManualResetEventSlim();

    static string Hex(int bytes) { return Convert.ToHexString(Handshake.Random(bytes)).ToLowerInvariant(); }

    public Page(Connect c, Action menu)
    {
        this.c = c; this.menu = menu; c.Asks = Ask; door.Start(); host = "127.0.0.1:" + ((IPEndPoint)door.LocalEndpoint).Port;
        new Thread(() => { while (!over) { TcpClient who; try { who = door.AcceptTcpClient(); } catch (SocketException) { continue; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; } ThreadPool.QueueUserWorkItem(_ => { using (who) try { who.ReceiveTimeout = who.SendTimeout = 5000; Serve(who.GetStream()); Finish(who); } catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { } catch (JsonException) { } catch (InvalidOperationException) { } }); } }) { IsBackground = true }.Start();
    }

    // Good for one opening.
    public string Link() { var k = Hex(16); Volatile.Write(ref key, k); return "http://" + host + "/open/" + k; }

    // Nobody has the page open any more. A page that lies behind the game is slowed down by the browser and asks rarely.
    public bool Left { get { return !c.Busy && Environment.TickCount64 - Interlocked.Read(ref seen) > (hidden ? 150000 : 25000); } }

    int Ask(string title, string body, string first, string second) { lock (asking) { answered.Reset(); answer = 0; question = new[] { title, body, first, second, (++number).ToString() }; } answered.Wait(TimeSpan.FromMinutes(5)); lock (asking) { question = null; return answer; } }

    static readonly string[] Labels = { "Подключиться к игре", "ID и пароль даст друг, у которого стоит игра. Можно вставить сразу всё его сообщение.", "Пароль", "Играть", "Хозяин ПК может видеть экран с игрой. Ваш собственный компьютер ему не виден.", "Добавить в меню приложений", "Закрыть программу", "Программа закрыта, вкладку можно закрыть." };

    byte[] State(bool withLabels)
    {
        using (var to = new MemoryStream()) { using (var j = new Utf8JsonWriter(to))
        {
            j.WriteStartObject(); j.WriteString("lang", Lang.Now); j.WriteString("said", Lang.T(c.Last1)); j.WriteBoolean("bad", c.Wrong); j.WriteBoolean("busy", c.Busy); j.WriteNumber("percent", c.Percent); j.WriteString("road", Lang.T(c.RoadText ?? "")); j.WriteString("newer", Lang.T(c.Newer)); j.WriteString("version", Connect.Mine.ToString(3));
            string[] q; lock (asking) q = question; if (q != null) { j.WriteStartObject("ask"); j.WriteString("title", Lang.T(q[0])); j.WriteString("body", Lang.T(q[1])); j.WriteString("first", Lang.T(q[2])); j.WriteString("second", Lang.T(q[3])); j.WriteString("number", q[4]); j.WriteEndObject(); }
            j.WriteStartArray("labels"); foreach (var l in Labels) j.WriteStringValue(Lang.T(l)); j.WriteEndArray(); if (withLabels) j.WriteString("id", Connect.Remember); j.WriteEndObject();
        } return to.ToArray(); }
    }

    static bool Same(string a, string b) { return a != null && b != null && Handshake.Same(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b)); }

    void Serve(Stream s)
    {
        // The head of a request, byte by byte and never much of it.
        var head = new List<byte>(); while (!(head.Count > 3 && head[head.Count - 1] == '\n' && head[head.Count - 3] == '\n')) { int b = s.ReadByte(); if (b < 0 || head.Count > 16000) return; head.Add((byte)b); }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n"); var first = lines[0].Split(' '); if (first.Length != 3) return; var with = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); foreach (var l in lines.Skip(1)) { int at = l.IndexOf(':'); if (at > 0) with[l.Substring(0, at)] = l.Substring(at + 1).Trim(); }
        Func<string, string> h = n => with.TryGetValue(n, out var v) ? v : null; string how = first[0], what = first[1];
        if (h("Host") != host || h("Origin") != null && h("Origin") != "http://" + host) { Say(s, 403, "text/plain", Encoding.UTF8.GetBytes("Not here."), null); return; }
        if (how == "GET" && what.StartsWith("/open/")) { var k = Volatile.Read(ref key); if (k != null && Same(what.Substring(6), k)) { Volatile.Write(ref key, null); Interlocked.Exchange(ref seen, Environment.TickCount64); Say(s, 303, "text/plain", new byte[0], "Location: /\r\nSet-Cookie: seat=" + cookie + "; HttpOnly; SameSite=Strict; Path=/\r\n"); return; } }
        if (!(h("Cookie") ?? "").Split(';').Any(x => Same(x.Trim(), "seat=" + cookie))) { Say(s, 403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Second seat: start the program again to open this page.\nЗапустите программу ещё раз, чтобы открыть эту страницу."), null); return; }

        if (how == "GET" && what == "/") { var once = Hex(16); string page; using (var r = new StreamReader(typeof(Page).Assembly.GetManifestResourceStream("page.html"))) page = r.ReadToEnd(); Say(s, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(page.Replace("NONCE", once)), "Content-Security-Policy: default-src 'none'; style-src 'nonce-" + once + "'; script-src 'nonce-" + once + "'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n"); return; }
        if (how == "GET" && what.StartsWith("/state")) { hidden = what.Contains("hidden"); Interlocked.Exchange(ref seen, Environment.TickCount64); Say(s, 200, "application/json", State(what.Contains("first")), null); return; }
        int size; if (how != "POST" || h("X-Seat") != "1" || !int.TryParse(h("Content-Length") ?? "0", out size) || size < 0 || size > 8000) { Say(s, 404, "text/plain", Encoding.UTF8.GetBytes("Nothing here."), null); return; }
        var body = Handshake.Take(s, size); var said = new Dictionary<string, string>(); if (size > 0) using (var all = JsonDocument.Parse(body)) if (all.RootElement.ValueKind == JsonValueKind.Object) foreach (var p in all.RootElement.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) said[p.Name] = p.Value.GetString(); Func<string, string> get = n => said.TryGetValue(n, out var v) ? v : ""; byte[] back = Encoding.UTF8.GetBytes("{}");
        switch (what)
        {
            case "/play": new Thread(() => c.Play(get("id"), get("password"))) { IsBackground = true }.Start(); break;
            case "/language": Lang.Choose(get("to")); break;
            case "/road": new Thread(() => c.Decide(true)) { IsBackground = true }.Start(); break;
            case "/answer": lock (asking) if (question != null && question[4] == get("number")) { answer = get("say") == "1" ? 1 : 2; answered.Set(); } break;
            case "/paste": var two = Connect.Message(get("text")); if (two != null) using (var to = new MemoryStream()) { using (var j = new Utf8JsonWriter(to)) { j.WriteStartObject(); j.WriteString("id", two[0]); j.WriteString("password", two[1]); j.WriteEndObject(); } back = to.ToArray(); c.Pasted(get("text")); } break;
            case "/menu": menu(); break;
            case "/quit": Closed.Set(); break;
            default: Say(s, 404, "text/plain", Encoding.UTF8.GetBytes("Nothing here."), null); return;
        }
        Say(s, 200, "application/json", back, null);
    }

    // Closing while the other side is still sending would tear up our answer.
    static void Finish(TcpClient who) { who.Client.Shutdown(SocketShutdown.Send); who.ReceiveTimeout = 1000; var rest = new byte[4096]; for (int i = 0; i < 16 && who.Client.Receive(rest) > 0; i++) { } }

    static void Say(Stream s, int code, string kind, byte[] body, string more)
    {
        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " .\r\nContent-Type: " + kind + "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n" + more + "\r\n"); s.Write(head, 0, head.Length); s.Write(body, 0, body.Length); s.Flush();
    }

    public void Dispose() { over = true; door.Stop(); }
}
