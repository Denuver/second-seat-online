using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// One packet on its way: 16 bytes that look random, the sealed content, 16 bytes of proof. AES-256-GCM from Windows itself.
// The number of the packet is hidden too, so there is nothing constant in it to recognise the traffic by. One object per thread.
class Sealer : IDisposable
{
    public const int Head = 16, Proof = 16, Over = Head + Proof, Most = 2048 - Over; public readonly byte[] B = new byte[2048]; readonly byte[] nonce = new byte[12];
    static byte[] Derive(byte[] secret, string what) { using (var h = new HMACSHA256(secret)) return h.ComputeHash(Encoding.ASCII.GetBytes("second-seat/line/1/" + what)); }
#if NETCOREAPP
    // The same packets with what .NET brings along for Linux.
    readonly AesGcm body; readonly Aes head; readonly ICryptoTransform hide, show; readonly byte[] block = new byte[Head];
    public Sealer(byte[] secret, string way) { body = new AesGcm(Derive(secret, way + " body"), Proof); head = Aes.Create(); head.Mode = CipherMode.ECB; head.Padding = PaddingMode.None; head.Key = Derive(secret, way + " head"); hide = head.CreateEncryptor(); show = head.CreateDecryptor(); }
    void About(ulong number) { for (int i = 0; i < 8; i++) nonce[4 + i] = (byte)(number >> 8 * i); }

    // The content lies in B from Head on. Returns how many bytes of B to send. A number must never be used twice.
    public int Close(ulong number, int size)
    {
        if (size < 0 || size > Most) throw new ArgumentOutOfRangeException("size"); About(number); var text = B.AsSpan(Head, size); body.Encrypt(nonce, text, text, B.AsSpan(Head + size, Proof));
        for (int k = 0; k < 8; k++) { B[k] = (byte)(number >> 8 * k); B[8 + k] = 0; } hide.TransformBlock(B, 0, Head, block, 0); Buffer.BlockCopy(block, 0, B, 0, Head); return size + Over;
    }

    // B holds a packet from the network. -1: not one of ours, or changed on the way
    public int Open(int total, out ulong number)
    {
        number = 0; if (total < Over || total > B.Length) return -1; show.TransformBlock(B, 0, Head, block, 0); for (int k = 8; k < 16; k++) if (block[k] != 0) return -1; for (int k = 7; k >= 0; k--) number = number << 8 | block[k];
        int size = total - Over; About(number); var text = B.AsSpan(Head, size); try { body.Decrypt(nonce, text, B.AsSpan(Head + size, Proof), text); return size; } catch (CryptographicException) { return -1; }
    }

