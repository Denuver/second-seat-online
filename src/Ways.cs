using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

// The addresses of this PC and the host's end of the line. The same for the host on Windows and on Linux.
static class Net
{
    static readonly string[] Tunnels = { "Tailscale", "Radmin", "ZeroTier", "Hamachi" };

    static uint Number(IPAddress a) { var b = a.GetAddressBytes(); return (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3]; }
    static string Text(uint a) { return (a >> 24) + "." + (a >> 16 & 255) + "." + (a >> 8 & 255) + "." + (a & 255); }

    public static List<KeyValuePair<string, IPAddress>> Addresses()
    {
        var found = new List<KeyValuePair<string, IPAddress>>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            var about = n.GetIPProperties(); var tunnel = Tunnels.FirstOrDefault(t => (n.Name + " " + n.Description).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) ?? (n.Name.Length == 10 && n.Name.StartsWith("zt") ? "ZeroTier" : null);
            if (tunnel == null && !about.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
            foreach (var a in about.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))) found.Add(new KeyValuePair<string, IPAddress>(tunnel ?? "Домашняя сеть", a.Address));
        }
        return found.OrderBy(f => f.Key == "Домашняя сеть" ? 0 : 1).ToList();
    }

    // The networks this PC is in, except those that are the whole internet or one address.
    public static List<string> Networks()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength >= 8 && a.PrefixLength < 32)
            .Select(a => Text(Number(a.Address) & uint.MaxValue << 32 - a.PrefixLength) + "/" + a.PrefixLength).Distinct().ToList();
    }

    // Every address of this PC, each as a network of one.
    public static List<string> Own()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address + "/32").Distinct().ToList();
    }

    // At home IPv6 addresses are often public ones, so the devices next to us are known only by the first half of our own address.
    public static List<string> Networks6()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal && !IPAddress.IsLoopback(a.Address))
            .Select(a => { var b = a.Address.GetAddressBytes(); for (int i = 8; i < 16; i++) b[i] = 0; return new IPAddress(b) + "/64"; }).Distinct().ToList();
    }

    public static bool Busy(int port) { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port); }

    // Places a guest names for the line. Only real addresses of the internet: the host must not knock on doors at home, or anywhere else, on a stranger's word.
    public static List<IPEndPoint> Outside(string places)
    {
        var found = new List<IPEndPoint>(); foreach (var p in (places ?? "").Split(',').Take(3)) { var two = p.Split(':'); IPAddress a; int port; if (two.Length != 2 || two[0].Count(c => c == '.') != 3 || !IPAddress.TryParse(two[0], out a) || a.AddressFamily != AddressFamily.InterNetwork || !int.TryParse(two[1], out port) || port < 1024 || port > 65535) continue; uint n = Number(a); Func<string, int, bool> within = (net, size) => (n ^ Number(IPAddress.Parse(net))) >> 32 - size == 0;
            if (within("0.0.0.0", 8) || within("10.0.0.0", 8) || within("100.64.0.0", 10) || within("127.0.0.0", 8) || within("169.254.0.0", 16) || within("172.16.0.0", 12) || within("192.168.0.0", 16) || within("192.0.0.0", 24) || n >= 0xe0000000 || Networks().Any(x => within(x.Split('/')[0], int.Parse(x.Split('/')[1])))) continue; found.Add(new IPEndPoint(a, port)); } return found;
    }

    // Is the way to the router a radio?
    public static bool Wireless { get { return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))); } }

    // The given networks without one address, the way Windows Firewall wants it: "a-b,c-d".
    public static string Without(IEnumerable<string> networks, IPAddress hole)
    {
        var parts = new List<string>();
        foreach (var n in networks)
        {
            var two = n.Split('/'); var size = int.Parse(two[1]); uint first = Number(IPAddress.Parse(two[0])), last = first | (size == 32 ? 0 : uint.MaxValue >> size);
            var h = hole == null || hole.AddressFamily != AddressFamily.InterNetwork ? (uint?)null : Number(hole);
            if (h == null || h < first || h > last) { parts.Add(Text(first) + "-" + Text(last)); continue; }
            if (h > first) parts.Add(Text(first) + "-" + Text(h.Value - 1)); if (h < last) parts.Add(Text(h.Value + 1) + "-" + Text(last));
        }
        return string.Join(",", parts);
    }
}

// The host's end of the line. The guest has already proved the password when it asks here.
class LineHost
{
    readonly RemoteConfig c; readonly Action<IPAddress, IEnumerable<IPAddress>> let; readonly Action<string> note; readonly object one = new object(); Line line; public volatile Quality How;
    public Func<Socket, IPEndPoint> Outside = s => Stun.Ask(s, Stun.Servers, 1500); public Func<string, List<IPEndPoint>> Places = Net.Outside; public int Port = Line.Port;

    public LineHost(RemoteConfig c, Action<IPAddress, IEnumerable<IPAddress>> let, Action<string> note) { this.c = c; this.let = let; this.note = note; }
    public void Cut() { lock (one) { if (line != null) line.Dispose(); line = null; How = null; } }

    // "line <where the guest may be>" is answered with a key and our own address; ". <ping> <lost> <kbit/s> <way>" is how the guest is doing.
    public string Answer(IPAddress who, string said)
    {
        var how = System.Text.RegularExpressions.Regex.Match(said, @"\A\. (\d{1,5}) (\d{1,3}) (\d{1,6}) ([А-Яа-яёЁA-Za-z, ]{1,40})\z"); if (how.Success) { var l = line; if (l != null) l.Picture = int.Parse(how.Groups[3].Value); How = new Quality { Ping = int.Parse(how.Groups[1].Value), Lost = int.Parse(how.Groups[2].Value), Kbps = int.Parse(how.Groups[3].Value), Way = how.Groups[4].Value }; return null; } if (!said.StartsWith("line ")) return null;
        lock (one)
        {
            Cut(); Socket outer = null; try
            {
                var places = c.direct ? Places(said.Substring(5)) : new List<IPEndPoint>(); outer = Line.Outer(Port); var seen = c.direct ? Outside(outer) : null; var secret = Handshake.Random(32); var port = ((IPEndPoint)outer.LocalEndPoint).Port;
                line = new Line(true, secret, outer, c.port, note); outer = null; let(who, places.Select(p => p.Address)); line.Expect(places); note("line for " + who + ", " + places.Count + " more places, " + (seen == null ? "no address of our own" : "own address known")); return "line " + Convert.ToBase64String(secret) + " " + port + " " + (seen == null ? "none" : seen.ToString());
            }
            catch (Exception e) { note("no line: " + e.Message); if (outer != null) outer.Dispose(); Cut(); return "noline"; }
        }
    }
}
