// ShellSession.cs - API: a shell running inside a container, on a pty.
// Made by Container.OpenShell(). The web API relays it over a WebSocket.
using System.Diagnostics;

namespace Silo;

public sealed class ShellSession(Process process, Pty pty) : IDisposable
{
    public Pty Pty { get; } = pty;

    /// <summary>Completes when the shell (shell.sh, then nsenter and sh) exits.</summary>
    public Task WaitForExitAsync(CancellationToken token = default) => process.WaitForExitAsync(token);

    public bool HasExited => process.HasExited;

    /// <summary>Kills the shell and everything started from it.</summary>
    public void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // already exited
        }
    }

    public void Dispose()
    {
        Kill();
        process.Dispose();
        Pty.Dispose();
    }
}