    public void Dispose() { body.Dispose(); hide.Dispose(); show.Dispose(); head.Dispose(); }
#else
    [StructLayout(LayoutKind.Sequential)] struct Info { public int Size, Version; public IntPtr Nonce; public int NonceSize; public IntPtr Data; public int DataSize; public IntPtr Proof; public int ProofSize; public IntPtr Mac; public int MacSize, Aad; public long Length; public int Flags; }
    [DllImport("bcrypt", CharSet = CharSet.Unicode)] static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string id, string by, int flags);
    [DllImport("bcrypt", CharSet = CharSet.Unicode)] static extern int BCryptSetProperty(IntPtr o, string name, byte[] value, int size, int flags);
    [DllImport("bcrypt")] static extern int BCryptGenerateSymmetricKey(IntPtr algorithm, out IntPtr key, IntPtr room, int size, byte[] secret, int secretSize, int flags);
    [DllImport("bcrypt")] static extern int BCryptEncrypt(IntPtr key, IntPtr from, int size, ref Info info, IntPtr iv, int ivSize, IntPtr to, int room, out int done, int flags);
    [DllImport("bcrypt")] static extern int BCryptDecrypt(IntPtr key, IntPtr from, int size, ref Info info, IntPtr iv, int ivSize, IntPtr to, int room, out int done, int flags);
    [DllImport("bcrypt", EntryPoint = "BCryptEncrypt")] static extern int Plain(IntPtr key, IntPtr from, int size, IntPtr info, IntPtr iv, int ivSize, IntPtr to, int room, out int done, int flags);
    [DllImport("bcrypt", EntryPoint = "BCryptDecrypt")] static extern int Unplain(IntPtr key, IntPtr from, int size, IntPtr info, IntPtr iv, int ivSize, IntPtr to, int room, out int done, int flags);
    [DllImport("bcrypt")] static extern int BCryptDestroyKey(IntPtr key);
    [DllImport("bcrypt")] static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);

    readonly GCHandle b, n; IntPtr gcm, ecb, body, head;

    public Sealer(byte[] secret, string way)
    {
        b = GCHandle.Alloc(B, GCHandleType.Pinned); n = GCHandle.Alloc(nonce, GCHandleType.Pinned); body = Key(ref gcm, "ChainingModeGCM", Derive(secret, way + " body")); head = Key(ref ecb, "ChainingModeECB", Derive(secret, way + " head"));
    }

    static void Check(int status) { if (status != 0) throw new CryptographicException("bcrypt " + status.ToString("x8")); }
    static IntPtr Key(ref IntPtr algorithm, string mode, byte[] secret) { IntPtr k; Check(BCryptOpenAlgorithmProvider(out algorithm, "AES", null, 0)); var m = Encoding.Unicode.GetBytes(mode + "\0"); Check(BCryptSetProperty(algorithm, "ChainingMode", m, m.Length, 0)); Check(BCryptGenerateSymmetricKey(algorithm, out k, IntPtr.Zero, 0, secret, secret.Length, 0)); return k; }

    Info About(ulong number, int size) { for (int i = 0; i < 8; i++) nonce[4 + i] = (byte)(number >> 8 * i); return new Info { Size = Marshal.SizeOf(typeof(Info)), Version = 1, Nonce = n.AddrOfPinnedObject(), NonceSize = 12, Proof = b.AddrOfPinnedObject() + Head + size, ProofSize = Proof }; }

    // The content lies in B from Head on. Returns how many bytes of B to send. A number must never be used twice.
    public int Close(ulong number, int size)
    {
        if (size < 0 || size > Most) throw new ArgumentOutOfRangeException("size"); int done; var at = b.AddrOfPinnedObject(); var i = About(number, size); Check(BCryptEncrypt(body, at + Head, size, ref i, IntPtr.Zero, 0, at + Head, size, out done, 0));
        for (int k = 0; k < 8; k++) { B[k] = (byte)(number >> 8 * k); B[8 + k] = 0; } Check(Plain(head, at, Head, IntPtr.Zero, IntPtr.Zero, 0, at, Head, out done, 0)); return size + Over;
    }

    // B holds a packet from the network. -1: not one of ours, or changed on the way
    public int Open(int total, out ulong number)
    {
        number = 0; if (total < Over || total > B.Length) return -1; int done; var at = b.AddrOfPinnedObject(); if (Unplain(head, at, Head, IntPtr.Zero, IntPtr.Zero, 0, at, Head, out done, 0) != 0) return -1;
        for (int k = 8; k < 16; k++) if (B[k] != 0) return -1; for (int k = 7; k >= 0; k--) number = number << 8 | B[k]; int size = total - Over; var i = About(number, size); return BCryptDecrypt(body, at + Head, size, ref i, IntPtr.Zero, 0, at + Head, size, out done, 0) == 0 ? size : -1;
    }

    public void Dispose() { if (body == IntPtr.Zero) return; BCryptDestroyKey(body); BCryptDestroyKey(head); BCryptCloseAlgorithmProvider(gcm, 0); BCryptCloseAlgorithmProvider(ecb, 0); body = head = IntPtr.Zero; b.Free(); n.Free(); }
#endif
}

// Lets every number through once. Things sent twice on purpose and things recorded by a stranger end here.
class Once
{
    const int Size = 4096; readonly ulong[] seen = new ulong[Size / 64]; ulong top; public long Fresh, Lost;
    public bool New(ulong n)
    {
        if (n == 0) return false; if (n > top) { ulong gap = n - top; if (gap >= Size) Array.Clear(seen, 0, seen.Length); else for (ulong i = top + 1; i <= n; i++) seen[i % Size / 64] &= ~(1UL << (int)(i % 64)); if (top != 0) Lost += (long)Math.Min(gap - 1, 100000); top = n; }
        else if (top - n >= Size) return false; else if ((seen[n % Size / 64] >> (int)(n % 64) & 1) != 0) return false; else Lost--; seen[n % Size / 64] |= 1UL << (int)(n % 64); Fresh++; return true;
    }
}

