using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Silo;

namespace Silo.Api.Services;

/// <summary>
/// Connects a browser's WebSocket to a shell running on a pty.
///
/// Browser → API: text messages, JSON:
///   {"type":"input","data":"ls\r"}            keys typed by the user
///   {"type":"resize","cols":120,"rows":30}    the terminal changed size
/// API → browser: binary messages, the shell's raw output (UTF-8, escape codes).
/// The API closes the socket when the shell exits.
/// </summary>
public static class ShellRelay
{
    /// <summary>Closes the socket with a reason and waits (briefly) for the browser's reply.</summary>
    public static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus status, string reason)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await socket.CloseAsync(status, reason, timeout.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // the browser is already gone
        }
    }

    /// <summary>Runs until the shell exits or the browser leaves. Returns why it ended.</summary>
    public static async Task<string> RunAsync(WebSocket socket, ShellSession shell, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);

        // Reading the pty blocks, so it gets its own thread.
        Task output = Task.Factory.StartNew(() => PumpOutput(socket, shell.Pty),
            TaskCreationOptions.LongRunning);
        Task input = PumpInputAsync(socket, shell.Pty, cts.Token);
        Task exited = shell.WaitForExitAsync(cts.Token);

        Task first = await Task.WhenAny(input, exited, output);
        string reason = first == input ? "closed by the browser" : "shell exited";
        if (first != input)
        {
            // Let the last output (e.g. "logout") reach the browser.
            await Task.WhenAny(output, Task.Delay(1000));
        }

        shell.Kill();
        // Once every process holding the pty is gone, the read returns 0 and
        // the output thread ends. Don't wait forever: a process left running
        // in the background inside the container can keep the pty open.
        await Task.WhenAny(output, Task.Delay(2000));

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, timeout.Token);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
                // the browser is already gone
            }
        }
        // Wait for the browser's close reply (the input pump returns on it).
        // Ending the request before that is an unclean close, which browsers
        // report as code 1006 instead of our code and reason.
        await Task.WhenAny(input, Task.Delay(2000));
        cts.Cancel();
        return reason;
    }

    private static void PumpOutput(WebSocket socket, Pty pty)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                int n = pty.Read(buffer);
                if (n == 0 || socket.State != WebSocketState.Open)
                {
                    return;
                }
                socket.SendAsync(buffer.AsMemory(0, n), WebSocketMessageType.Binary, true, CancellationToken.None)
                    .AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or ObjectDisposedException)
        {
            // pty closed or browser gone: the relay ends either way
        }
    }

    private static async Task PumpInputAsync(WebSocket socket, Pty pty, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        var message = new MemoryStream();
        try
        {
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
                message.Write(buffer, 0, result.Count);
                if (message.Length > 1024 * 1024)
                {
                    return; // nobody types a megabyte at once
                }
                if (!result.EndOfMessage)
                {
                    continue;
                }
                if (result.MessageType == WebSocketMessageType.Text)
                {
                    Handle(pty, message.GetBuffer().AsSpan(0, (int)message.Length));
                }
                message.SetLength(0);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            // browser gone, or the relay is ending
        }
    }

    private static void Handle(Pty pty, ReadOnlySpan<byte> json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json.ToArray());
            JsonElement root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "input":
                    pty.Write(Encoding.UTF8.GetBytes(root.GetProperty("data").GetString() ?? ""));
                    break;
                case "resize":
                    pty.Resize(
                        (ushort)Math.Clamp(root.GetProperty("cols").GetInt32(), 1, 1000),
                        (ushort)Math.Clamp(root.GetProperty("rows").GetInt32(), 1, 1000));
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // a malformed message is ignored
        }
    }
}
