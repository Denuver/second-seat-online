using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

class Refused : Exception { public Refused(string why) : base(why) { } }

// The friend's end of the line. See Handshake.cs.
class Caller : IDisposable
{
    readonly TcpClient wire = new TcpClient(); SslStream line; public string Welcome;

    public Caller(IPAddress host, int port, string password)
    {
        try
        {
            var going = wire.BeginConnect(host, port, null, null); if (!going.AsyncWaitHandle.WaitOne(6000)) throw new Refused("Компьютер с таким ID не отвечает. Второе место открыто? Вы в одной сети?"); wire.EndConnect(going);
            wire.NoDelay = true; wire.ReceiveTimeout = wire.SendTimeout = 15000;
            // Any certificate is accepted here, because the password proof below covers it: a stranger's certificate fails there.
            line = new SslStream(wire.GetStream(), false, (s, c, chain, errors) => true); line.AuthenticateAsClient("second-seat", null, SslProtocols.Tls12, false);
            var paper = line.RemoteCertificate.GetRawCertData(); var ours = Handshake.Random(Handshake.Size); line.Write(ours); line.Flush();
            var salt = Handshake.Take(line, Handshake.Size); var theirs = Handshake.Take(line, Handshake.Size); var key = Handshake.Key(password, salt);
            line.Write(Handshake.Proof(key, "guest", ours, theirs, paper)); line.Flush();
            var answer = Handshake.Hear(line); if (answer == "busy") throw new Refused("Сейчас уже играет кто-то другой."); if (answer != "yes") throw new Refused("Неверный пароль.");
            if (!Handshake.Same(Handshake.Take(line, Handshake.Size), Handshake.Proof(key, "host", ours, theirs, paper))) throw new Refused("Это не тот компьютер: он не знает пароля.");
            wire.ReceiveTimeout = 45000; Welcome = Handshake.Hear(line); if (Welcome == null) throw new IOException("the line dropped");
        }
        catch (Refused) { Dispose(); throw; }
        catch (Exception e) { Dispose(); if (e is SocketException || e is IOException || e is AuthenticationException || e is ObjectDisposedException) throw new Refused("Не получилось подключиться. После пяти неверных паролей нужно подождать пять минут."); throw; }
    }

    // One question at a time: the answers come in the same order.
    public string Ask(string what) { lock (wire) { Handshake.Say(line, what); return Handshake.Hear(line); } }
    // The new version of this program and its signature. null: the host has none
    public byte[][] Program()
    {
        lock (wire) { Handshake.Say(line, "program"); var m = System.Text.RegularExpressions.Regex.Match(Handshake.Hear(line) ?? "", @"\Aprogram (\d{4,8}) ([A-Za-z0-9+/=]{80,100})\z"); int size; if (!m.Success || (size = int.Parse(m.Groups[1].Value)) > 20000000) return null; return new[] { Handshake.Take(line, size), Convert.FromBase64String(m.Groups[2].Value) }; }
    }

    public void Dispose() { if (line != null) line.Dispose(); wire.Close(); }
}