// How this PC looks from outside. Asked with the very socket that is used afterwards: the way opened in the router belongs to it.
static class Stun
{
    public static readonly string[] Servers = { "stun.l.google.com:19302", "stun.cloudflare.com:3478", "global.stun.twilio.com:3478", "stun.nextcloud.com:3478", "stun.sipnet.net:3478", "stun.sipnet.ru:3478" };

    public static byte[] Question(byte[] mark) { return new byte[] { 0, 1, 0, 0, 0x21, 0x12, 0xa4, 0x42 }.Concat(mark).ToArray(); }

    // null: not an answer to this question
    public static IPEndPoint Answer(byte[] b, int size, byte[] mark)
    {
        if (size < 20 || b[0] != 1 || b[1] != 1) return null; for (int i = 0; i < 12; i++) if (b[8 + i] != mark[i]) return null; int end = Math.Min(size, 20 + (b[2] << 8 | b[3]));
        for (int at = 20; at + 4 <= end;) { int kind = b[at] << 8 | b[at + 1], n = b[at + 2] << 8 | b[at + 3]; if (at + 4 + n > end) return null; if (kind == 0x20 && n >= 8 && b[at + 5] == 1) return new IPEndPoint(new IPAddress(new[] { (byte)(b[at + 8] ^ 0x21), (byte)(b[at + 9] ^ 0x12), (byte)(b[at + 10] ^ 0xa4), (byte)(b[at + 11] ^ 0x42) }), (b[at + 6] << 8 | b[at + 7]) ^ 0x2112); at += 4 + (n + 3 & ~3); } return null;
    }

    // All at once, the first answer counts. null: nobody has answered
    public static IPEndPoint Ask(Socket s, IEnumerable<string> servers, int wait)
    {
        var mark = Handshake.Random(12); var q = Question(mark); var homes = new List<IPEndPoint>(); var asked = servers.Select(x => System.Threading.Tasks.Task.Run(() => { try { var two = x.Split(':'); var a = Dns.GetHostAddresses(two[0]).FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetwork); if (a != null) lock (homes) homes.Add(new IPEndPoint(a, int.Parse(two[1]))); } catch (SocketException) { } })).ToArray();
        var clock = Stopwatch.StartNew(); var b = new byte[1500]; long next = 0; var old = s.ReceiveTimeout; s.ReceiveTimeout = 50; try
        {
            while (clock.ElapsedMilliseconds < wait)
            {
                if (clock.ElapsedMilliseconds >= next) { next = clock.ElapsedMilliseconds + 250; List<IPEndPoint> now; lock (homes) now = homes.ToList(); foreach (var h in now) try { s.SendTo(q, h); } catch (SocketException) { } }
                try { EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n = s.ReceiveFrom(b, ref from); var a = Answer(b, n, mark); if (a != null) return a; } catch (SocketException) { }
            }
        } finally { s.ReceiveTimeout = old; } return null;
    }
}

// What the friend's side has measured on the way that is in use.
class Quality { public string Way = ""; public int Ping, Lost, Kbps = 0; }

// The line between the two programs: video, input and sound of one game in one stream of packets.
// The friend's side knows several ways to the host, tries them all the time and uses the best. The host answers where it was last asked from.
class Line : IDisposable
{
    // Where the host's Sunshine is. The tests, with both ends on one PC, move it aside.
    public static IPAddress Sunshine = IPAddress.Loopback;
    public const int Port = 47901; const byte Ping = 1, Pong = 2, Burst = 3, Fill = 4, Data = 16; const int Video = 0, Control = 1, Sound = 2, FillSize = 1100;

    public class Way
    {
        public string Name; public Socket Via; public IPEndPoint To; public long Heard; readonly double[] times = new double[64]; readonly long[] sent = new long[64]; int next; long opened; public int Replies; public long Opened { get { return opened; } }
        public int Begin(out long at) { lock (times) { int i = next++ & 63; times[i] = -1; sent[i] = at = Stopwatch.GetTimestamp(); return i; } }
        public void End(int i, long asked, long now) { lock (times) if (sent[i & 63] == asked && times[i & 63] < 0) { times[i & 63] = (now - asked) * 1000.0 / Stopwatch.Frequency; Replies++; if (opened == 0) opened = asked; } Heard = now; }

