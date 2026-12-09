using Microsoft.AspNetCore.Mvc;
using Silo.Api.Models;
using Silo.Api.Services;

namespace Silo.Api.Controllers;

/// <summary>
/// Site administration (role admin only; the services check it). Every
/// container across groups is GET /api/containers without groupId, and an
/// admin uses the normal group endpoints for members.
/// </summary>
[ApiController]
[Route("api/admin")]
public class AdminController(AdminService admin, GroupService groups) : ControllerBase
{
    [HttpGet("users")]
    public Task<List<AdminUserView>> Users() => admin.UsersAsync();

    /// <summary>role (user/admin), disabled, name.</summary>
    [HttpPatch("users/{id:long}")]
    public Task<AdminUserView> UpdateUser(long id, AdminUpdateUserRequest request) => admin.UpdateUserAsync(id, request);

    [HttpDelete("users/{id:long}")]
    public async Task<IActionResult> DeleteUser(long id)
    {
        await admin.DeleteUserAsync(id);
        return NoContent();
    }

    /// <summary>Turns off the user's two-factor login (they lost their phone and recovery codes).</summary>
    [HttpDelete("users/{id:long}/2fa")]
    public Task<AdminUserView> ResetTwoFactor(long id) => admin.ResetTwoFactorAsync(id);

    /// <summary>Every group; status=pending lists the ones waiting for approval.</summary>
    [HttpGet("groups")]
    public Task<List<GroupView>> Groups([FromQuery] string? status) => groups.AdminListAsync(status);

    /// <summary>Approve (active), reject or suspend, with an optional reason. The owner is emailed.</summary>
    [HttpPost("groups/{id:long}/status")]
    public Task<GroupView> SetStatus(long id, GroupStatusRequest request) => groups.SetStatusAsync(id, request);

    [HttpPatch("groups/{id:long}/quota")]
    public Task<GroupView> SetQuota(long id, QuotaRequest request) => groups.SetQuotaAsync(id, request);

    /// <summary>Puts an existing user into the group directly (no invite), or changes their role.</summary>
    [HttpPost("groups/{id:long}/members")]
    public Task<List<GroupMember>> AddMember(long id, AddMemberRequest request) => groups.AdminAddMemberAsync(id, request);
}
