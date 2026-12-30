using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// Shared by the service and by the friend's program.
// The ID is only the address of this PC with a check digit, it is not a secret. The password is the secret, and it never travels:
// both sides prove that they know it. The proof covers the TLS certificate, so nobody in the middle can pass it on.
static class SeatId
{
    public static string Of(IPAddress address)
    {
        var b = address.GetAddressBytes(); if (b.Length != 4) throw new ArgumentException("IPv4 only");
        var digits = ((uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3]).ToString("D10"); digits += Luhn(digits);
        return digits.Substring(0, 3) + " " + digits.Substring(3, 3) + " " + digits.Substring(6, 3) + " " + digits.Substring(9);
    }

    // null: a typing mistake
    public static IPAddress Address(string id)
    {
        var digits = new string((id ?? "").Where(c => c >= '0' && c <= '9').ToArray()); ulong value;
        if (digits.Length != 11 || (id ?? "").Any(c => !(c >= '0' && c <= '9') && c != ' ' && c != '-') || Luhn(digits.Substring(0, 10)) != digits.Substring(10)) return null;
        if (!ulong.TryParse(digits.Substring(0, 10), out value) || value > uint.MaxValue) return null;
        return new IPAddress(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });
    }

    static string Luhn(string digits)
    {
        int sum = 0; for (int i = 0; i < digits.Length; i++) { int d = digits[digits.Length - 1 - i] - '0'; if (i % 2 == 0) { d *= 2; if (d > 9) d -= 9; } sum += d; }
        return ((10 - sum % 10) % 10).ToString();
    }
}

static class Handshake
{
    public static int Door = 47900; /* only the tests use another one, when a seat is open */ public const int Size = 32, Rounds = 200000;
    const string Letters = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // 32 of them, without 0 O 1 I

    // 12 letters of 5 bits: 60 bits, so a recorded proof cannot be guessed offline.
    public static string NewPassword()
    {
        var raw = Random(12); var p = new string(raw.Select(b => Letters[b & 31]).ToArray()); return p.Substring(0, 4) + "-" + p.Substring(4, 4) + "-" + p.Substring(8);
    }

    public static byte[] Random(int size) { var b = new byte[size]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }

    static string Plain(string password) { return new string((password ?? "").ToUpperInvariant().Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()); }

#if NETCOREAPP
    public static byte[] Key(string password, byte[] salt) { return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Plain(password)), salt, Rounds, HashAlgorithmName.SHA256, Size); }
#else
    [DllImport("bcrypt", CharSet = CharSet.Unicode)] static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string id, string by, int flags);
    [DllImport("bcrypt")] static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);
    [DllImport("bcrypt")] static extern int BCryptDeriveKeyPBKDF2(IntPtr algorithm, byte[] password, int size, byte[] salt, int saltSize, ulong rounds, byte[] key, int keySize, int flags);

    // The same sum twelve times faster than .NET does it.
    public static byte[] Key(string password, byte[] salt)
    {
        const int WithKey = 8; var p = Encoding.UTF8.GetBytes(Plain(password)); var k = new byte[Size]; IntPtr a; if (BCryptOpenAlgorithmProvider(out a, "SHA256", null, WithKey) != 0) return Slow(password, salt); try { return BCryptDeriveKeyPBKDF2(a, p, p.Length, salt, salt.Length, Rounds, k, Size, 0) == 0 ? k : Slow(password, salt); } finally { BCryptCloseAlgorithmProvider(a, 0); }
    }

    public static byte[] Slow(string password, byte[] salt) { using (var k = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(Plain(password)), salt, Rounds, HashAlgorithmName.SHA256)) return k.GetBytes(Size); }
#endif

    public static byte[] Proof(byte[] key, string side, byte[] guest, byte[] host, byte[] certificate)
    {
        using (var sha = SHA256.Create()) using (var mac = new HMACSHA256(key))
            return mac.ComputeHash(Encoding.ASCII.GetBytes("second-seat/1/" + side + "/").Concat(guest).Concat(host).Concat(sha.ComputeHash(certificate)).ToArray());
    }

    public static string Seal(byte[] certificate) { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(certificate).Select(b => b.ToString("x2"))); }

    public static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i]; return d == 0; }

    public static byte[] Take(Stream from, int size)
    {
        var b = new byte[size]; for (int at = 0; at < size;) { int n = from.Read(b, at, size - at); if (n <= 0) throw new EndOfStreamException(); at += n; } return b;
    }

    public static void Say(Stream to, string line) { var b = Encoding.UTF8.GetBytes(line.Replace("\n", " ") + "\n"); to.Write(b, 0, b.Length); to.Flush(); }

    // null: the other side has gone. Lines are short on purpose: nobody can make us remember megabytes.
    public static string Hear(Stream from)
    {
        var b = new byte[2048]; int n = 0;
        while (true) { int c = from.ReadByte(); if (c < 0) return null; if (c == '\n') return Encoding.UTF8.GetString(b, 0, n); if (n == b.Length) throw new InvalidDataException("line too long"); b[n++] = (byte)c; }
    }
}
