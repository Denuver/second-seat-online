using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

enum Phase { Closed, Opening, Open, Closing, Failed }

class Board
{
    string line = Phase.Closed + "|", more = ""; long version = 1, later;

    public void Show(Phase phase, string text) { lock (this) { line = phase + "|" + text.Replace('\r', ' ').Replace('\n', ' '); version++; Monitor.PulseAll(this); } }

    // A second kind of line, "+{json}": what the panel shows about the friend.
    public void Tell(string json) { lock (this) { if (json == more) return; more = json; later++; Monitor.PulseAll(this); } }

    public string Next(ref long seen, ref long told, int wait)
    {
        lock (this)
        {
            if (seen == version && told == later) Monitor.Wait(this, wait);
            if (seen != version) { seen = version; return line; } if (told != later) { told = later; return "+" + more; } return null;
        }
    }
}

static class Pipes
{
    [DllImport("kernel32", SetLastError = true)] static extern bool GetNamedPipeClientSessionId(IntPtr pipe, out uint session);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint process);

    public static NamedPipeServerStream Create(string name, SecurityIdentifier owner)
    {
        var who = new PipeSecurity();
        who.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        who.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        who.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return new NamedPipeServerStream(name, PipeDirection.InOut, 32, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, who);
    }

    public static uint SessionOf(NamedPipeServerStream pipe) { uint id; return GetNamedPipeClientSessionId(pipe.SafePipeHandle.DangerousGetHandle(), out id) ? id : 0; }
    public static uint ProcessOf(NamedPipeServerStream pipe) { uint id; return GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out id) ? id : 0; }
    [DllImport("kernel32", SetLastError = true)] static extern bool GetNamedPipeServerSessionId(IntPtr pipe, out uint session);

    // While the service is not running, anybody could open a pipe with its name. The real one lives in session 0, where people cannot start programs.
    public static NamedPipeClientStream ToService(int wait)
    {
        var pipe = new NamedPipeClientStream(".", SeatDoor.Name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous); uint session;
        try { pipe.Connect(wait); if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle.DangerousGetHandle(), out session) || session != 0) throw new IOException("Another program answered instead of the service"); return pipe; } catch { pipe.Dispose(); throw; }
    }

    public static StreamReader Reader(Stream pipe) { return new StreamReader(pipe, new UTF8Encoding(false)); }
    public static StreamWriter Writer(Stream pipe) { return new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true }; }
}

class SeatDoor
{
    public const string Name = "seat";
    readonly SecurityIdentifier owner; readonly Board board; readonly Action<string, uint> command;

    public SeatDoor(SecurityIdentifier owner, Board board, Action<string, uint> command)
    {
        this.owner = owner; this.board = board; this.command = command; new Thread(Listen) { IsBackground = true }.Start();
    }

    void Listen()
    {
        while (true)
        {
            NamedPipeServerStream pipe = null;
            try { pipe = Pipes.Create(Name, owner); pipe.WaitForConnection(); var guest = pipe; new Thread(() => Serve(guest)) { IsBackground = true }.Start(); }
            catch (IOException) { if (pipe != null) pipe.Dispose(); Thread.Sleep(200); }
        }
    }

    void Serve(NamedPipeServerStream pipe)
    {
        var session = Pipes.SessionOf(pipe); var gone = false; long seen = 0, told = 0;
        new Thread(() =>
        {
            try { string line; var from = Pipes.Reader(pipe); while ((line = from.ReadLine()) != null) command(line, session); }
            catch (IOException) { } catch (ObjectDisposedException) { }
            Volatile.Write(ref gone, true);
        }) { IsBackground = true }.Start();
        try { using (pipe) { var to = Pipes.Writer(pipe); while (!Volatile.Read(ref gone)) { var line = board.Next(ref seen, ref told, 1000); if (line != null) to.WriteLine(line); } } }
        catch (IOException) { } catch (ObjectDisposedException) { }
    }
}
