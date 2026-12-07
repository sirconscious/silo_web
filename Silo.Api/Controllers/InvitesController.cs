using Microsoft.AspNetCore.Mvc;
using Silo.Api.Models;
using Silo.Api.Services;

namespace Silo.Api.Controllers;

/// <summary>
/// The logged-in user's invitations (the Notifications page) and the links
/// from the invite emails (/invites/{token} in the UI).
/// </summary>
[ApiController]
[Route("api/invites")]
public class InvitesController(InviteService invites) : ControllerBase
{
    /// <summary>Pending invites sent to the caller's email address.</summary>
    [HttpGet]
    public Task<List<InviteRecord>> Mine() => invites.MineAsync();

    [HttpPost("{id:long}/accept")]
    public Task<InviteRecord> Accept(long id) => invites.RespondAsync(id, accept: true);

    [HttpPost("{id:long}/decline")]
    public Task<InviteRecord> Decline(long id) => invites.RespondAsync(id, accept: false);

    /// <summary>The invite behind an email link (only for the invited address).</summary>
    [HttpGet("token/{token}")]
    public Task<InviteRecord> ByToken(string token) => invites.GetByTokenAsync(token);

    [HttpPost("token/{token}/accept")]
    public Task<InviteRecord> AcceptByToken(string token) => invites.RespondByTokenAsync(token, accept: true);

    [HttpPost("token/{token}/decline")]
    public Task<InviteRecord> DeclineByToken(string token) => invites.RespondByTokenAsync(token, accept: false);
}
