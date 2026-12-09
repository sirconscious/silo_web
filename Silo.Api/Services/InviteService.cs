using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Silo.Api.Dao;
using Silo.Api.Models;
using Silo.Api.Services.Auth;
using Silo.Api.Services.Email;

namespace Silo.Api.Services;

/// <summary>An invite just created, and whether its email went out.</summary>
public class InviteResult
{
    public InviteRecord Invite { get; set; } = new();
    public bool EmailSent { get; set; }
    /// <summary>Why the email failed (the invite still shows in the person's notifications).</summary>
    public string? EmailError { get; set; }
    /// <summary>The invite link, to share another way (only the invited email's account can use it).</summary>
    public string Link { get; set; } = "";
    /// <summary>The link as a QR code (PNG data URI).</summary>
    public string QrPng { get; set; } = "";
}

/// <summary>A new link for an existing invite, and its QR code.</summary>
public class InviteLink
{
    public string Link { get; set; } = "";
    public string QrPng { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
}

/// <summary>
/// Invitations to a group. The owner invites an email address with a role;
/// the person gets an email with a link and also sees the invite in their
/// Notifications. Only an account with that email address can accept it.
/// </summary>
public class InviteService(
    CurrentUser me,
    AccessService access,
    IInviteDao invites,
    IGroupDao groups,
    IEmailSender email,
    IConfiguration config,
    ILogger<InviteService> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public async Task<InviteResult> CreateAsync(long groupId, InviteRequest request)
    {
        GroupAccess a = await access.GroupAsync(groupId, GroupPermission.ManageMembers);
        string address = AuthService.NormalizeEmail(request.Email);
        string role = (request.Role ?? GroupRoles.Supervisor).Trim().ToLowerInvariant();
        if (!GroupRoles.Invitable.Contains(role))
        {
            throw new ArgumentException($"the role must be one of {string.Join(", ", GroupRoles.Invitable)}");
        }

        GroupMember? member = (await groups.GetMembersAsync(groupId)).FirstOrDefault(m => m.Email == address);
        if (member is { Blocked: true }) throw new ConflictException($"{address} is blocked in this group: unblock them first");
        if (member != null) throw new ConflictException($"{address} is already a member");

        // Inviting again replaces the pending invite (a new link, a new email).
        await invites.RevokePendingAsync(groupId, address);
        string token = NewToken();
        var invite = new InviteRecord
        {
            GroupId = groupId,
            GroupName = a.Group.Name,
            Email = address,
            Role = role,
            TokenHash = Hash(token),
            InvitedBy = me.Id,
            InvitedByName = me.User.Name,
            ExpiresAt = DateTime.UtcNow.Add(Lifetime),
        };
        try
        {
            await invites.InsertAsync(invite);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ConflictException($"{address} was invited at the same moment: try again");
        }

        string link = LinkFor(token);
        var result = new InviteResult { Invite = invite, Link = link, QrPng = QrCodes.PngDataUri(link) };
        try
        {
            await email.SendAsync(EmailTemplates.Invite(address, a.Group.Name, me.User.Name, role, link, invite.ExpiresAt));
            result.EmailSent = true;
        }
        catch (Exception e)
        {
            logger.LogWarning("invite {Id}: the email to {To} failed: {Error}", invite.Id, address, e.Message);
            result.EmailError = e.Message;
        }
        return result;
    }

    /// <summary>
    /// A new link (and QR code) for a pending invite, also valid 7 more days.
    /// The token is only stored hashed, so the old link can't be shown again:
    /// it stops working.
    /// </summary>
    public async Task<InviteLink> RenewLinkAsync(long groupId, long inviteId)
    {
        await access.GroupAsync(groupId, GroupPermission.ManageMembers);
        InviteRecord? invite = await invites.GetByIdAsync(inviteId);
        if (invite == null || invite.GroupId != groupId) throw new NotFoundException($"invite {inviteId} not found");
        string token = NewToken();
        DateTime expires = DateTime.UtcNow.Add(Lifetime);
        if (!await invites.RenewTokenAsync(inviteId, Hash(token), expires))
        {
            throw new ConflictException($"the invite is already {invite.Status}");
        }
        string link = LinkFor(token);
        return new InviteLink { Link = link, QrPng = QrCodes.PngDataUri(link), ExpiresAt = expires };
    }

    private string LinkFor(string token) =>
        (config["App:FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/') + "/invites/" + token;

    public async Task<List<InviteRecord>> ListForGroupAsync(long groupId)
    {
        await access.GroupAsync(groupId, GroupPermission.ManageMembers);
        return await invites.GetForGroupAsync(groupId, 100);
    }

    public async Task RevokeAsync(long groupId, long inviteId)
    {
        await access.GroupAsync(groupId, GroupPermission.ManageMembers);
        InviteRecord? invite = await invites.GetByIdAsync(inviteId);
        if (invite == null || invite.GroupId != groupId) throw new NotFoundException($"invite {inviteId} not found");
        if (!await invites.SetStatusAsync(inviteId, InviteStatus.Revoked))
        {
            throw new ConflictException($"the invite is already {invite.Status}");
        }
    }

    /// <summary>The caller's pending invites (their notifications).</summary>
    public Task<List<InviteRecord>> MineAsync() => invites.GetPendingForEmailAsync(me.User.Email);

    public async Task<InviteRecord> GetByTokenAsync(string token) => Mine(await ByTokenAsync(token), fromLink: true);

    public async Task<InviteRecord> RespondAsync(long inviteId, bool accept) => await RespondAsync(
        Mine(await invites.GetByIdAsync(inviteId) ?? throw new NotFoundException($"invite {inviteId} not found"), fromLink: false),
        accept);

    public async Task<InviteRecord> RespondByTokenAsync(string token, bool accept) =>
        await RespondAsync(Mine(await ByTokenAsync(token), fromLink: true), accept);

    private async Task<InviteRecord> RespondAsync(InviteRecord invite, bool accept)
    {
        if (invite.Status != InviteStatus.Pending)
        {
            throw new ConflictException($"this invite is {invite.Status}");
        }
        if (accept)
        {
            GroupMember? member = await groups.GetMemberAsync(invite.GroupId, me.Id);
            if (member is { Blocked: true }) throw new ForbiddenException($"you are blocked in {invite.GroupName}");
            // Pending -> accepted happens once, even with two clicks at once.
            if (!await invites.SetStatusAsync(invite.Id, InviteStatus.Accepted))
            {
                throw new ConflictException("this invite was already answered");
            }
            if (member == null)
            {
                try
                {
                    await groups.AddMemberAsync(invite.GroupId, me.Id, invite.Role);
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    // already added by an admin in the meantime
                }
            }
            invite.Status = InviteStatus.Accepted;
            logger.LogInformation("user {User} joined group {Group} as {Role}", me.Id, invite.GroupId, invite.Role);
        }
        else
        {
            if (!await invites.SetStatusAsync(invite.Id, InviteStatus.Declined))
            {
                throw new ConflictException("this invite was already answered");
            }
            invite.Status = InviteStatus.Declined;
        }
        invite.RespondedAt = DateTime.UtcNow;
        return invite;
    }

    private async Task<InviteRecord> ByTokenAsync(string token) =>
        await invites.GetByTokenHashAsync(Hash(token ?? "")) ?? throw new NotFoundException("this invite link is not valid");

    // Only the invited address can see or answer an invite: a forwarded link
    // is useless. Someone holding the link learns which address it was for,
    // so they can log in with the right account; an id alone reveals nothing.
    private InviteRecord Mine(InviteRecord invite, bool fromLink)
    {
        if (invite.Email == me.User.Email) return invite;
        if (fromLink)
        {
            throw new ForbiddenException(
                $"this invite was sent to {invite.Email}, but you are logged in as {me.User.Email}");
        }
        throw new NotFoundException($"invite {invite.Id} not found");
    }

    // 32 random bytes, URL-safe base64 (43 characters).
    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