        // Of the last probes: the middle, the slow ones and how many were lost. Those still on their way do not count,
        // and neither do those from before the routers on both sides had opened the way.
        public bool Known(out double middle, out double slow, out double lost)
        {
            lock (times)
            {
                var now = Stopwatch.GetTimestamp(); var all = Enumerable.Range(0, 64).Where(i => sent[i] != 0 && sent[i] >= opened && now - sent[i] < Stopwatch.Frequency * 12L && (times[i] >= 0 || now - sent[i] > Stopwatch.Frequency)).Select(i => times[i]).ToList(); var good = all.Where(t => t >= 0).OrderBy(t => t).ToList(); middle = slow = 0; lost = 1;
                if (good.Count < 4) return false; middle = good[good.Count / 2]; slow = good[good.Count * 9 / 10]; lost = 1 - good.Count / (double)all.Count; return true;
            }
        }
        // Smaller is better, in milliseconds. A shaky way is worse than a slightly longer steady one.
        public double Price { get { double m, s, l; return Known(out m, out s, out l) ? m + 1.5 * (s - m) + 400 * l : double.MaxValue; } }
    }

    readonly bool host; readonly byte[] secret; readonly Action<string> note; readonly int port; readonly Socket[] inner = new Socket[3]; readonly EndPoint[] game = new EndPoint[3]; readonly Socket outer; readonly List<Way> ways = new List<Way>(); readonly Once once = new Once(); readonly Queue<KeyValuePair<long, byte[]>> again = new Queue<KeyValuePair<long, byte[]>>(); readonly AutoResetEvent more = new AutoResetEvent(false);
    long number; volatile bool over; volatile Way best; IPEndPoint asked; HashSet<IPAddress> friends = new HashSet<IPAddress>(); readonly object filling = new object(); int fillId, fillGot, fillTotal; long fillFirst, fillLast; double fillStart, fillLeast, fillEnd; long lastFresh, lastLost; public readonly Quality Now = new Quality(); volatile bool bursting;

#if NETCOREAPP
    static void timeBeginPeriod(int ms) { } static void timeEndPeriod(int ms) { } public static void StayAwake() { } // Linux keeps time well by itself
    static void Deaf(Socket s) { }
#else
    [DllImport("winmm")] static extern int timeBeginPeriod(int ms);
    [DllImport("winmm")] static extern int timeEndPeriod(int ms);
    [StructLayout(LayoutKind.Sequential)] struct Throttling { public uint Version, Control, State; }
    [DllImport("kernel32")] static extern bool SetProcessInformation(IntPtr process, int what, ref Throttling value, int size);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();

    // Windows slows down programs whose window is covered, and ours lies behind the game. Not this one, please: neither the processor nor the clock.
    public static void StayAwake() { const int PowerThrottling = 4; const uint Speed = 1, Clock = 4; var t = new Throttling { Version = 1, Control = Speed | Clock }; if (!SetProcessInformation(GetCurrentProcess(), PowerThrottling, ref t, 12)) { t.Control = Speed; SetProcessInformation(GetCurrentProcess(), PowerThrottling, ref t, 12); } }

    // Otherwise "nobody listens there yet" would break the socket.
    static void Deaf(Socket s) { const int NoResets = -1744830452; s.IOControl(NoResets, new byte[] { 0, 0, 0, 0 }, null); }
#endif

