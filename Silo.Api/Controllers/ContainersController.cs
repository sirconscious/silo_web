using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Silo;
using Silo.Api.Models;
using Silo.Api.Services;
using Silo.Api.Services.Auth;

namespace Silo.Api.Controllers;

/// <summary>
/// The containers API. Every action first asks AccessService whether the
/// logged-in user may do it in the container's group: a container of another
/// group is 404, a role without the right is 403, and a group that isn't
/// approved can't create or start anything (403).
///
/// Errors (see Program.cs) come back as problem details: 400 bad value,
/// 401 not logged in, 403 not allowed, 404 unknown id, 409 wrong state,
/// 503 not root, 500 a script failed.
/// </summary>
[ApiController]
[Route("api/containers")]
public class ContainersController(
    ContainerService service, StatsService stats, PackageService packages, ReportService reports,
    AccessService access, IConfiguration config) : ControllerBase
{
    /// <summary>The containers of a group (groupId), or of every group for a site admin.</summary>
    [HttpGet]
    public async Task<List<ContainerRecord>> List([FromQuery] long? groupId) =>
        await service.ListAsync(await access.ScopeAsync(groupId));

    [HttpGet("{id}")]
    public async Task<ContainerRecord> Get(string id)
    {
        await access.ContainerAsync(id, GroupPermission.View);
        return await service.GetAsync(id);
    }

    [HttpPost]
    public async Task<ActionResult<ContainerRecord>> Create(CreateContainerRequest request)
    {
        if (request.GroupId == null) throw new ArgumentException("groupId is required");
        GroupAccess a = await access.GroupAsync(request.GroupId.Value, GroupPermission.Operate, requireActive: true);
        ContainerRecord created = await service.CreateAsync(a.Group, request);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPost("{id}/start")]
    public async Task<ContainerRecord> Start(string id)
    {
        await access.ContainerAsync(id, GroupPermission.Operate, requireActive: true);
        return await service.StartAsync(id);
    }

    [HttpPost("{id}/stop")]
    public async Task<ContainerRecord> Stop(string id)
    {
        await access.ContainerAsync(id, GroupPermission.Operate);
        return await service.StopAsync(id);
    }

    /// <summary>PDF report of one container (settings, usage, processes, packages, events).</summary>
    [HttpGet("{id}/report.pdf")]
    public async Task<IActionResult> Report(string id, CancellationToken token)
    {
        await access.ContainerAsync(id, GroupPermission.View);
        byte[] pdf = await reports.BuildAsync(null, id, token);
        ContainerRecord r = await service.GetAsync(id);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return File(pdf, "application/pdf", $"silo-{r.Hostname}-{stamp}.pdf");
    }

    /// <summary>Changes the limits, within the group's quota.</summary>
    [HttpPatch("{id}/limits")]
    public async Task<ContainerRecord> UpdateLimits(string id, UpdateLimitsRequest request)
    {
        (_, GroupAccess a) = await access.ContainerAsync(id, GroupPermission.Operate, requireActive: true);
        return await service.UpdateLimitsAsync(id, a.Group, request);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        await access.ContainerAsync(id, GroupPermission.Operate);
        await service.DeleteAsync(id);
        return NoContent();
    }

    /// <summary>Alpine packages installed in a running container (apk).</summary>
    [HttpGet("{id}/packages")]
    public async Task<List<PackageInfo>> Packages(string id)
    {
        await access.ContainerAsync(id, GroupPermission.View);
        return await packages.ListAsync(id);
    }

    /// <summary>Searches the Alpine repositories (name or description).</summary>
    [HttpGet("{id}/packages/search")]
    public async Task<List<PackageInfo>> SearchPackages(string id, [FromQuery] string q)
    {
        await access.ContainerAsync(id, GroupPermission.Operate);
        return await packages.SearchAsync(id, q);
    }

    /// <summary>Installs packages (apk add). 422 with apk's output if it fails.</summary>
    [HttpPost("{id}/packages")]
    public async Task<PackageChangeResult> InstallPackages(string id, InstallPackagesRequest request)
    {
        await access.ContainerAsync(id, GroupPermission.Operate, requireActive: true);
        return await packages.InstallAsync(id, request.Packages);
    }

    /// <summary>Removes a package (apk del).</summary>
    [HttpDelete("{id}/packages/{name}")]
    public async Task<PackageChangeResult> RemovePackage(string id, string name)
    {
        await access.ContainerAsync(id, GroupPermission.Operate, requireActive: true);
        return await packages.RemoveAsync(id, name);
    }

    /// <summary>Live usage of one container (CPU, memory, network) and its processes.</summary>
    [HttpGet("{id}/stats")]
    public async Task<ContainerStatsDetail> Stats(string id)
    {
        await access.ContainerAsync(id, GroupPermission.View);
        return await stats.GetOneAsync(id);
    }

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
            // A shell is root inside the container: write access (not for supervisors).
            await access.ContainerAsync(id, GroupPermission.Shell, requireActive: true);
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
    public async Task<List<ContainerEvent>> Events(string id, [FromQuery] int limit = 100)
    {
        await access.ContainerAsync(id, GroupPermission.View);
        return await service.GetEventsAsync(id, limit);
    }
}
