using Microsoft.AspNetCore.Mvc;
using Silo.Api.Models;
using Silo.Api.Services;

namespace Silo.Api.Controllers;

/// <summary>
/// The containers API. Errors (see Program.cs) come back as problem details:
/// 400 bad value, 404 unknown id, 409 wrong state, 503 not root, 500 a script failed.
/// </summary>
[ApiController]
[Route("api/containers")]
public class ContainersController(ContainerService service) : ControllerBase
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

    [HttpPatch("{id}/limits")]
    public Task<ContainerRecord> UpdateLimits(string id, UpdateLimitsRequest request) =>
        service.UpdateLimitsAsync(id, request);

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        await service.DeleteAsync(id);
        return NoContent();
    }

    [HttpGet("{id}/events")]
    public Task<List<ContainerEvent>> Events(string id, [FromQuery] int limit = 100) =>
        service.GetEventsAsync(id, limit);
}
