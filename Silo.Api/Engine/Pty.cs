// Pty.cs - API: a pseudo-terminal for the web shell.
//
// A shell only behaves like a real terminal (prompt, line editing, Ctrl+C,
// colors, vi, top...) when its stdin/stdout are a terminal. A pty is a pair:
// the "slave" side (/dev/pts/N) is what the shell sees as its terminal, and
// the "master" side is a file descriptor this process reads the shell's
// output from and writes the user's keys to.
//
// Only the master is opened here (posix_openpt). The slave is opened by the
// bash process that runs shell.sh (see Container.OpenShell), so .NET never
// forks: same rule as the rest of the engine.
using System.Runtime.InteropServices;

namespace Silo;

public sealed class Pty : IDisposable
{
    private const int O_RDWR = 0x2;
    private const int O_NOCTTY = 0x100;
    private const int F_SETFD = 2;
    private const int FD_CLOEXEC = 1;
    private const ulong TIOCSWINSZ = 0x5414;
    private const int EINTR = 4;
    private const int EIO = 5;

    private int _fd;

    /// <summary>The slave's path, e.g. /dev/pts/3. The shell's terminal.</summary>
    public string SlavePath { get; }

    public Pty(ushort cols, ushort rows)
    {
        _fd = posix_openpt(O_RDWR | O_NOCTTY);
        if (_fd < 0) throw Error("posix_openpt");
        try
        {
            // Close-on-exec: child processes must not inherit the master, or
            // the pty would stay open after the shell exits.
            if (fcntl(_fd, F_SETFD, FD_CLOEXEC) < 0) throw Error("fcntl");
            if (grantpt(_fd) < 0) throw Error("grantpt");
            if (unlockpt(_fd) < 0) throw Error("unlockpt");
            var name = new byte[128];
            int err = ptsname_r(_fd, name, (nuint)name.Length);
            if (err != 0) throw new IOException($"ptsname_r failed (errno {err})");
            SlavePath = System.Text.Encoding.ASCII.GetString(name, 0, Array.IndexOf(name, (byte)0));
            Resize(cols, rows);
        }
        catch
        {
            close(_fd);
            throw;
        }
    }

    /// <summary>Tells the shell the terminal's size (it gets SIGWINCH).</summary>
    public void Resize(ushort cols, ushort rows)
    {
        var size = new WinSize { Rows = Math.Max(rows, (ushort)1), Cols = Math.Max(cols, (ushort)1) };
        if (ioctl(_fd, TIOCSWINSZ, ref size) < 0) throw Error("ioctl(TIOCSWINSZ)");
    }

    /// <summary>
    /// Blocks until the shell writes something. Returns 0 once every process
    /// holding the slave has exited (the kernel then answers EIO).
    /// </summary>
    public int Read(byte[] buffer)
    {
        while (true)
        {
            nint n = read(_fd, buffer, buffer.Length);
            if (n >= 0) return (int)n;
            int errno = Marshal.GetLastPInvokeError();
            if (errno == EINTR) continue;
            if (errno == EIO) return 0;
            throw new IOException($"read from pty failed (errno {errno})");
        }
    }

    /// <summary>Sends the user's keys to the shell.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        byte[] buffer = data.ToArray();
        int offset = 0;
        while (offset < buffer.Length)
        {
            nint n = write(_fd, buffer[offset..], buffer.Length - offset);
            if (n < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (errno == EINTR) continue;
                throw new IOException($"write to pty failed (errno {errno})");
            }
            offset += (int)n;
        }
    }

    public void Dispose()
    {
        int fd = Interlocked.Exchange(ref _fd, -1);
        if (fd >= 0) close(fd);
    }

    private static IOException Error(string call) =>
        new($"{call} failed (errno {Marshal.GetLastPInvokeError()})");

    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize
    {
        public ushort Rows;
        public ushort Cols;
        public ushort XPixel;
        public ushort YPixel;
    }

    // glibc. "libc.so.6", not "libc": libc.so is often a linker script.
    private const string Libc = "libc.so.6";
    [DllImport(Libc, SetLastError = true)] private static extern int posix_openpt(int flags);
    [DllImport(Libc, SetLastError = true)] private static extern int grantpt(int fd);
    [DllImport(Libc, SetLastError = true)] private static extern int unlockpt(int fd);
    [DllImport(Libc)] private static extern int ptsname_r(int fd, byte[] buf, nuint buflen);
    [DllImport(Libc, SetLastError = true)] private static extern int fcntl(int fd, int cmd, int arg);
    [DllImport(Libc, SetLastError = true)] private static extern int ioctl(int fd, ulong request, ref WinSize size);
    [DllImport(Libc, SetLastError = true)] private static extern nint read(int fd, byte[] buf, nint count);
    [DllImport(Libc, SetLastError = true)] private static extern nint write(int fd, byte[] buf, nint count);
    [DllImport(Libc, SetLastError = true)] private static extern int close(int fd);
}