    public static Socket Open(IPAddress at, int port)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 4 << 20, SendBufferSize = 4 << 20 }; Deaf(s);
        try { s.Bind(new IPEndPoint(at, port)); return s; } catch { s.Dispose(); throw; }
    }

    // A socket that can be asked about its outside address before the line starts.
    public static Socket Outer(int port) { try { return Open(IPAddress.Any, port); } catch (SocketException) { if (port == 0) throw; return Open(IPAddress.Any, 0); } }

    // stream: the port of Sunshine. At the host the game is Sunshine itself, at the friend's it is Moonlight, which believes that Sunshine is here.
    public Line(bool host, byte[] secret, Socket outer, int stream, Action<string> note)
    {
        this.host = host; this.secret = secret; this.outer = outer; this.note = note; port = stream; try { for (int i = 0; i < 3; i++) { inner[i] = Open(IPAddress.Loopback, host ? 0 : stream + 9 + i); game[i] = host ? new IPEndPoint(Sunshine, stream + 9 + i) : null; } } catch { foreach (var s in inner) if (s != null) s.Dispose(); throw; }
        StayAwake(); timeBeginPeriod(1); Work(() => Hear(outer, null)); for (int i = 0; i < 3; i++) { int c = i; Work(() => FromGame(c)); } Work(Repeat);
    }

    void Work(ThreadStart what) { new Thread(() => { try { what(); } catch (ObjectDisposedException) { } catch (Exception e) { if (!over) note("line: " + e); } }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start(); }
    string Mine { get { return host ? "host" : "guest"; } } string Theirs { get { return host ? "guest" : "host"; } }
    ulong Next() { return (ulong)Interlocked.Increment(ref number); }

    // Host: where the friend may be. Knocking there opens the way in our own router. A little later than the friend does: a packet that comes to a PC
    // which has not sent anything yet makes the firewall there ask questions.
    public void Expect(IEnumerable<IPEndPoint> places)
    {
        var all = places.ToList(); lock (friends) friends = new HashSet<IPAddress>(all.Select(p => p.Address));
        Work(() => { Thread.Sleep(400); using (var s = new Sealer(secret, Mine)) for (int i = 0; i < 60 && !over; i++) { foreach (var p in all) { s.B[Sealer.Head] = 0; try { outer.SendTo(s.B, 0, s.Close(Next(), 40), SocketFlags.None, p); } catch (SocketException) { } } Thread.Sleep(i < 20 ? 100 : 1000); } });
    }

    // Friend: one more way to the host. via: null is the common socket
    public void Add(string name, Socket via, IPEndPoint to) { var w = new Way { Name = name, Via = via ?? outer, To = to }; lock (ways) ways.Add(w); if (via != null) Work(() => Hear(via, w)); }

    void Hear(Socket s, Way way)
    {
        using (var o = new Sealer(secret, Theirs)) using (var answer = new Sealer(secret, Mine))
            while (!over)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n; try { n = s.ReceiveFrom(o.B, 0, o.B.Length, SocketFlags.None, ref from); } catch (SocketException) { if (over) return; continue; }
                ulong no; int size = o.Open(n, out no); if (size < 1) continue; bool fresh; lock (once) fresh = once.New(no); if (!fresh) continue; var b = o.B; const int H = Sealer.Head; var kind = b[H]; var place = (IPEndPoint)from;
                if (kind >= Data && kind < Data + 3) { int c = kind - Data; if (host) asked = place; var to = game[c]; if (to != null) try { inner[c].SendTo(b, H + 1, size - 1, SocketFlags.None, to); } catch (SocketException) { } }
                else if (kind == Ping && host && size >= 20)
                {
                    // Way, its slot, the friend's clock; the last byte says that this is the way in use.
                    if (b[H + 11] == 1) asked = place; Buffer.BlockCopy(b, H, answer.B, H, 20); answer.B[H] = Pong; try { s.SendTo(answer.B, 0, answer.Close(Next(), 20), SocketFlags.None, place); } catch (SocketException) { }
                }
                else if (kind == Pong && !host && size >= 20) { Way w; lock (ways) w = b[H + 1] < ways.Count ? ways[b[H + 1]] : null; if (w != null) w.End(b[H + 2], BitConverter.ToInt64(b, H + 3), Stopwatch.GetTimestamp()); }
                else if (kind == Burst && host && size >= 8 && !bursting) { bursting = true; int kbps = BitConverter.ToInt32(b, H + 1), ms = BitConverter.ToUInt16(b, H + 5); var id = b[H + 7]; if (kbps < 100 || kbps > 100000 || ms > 1000) { bursting = false; continue; } Work(() => { try { Pour(kbps, ms, id, place); } finally { bursting = false; } }); }
                else if (kind == Fill && !host && size >= 14) Poured(b, H);
            }
    }

    // Host: the bitrate of the picture in kbit/s, 0 while it is not known. Sunshine throws out a whole frame at nearly a gigabit, and where a queue on the way is short
    // the end of it is lost: squares in the picture. So a frame is spread over a third of the time until the next one.
    public volatile int Picture; const double Spread = 3 * 1.35; // the picture with what is added to repair it

    // Everything the game says goes out at once, except for the picture, see above. Input and sound are small, so they are sent again a moment later: a lost packet is not even noticed.
    void FromGame(int c)
    {
        double due = 0; using (var s = new Sealer(secret, Mine))
            while (!over)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0); int n; try { n = inner[c].ReceiveFrom(s.B, Sealer.Head + 1, Sealer.Most - 1, SocketFlags.None, ref from); } catch (SocketException) { if (over) return; continue; }
                if (host && !from.Equals(game[c]) || !IPAddress.IsLoopback(((IPEndPoint)from).Address)) continue; if (!host) game[c] = from; s.B[Sealer.Head] = (byte)(Data + c); int size = s.Close(Next(), n + 1); bool gone = Out(s.B, size);
                if (c == Video && host && Picture > 0)
                {
                    // Two frames waiting mean that the picture is larger than was said: then holding it back would only make it late.
                    double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; due = Math.Max(due, now) + (size + 28) * 8 / (Picture * Spread); if (due - now > 1) { if (inner[c].Available > Picture * 4) due = now; else Thread.Sleep(1); }
                }
                if (!gone || c == Video) continue;
                var copy = new byte[size]; Buffer.BlockCopy(s.B, 0, copy, 0, size); lock (again) if (again.Count < 2000) again.Enqueue(new KeyValuePair<long, byte[]>(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 8 / 1000, copy)); more.Set();
            }
    }

    bool Out(byte[] b, int size) { try { if (host) { var to = asked; if (to == null) return false; outer.SendTo(b, 0, size, SocketFlags.None, to); } else { var w = best; if (w == null) return false; w.Via.SendTo(b, 0, size, SocketFlags.None, w.To); } return true; } catch (SocketException) { return false; } }

    void Repeat() { while (!over) { byte[] b = null; long left = long.MaxValue; lock (again) if (again.Count > 0) { left = again.Peek().Key - Stopwatch.GetTimestamp(); if (left <= 0) b = again.Dequeue().Value; } if (b != null) Out(b, b.Length); else more.WaitOne(left == long.MaxValue ? 200 : (int)Math.Max(1, left * 1000 / Stopwatch.Frequency)); } }

    void Probe(Sealer s, int i) { Way w; lock (ways) w = ways[i]; const int H = Sealer.Head; s.B[H] = Ping; s.B[H + 1] = (byte)i; long at; int slot = w.Begin(out at); s.B[H + 2] = (byte)slot; Buffer.BlockCopy(BitConverter.GetBytes(at), 0, s.B, H + 3, 8); s.B[H + 11] = (byte)(w == best ? 1 : 0); try { w.Via.SendTo(s.B, 0, s.Close(Next(), 20), SocketFlags.None, w.To); } catch (SocketException) { } }

    public Way Best { get { return best; } }

    // Of two ways that are as good as equal, the one that is known already is better.
    static bool Close(Way w, Way top) { return w.Price <= top.Price * 1.15 + 3; }

    // Enough is known when the way that was best last time is best again, or when nothing new has opened for a while.
    bool Clear(string hope, long began)
    {
        List<Way> all; lock (ways) all = ways.ToList(); var top = all.Where(w => w.Replies >= 8).OrderBy(w => w.Price).FirstOrDefault(); if (top == null || top.Price == double.MaxValue) return false; if (all.Any(w => w.Name == hope && w.Replies >= 8 && Close(w, top))) return true;
        var now = Stopwatch.GetTimestamp(); return now - began > Stopwatch.Frequency * 95L / 100 && all.All(w => w.Opened == 0 || w.Replies >= 8);
    }

    // Tries every way for a while and takes the best. hope: the one that was best last time. false: the host was not reached on any of them
    public bool Choose(int ms, string hope = null)
    {
        int n; lock (ways) n = ways.Count; using (var s = new Sealer(secret, Mine)) { var clock = Stopwatch.StartNew(); var began = Stopwatch.GetTimestamp(); while (clock.ElapsedMilliseconds < ms && !over && !Clear(hope, began)) { for (int i = 0; i < n; i++) Probe(s, i); Thread.Sleep(40); } if (clock.ElapsedMilliseconds >= ms) Thread.Sleep(150); }
        List<Way> all; lock (ways) all = ways.ToList(); foreach (var w in all) { double m, sl, l; note(w.Name + ": " + (w.Known(out m, out sl, out l) ? m.ToString("0") + " ms, slow ones " + sl.ToString("0") + ", lost " + (l * 100).ToString("0") + "%" : "no way")); }
        var good = all.Where(w => w.Price < double.MaxValue).OrderBy(w => w.Price).FirstOrDefault(); if (good == null) return false; best = all.FirstOrDefault(w => w.Name == hope && w.Price < double.MaxValue && Close(w, good)) ?? good; note("taken: " + best.Name); Work(Watch1); return true;
    }

    // While playing: the way in use is tried four times a second, the others once. When it falls silent, the next best takes over.
    void Watch1()
    {
        using (var s = new Sealer(secret, Mine))
        {
            lock (once) { lastFresh = once.Fresh; lastLost = once.Lost; } long better = 0; for (int tick = 0; !over; tick++)
            {
                List<Way> all; lock (ways) all = ways.ToList(); for (int i = 0; i < all.Count; i++) if (all[i] == best || tick % 4 == 0) Probe(s, i); Thread.Sleep(250); var now = Stopwatch.GetTimestamp(); var w = best; var silent = now - w.Heard > Stopwatch.Frequency * 3 / 2; var other = all.Where(x => x != w && now - x.Heard < Stopwatch.Frequency * 5 / 2).OrderBy(x => x.Price).FirstOrDefault();
                if (other != null && other.Price < double.MaxValue) { if (silent) { note(w.Name + " fell silent, going on " + other.Name); best = other; better = 0; } else if (other.Price < w.Price * 0.75 - 5) { if (better == 0) better = now; else if (now - better > Stopwatch.Frequency * 8) { note(other.Name + " has become better than " + w.Name); best = other; better = 0; } } else better = 0; }
                if (tick % 4 != 3) continue; double m, sl, l; best.Known(out m, out sl, out l); long f, x1; lock (once) { f = once.Fresh; x1 = once.Lost; } long df = f - lastFresh, dl = Math.Max(0, x1 - lastLost); lastFresh = f; lastLost = x1; lock (Now) { Now.Way = best.Name; Now.Ping = (int)m; Now.Lost = df + dl < 50 ? (int)(l * 100) : (int)(dl * 100 / (df + dl)); }
            }
        }
    }

    // How much gets through: the host pours for a moment, more and more, until packets are lost or begin to queue up. Returns kbit/s.
    public int Measure(int most)
    {
        int good = 0; double usual = -1; using (var s = new Sealer(secret, Mine))
            foreach (var kbps in new[] { 3000, 6000, 12000, 20000, 35000, 60000 })
            {
                if (over) break; const int Ms = 350, H = Sealer.Head; lock (filling) { fillId = (fillId + 1) & 255; fillGot = fillTotal = 0; fillFirst = 0; } s.B[H] = Burst; Buffer.BlockCopy(BitConverter.GetBytes(kbps), 0, s.B, H + 1, 4); Buffer.BlockCopy(BitConverter.GetBytes((ushort)Ms), 0, s.B, H + 5, 2); s.B[H + 7] = (byte)fillId; int size = s.Close(Next(), 8); var copy = s.B.Take(size).ToArray(); Out(copy, size); Thread.Sleep(15); Out(copy, size);
                double p, sl, l; var w = best; w.Known(out p, out sl, out l); Thread.Sleep(Ms + (int)Math.Min(600, sl + 60)); int got, total; double queue, span; lock (filling) { got = fillGot; total = fillTotal; queue = fillEnd - fillLeast; span = (fillLast - fillFirst) * 1000.0 / Stopwatch.Frequency; }
                double lost = total == 0 ? 1 : 1 - got / (double)total; int real = got < 2 || span < 1 ? 0 : (int)(got * FillSize * 8 / Math.Max(span, Ms * 0.8)); note("poured " + kbps + ": came " + real + " kbit/s, lost " + (lost * 100).ToString("0") + "%, queue " + queue.ToString("0") + " ms"); // A bad line loses a few packets at any speed. That is not a sign of too much; a queue is, or losses well above the usual ones.
                bool full = queue > 45 || lost > (usual < 0 ? 0.25 : 0.05 + 1.5 * usual); if (usual < 0) usual = lost; if (full) { good = Math.Max(good, Math.Min(real, kbps)); break; } good = kbps; if (good >= most * 1.4) break; Thread.Sleep(60);
            }
        return good;
    }

    void Pour(int kbps, int ms, byte id, IPEndPoint to)
    {
        using (var s = new Sealer(secret, Mine)) { int total = Math.Max(4, (int)((long)kbps * ms / 8 / FillSize)); var clock = Stopwatch.StartNew(); const int H = Sealer.Head; for (int i = 0; i < total && !over; i++) { double due = (double)i * ms / total; while (clock.Elapsed.TotalMilliseconds < due) if (due - clock.Elapsed.TotalMilliseconds > 2) Thread.Sleep(1); else Thread.SpinWait(200); s.B[H] = Fill; s.B[H + 1] = id; Buffer.BlockCopy(BitConverter.GetBytes(i), 0, s.B, H + 2, 4); Buffer.BlockCopy(BitConverter.GetBytes(total), 0, s.B, H + 6, 4); Buffer.BlockCopy(BitConverter.GetBytes((float)clock.Elapsed.TotalMilliseconds), 0, s.B, H + 10, 4); try { outer.SendTo(s.B, 0, s.Close(Next(), FillSize), SocketFlags.None, to); } catch (SocketException) { } } }
    }

    void Poured(byte[] b, int h)
    {
        var now = Stopwatch.GetTimestamp(); lock (filling) { if (b[h + 1] != fillId) return; fillTotal = BitConverter.ToInt32(b, h + 6); double sent = BitConverter.ToSingle(b, h + 10); if (fillGot == 0) { fillFirst = now; fillStart = sent; fillLeast = fillEnd = 0; }
            // How much later than its pace a packet came: that is the queue growing somewhere on the way.
            double late = (now - fillFirst) * 1000.0 / Stopwatch.Frequency - (sent - fillStart); fillLeast = Math.Min(fillLeast, late); fillEnd = fillEnd * 0.8 + late * 0.2; fillLast = now; fillGot++; }
    }

    public bool Alive { get { var w = best; return w != null && Stopwatch.GetTimestamp() - w.Heard < Stopwatch.Frequency * 6L; } }
    public bool Friend(IPAddress a) { lock (friends) return friends.Contains(a); }
    public void Dispose() { if (over) return; over = true; timeEndPeriod(1); more.Set(); outer.Dispose(); foreach (var s in inner) s.Dispose(); lock (ways) foreach (var w in ways) if (w.Via != outer) w.Via.Dispose(); }
}

