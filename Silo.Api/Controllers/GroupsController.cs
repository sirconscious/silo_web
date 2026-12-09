using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Silo.Api.Models;
using Silo.Api.Services;

namespace Silo.Api.Controllers;

/// <summary>
/// Groups (tenants): create, list, rename, delete, members, invites.
/// GroupService checks the caller's role for each action.
/// </summary>
[ApiController]
[Route("api/groups")]
public class GroupsController(GroupService groups, InviteService invites) : ControllerBase
{
    /// <summary>The caller's groups with their role in each. all=true: every group (site admins).</summary>
    [HttpGet]
    public Task<List<GroupView>> List([FromQuery] bool all = false) => groups.ListMineAsync(all);

    /// <summary>Creates a group (pending until a site admin approves it). The caller is its owner.</summary>
    [HttpPost]
    public async Task<ActionResult<GroupView>> Create(CreateGroupRequest request) =>
        StatusCode(201, await groups.CreateAsync(request));

    [HttpGet("{id:long}")]
    public Task<GroupView> Get(long id) => groups.GetAsync(id);

    [HttpPatch("{id:long}")]
    public Task<GroupView> Update(long id, UpdateGroupRequest request) => groups.UpdateAsync(id, request);

    /// <summary>Deletes the group and every container in it.</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        await groups.DeleteAsync(id);
        return NoContent();
    }

    [HttpPost("{id:long}/leave")]
    public async Task<IActionResult> Leave(long id)
    {
        await groups.LeaveAsync(id);
        return NoContent();
    }

    [HttpGet("{id:long}/members")]
    public Task<List<GroupMember>> Members(long id) => groups.MembersAsync(id);

    /// <summary>Changes a member's role; "owner" transfers the ownership.</summary>
    [HttpPatch("{id:long}/members/{userId:long}")]
    public Task<List<GroupMember>> ChangeRole(long id, long userId, ChangeRoleRequest request) =>
        groups.ChangeRoleAsync(id, userId, request.Role);

    /// <summary>Removes a member (they can be invited again).</summary>
    [HttpDelete("{id:long}/members/{userId:long}")]
    public async Task<IActionResult> Kick(long id, long userId)
    {
        await groups.KickAsync(id, userId);
        return NoContent();
    }

    [HttpPost("{id:long}/members/{userId:long}/block")]
    public Task<List<GroupMember>> Block(long id, long userId) => groups.BlockAsync(id, userId);

    [HttpPost("{id:long}/members/{userId:long}/unblock")]
    public async Task<IActionResult> Unblock(long id, long userId)
    {
        await groups.UnblockAsync(id, userId);
        return NoContent();
    }

    [HttpGet("{id:long}/invites")]
    public Task<List<InviteRecord>> Invites(long id) => invites.ListForGroupAsync(id);

    /// <summary>Invites an email address (role coowner or supervisor) and emails them a link.</summary>
    [EnableRateLimiting("invite")]
    [HttpPost("{id:long}/invites")]
    public async Task<ActionResult<InviteResult>> Invite(long id, InviteRequest request) =>
        StatusCode(201, await invites.CreateAsync(id, request));

    /// <summary>A new link and QR code for a pending invite (the previous link stops working).</summary>
    [EnableRateLimiting("invite")]
    [HttpPost("{id:long}/invites/{inviteId:long}/link")]
    public Task<InviteLink> RenewLink(long id, long inviteId) => invites.RenewLinkAsync(id, inviteId);

    [HttpDelete("{id:long}/invites/{inviteId:long}")]
    public async Task<IActionResult> Revoke(long id, long inviteId)
    {
        await invites.RevokeAsync(id, inviteId);
        return NoContent();
    }
}
