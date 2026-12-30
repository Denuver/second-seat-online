using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

// The ports Moonlight knocks at. They lead to Wolf for one address only: that of the guest who has shown the password. On Windows the firewall does this;
// here nothing of the system has to be changed for it.
class Gates : IDisposable
{
    readonly Func<IPAddress> guest; readonly IPAddress ear; readonly List<IDisposable> all = new List<IDisposable>(); readonly HashSet<TcpClient> open = new HashSet<TcpClient>(); volatile bool over;

    public Gates(IPAddress ear, int port, int shift, Func<IPAddress> guest)
    {
        this.guest = guest; this.ear = ear; try { foreach (var p in new[] { port - 5, port, port + 21 }) Lane(p, p + shift); for (int i = 9; i < 12; i++) Stream(port + i, port + i + shift); } catch (SocketException e) { Dispose(); throw new Trouble("Порты Moonlight заняты другой программой. Если это ваш собственный Sunshine, закройте его. " + e.Message); }
    }

    void Lane(int port, int to)
    {
        var l = new TcpListener(ear, port); l.Start(); all.Add(l); new Thread(() =>
        {
            while (!over)
            {
                TcpClient near; try { near = l.AcceptTcpClient(); } catch (SocketException) { if (over) return; Thread.Sleep(50); continue; } catch (ObjectDisposedException) { return; } catch (InvalidOperationException) { return; }
                IPAddress who; try { who = ((IPEndPoint)near.Client.RemoteEndPoint).Address; } catch (Exception) { near.Close(); continue; } if (!who.Equals(guest())) { near.Close(); continue; } lock (open) open.Add(near);
                new Thread(() => { var far = new TcpClient(); try { far.Connect(IPAddress.Loopback, to); near.NoDelay = far.NoDelay = true; var back = new Thread(() => Copy(far, near)) { IsBackground = true }; back.Start(); Copy(near, far); back.Join(); } catch (SocketException) { } catch (ObjectDisposedException) { } finally { lock (open) open.Remove(near); near.Close(); far.Close(); } }) { IsBackground = true }.Start();
            }
        }) { IsBackground = true }.Start();
    }

    static void Copy(TcpClient from, TcpClient to) { try { from.GetStream().CopyTo(to.GetStream()); } catch (IOException) { } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } try { to.Client.Shutdown(SocketShutdown.Send); } catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is NullReferenceException) { } }

    // Only for a friend whose program has found no line of its own; usually nothing comes here.
    void Stream(int port, int to)
    {
        var outer = Line.Open(ear, port); all.Add(outer); var inner = Line.Open(IPAddress.Loopback, 0); all.Add(inner); var wolf = new IPEndPoint(IPAddress.Loopback, to); IPEndPoint last = null;
        Action<Socket, Action<byte[], int, IPEndPoint>> each = (s, what) => new Thread(() => { var b = new byte[2048]; while (!over) { EndPoint f = new IPEndPoint(IPAddress.Any, 0); try { int n = s.ReceiveFrom(b, ref f); what(b, n, (IPEndPoint)f); } catch (SocketException) { } catch (ObjectDisposedException) { return; } } }) { IsBackground = true }.Start();
        each(outer, (b, n, from) => { if (!from.Address.Equals(guest())) return; Volatile.Write(ref last, from); inner.SendTo(b, 0, n, SocketFlags.None, wolf); }); each(inner, (b, n, from) => { var who = Volatile.Read(ref last); if (from.Equals(wolf) && who != null && who.Address.Equals(guest())) outer.SendTo(b, 0, n, SocketFlags.None, who); });
    }

    // The guest has gone: what they still had open goes, too.
    public void Shut() { lock (open) foreach (var c in open.ToList()) c.Close(); }
    public void Dispose() { over = true; foreach (var d in all) d.Dispose(); Shut(); }
}
