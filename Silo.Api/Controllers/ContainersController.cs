using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Silo;
using Silo.Api.Models;
using Silo.Api.Services;

namespace Silo.Api.Controllers;

/// <summary>
/// The containers API. Errors (see Program.cs) come back as problem details:
/// 400 bad value, 404 unknown id, 409 wrong state, 503 not root, 500 a script failed.
/// </summary>
[ApiController]
[Route("api/containers")]
public class ContainersController(
    ContainerService service, StatsService stats, PackageService packages, ReportService reports, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public Task<List<ContainerRecord>> List() => service.ListAsync();

    [HttpGet("{id}")]
    public Task<ContainerRecord> Get(string id) => service.GetAsync(id);

    [HttpPost]
    public async Task<ActionResult<ContainerRecord>> Create(CreateContainerRequest request)
    {
        ContainerRecord created = await service.CreateAsync(request);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPost("{id}/start")]
    public Task<ContainerRecord> Start(string id) => service.StartAsync(id);

    [HttpPost("{id}/stop")]
    public Task<ContainerRecord> Stop(string id) => service.StopAsync(id);

    /// <summary>PDF report of one container (settings, usage, processes, packages, events).</summary>
    [HttpGet("{id}/report.pdf")]
    public async Task<IActionResult> Report(string id, CancellationToken token)
    {
        byte[] pdf = await reports.BuildAsync(id, token);
        ContainerRecord r = await service.GetAsync(id);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return File(pdf, "application/pdf", $"silo-{r.Hostname}-{stamp}.pdf");
    }

    [HttpPatch("{id}/limits")]
    public Task<ContainerRecord> UpdateLimits(string id, UpdateLimitsRequest request) =>
        service.UpdateLimitsAsync(id, request);

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        await service.DeleteAsync(id);
        return NoContent();
    }

    /// <summary>Alpine packages installed in a running container (apk).</summary>
    [HttpGet("{id}/packages")]
    public Task<List<PackageInfo>> Packages(string id) => packages.ListAsync(id);

    /// <summary>Searches the Alpine repositories (name or description).</summary>
    [HttpGet("{id}/packages/search")]
    public Task<List<PackageInfo>> SearchPackages(string id, [FromQuery] string q) => packages.SearchAsync(id, q);

    /// <summary>Installs packages (apk add). 422 with apk's output if it fails.</summary>
    [HttpPost("{id}/packages")]
    public Task<PackageChangeResult> InstallPackages(string id, InstallPackagesRequest request) =>
        packages.InstallAsync(id, request.Packages);

    /// <summary>Removes a package (apk del).</summary>
    [HttpDelete("{id}/packages/{name}")]
    public Task<PackageChangeResult> RemovePackage(string id, string name) => packages.RemoveAsync(id, name);

    /// <summary>Live usage of one container (CPU, memory, network) and its processes.</summary>
    [HttpGet("{id}/stats")]
    public Task<ContainerStatsDetail> Stats(string id) => stats.GetOneAsync(id);

    /// <summary>
    /// Web shell: a WebSocket to a shell inside a running container (see
    /// ShellRelay for the messages). cols/rows: the terminal's starting size.
    /// </summary>
    [HttpGet("{id}/shell")]
    public async Task Shell(string id, [FromQuery] ushort cols = 80, [FromQuery] ushort rows = 24)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest)
        {
            throw new ArgumentException("this endpoint needs a WebSocket connection");
        }
        // Browsers don't apply CORS to WebSockets: without this check, any
        // web site open in the browser could get a root shell. Tools that
        // aren't browsers (websocat...) send no Origin and can already call
        // the whole API.
        string? origin = Request.Headers.Origin;
        string[] allowed = config.GetSection("Cors:Origins").Get<string[]>() ?? [];
        if (origin != null && !allowed.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            throw new ForbiddenOriginException(origin);
        }

        using WebSocket socket = await HttpContext.WebSockets.AcceptWebSocketAsync();
        ShellSession shell;
        try
        {
            shell = await service.OpenShellAsync(id, cols, rows);
        }
        catch (Exception e)
        {
            // The handshake is done, so the error goes in the close message
            // (at most 123 bytes) instead of a problem details body.
            string reason = e.Message.Length > 120 ? e.Message[..120] : e.Message;
            while (Encoding.UTF8.GetByteCount(reason) > 123) reason = reason[..^1];
            await ShellRelay.CloseAsync(socket, WebSocketCloseStatus.PolicyViolation, reason);
            return;
        }

        using (shell)
        {
            string ended = await ShellRelay.RunAsync(socket, shell, HttpContext.RequestAborted);
            await service.ShellClosedAsync(id, ended);
        }
    }

    [HttpGet("{id}/events")]
    public Task<List<ContainerEvent>> Events(string id, [FromQuery] int limit = 100) =>
        service.GetEventsAsync(id, limit);
}