// What picture fits into the friend's internet.
static class Tune
{
    // through: what was measured, kbit/s; most: what the owner allows. Sound, repeats and a third of the way for bad moments have to fit in as well.
    public static int Bitrate(int through, int most) { return Math.Max(1500, Math.Min(most, (int)(through * 0.58) - 300)); }

    // More than this nobody sees, but far away it is more to lose. In the same home there is room for everything.
    public static int Enough(int kbps, int height, int fps, int ping) { return ping < 12 ? kbps : Math.Min(kbps, (height > 1080 ? 45000 : height > 720 ? 30000 : 18000) * (fps > 60 ? 3 : 2) / 2); }

    // One second of play: how bad was it? Ten together mean that the picture is too much for the way. A lost packet now and then is repaired and does not count.
    public static int Bad(int lost, int ping, int usual) { return lost >= 7 || ping > usual * 2 + 80 ? 2 : lost >= 3 ? 1 : -1; }

    // A smaller sharp picture looks better than a big one that falls apart, and a steady one plays better than both.
    public static void Picture(int kbps, ref int width, ref int height, ref int fps)
    {
        int most = kbps >= 16000 ? 100000 : kbps >= 8500 ? 1080 : kbps >= 2500 ? 720 : 480; if (height > most) { width = (int)((long)width * most / height) + 1 & ~1; height = most; } if (kbps < 4200 && fps > 30) fps = 30;
    }
}
