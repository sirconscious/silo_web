using Npgsql;
using Silo.Api.Dao;
using Silo.Api.Models;
using Silo.Api.Services.Auth;
using Silo.Api.Services.Email;

namespace Silo.Api.Services;

/// <summary>
/// Groups (tenants) and their members. Every method checks the caller's
/// rights through AccessService first.
/// </summary>
public class GroupService(
    CurrentUser me,
    AccessService access,
    IGroupDao groups,
    IUserDao users,
    IInviteDao invites,
    ContainerService containers,
    IEmailSender email,
    IConfiguration config,
    ILogger<GroupService> logger)
{
    /// <summary>The caller's groups. A site admin gets every group (allGroups) or theirs.</summary>
    public async Task<List<GroupView>> ListMineAsync(bool allGroups)
    {
        List<GroupView> list = await groups.GetViewsAsync(me.Id, onlyMine: !(allGroups && me.IsAdmin));
        foreach (GroupView g in list) Decorate(g);
        return list;
    }

    public async Task<GroupView> GetAsync(long id)
    {
        await access.GroupAsync(id, GroupPermission.View);
        return await ViewAsync(id);
    }

    /// <summary>Any user can create a group; it waits for an admin's approval (pending).</summary>
    public async Task<GroupView> CreateAsync(CreateGroupRequest request)
    {
        (string name, string description) = CleanInfo(request.Name, request.Description);
        IConfigurationSection q = config.GetSection("Quotas:Default");
        var group = new GroupRecord
        {
            Name = name,
            Description = description,
            Status = GroupStatus.Pending,
            MaxContainers = q.GetValue("MaxContainers", 5),
            MaxMemory = q.GetValue("MaxMemory", "256M")!,
            MaxCpuPercent = q.GetValue("MaxCpuPercent", 50),
            MaxPids = q.GetValue("MaxPids", 64),
        };
        Quotas.Validate(group);
        try
        {
            await groups.InsertAsync(group, me.Id);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ConflictException($"a group named {name} already exists");
        }
        logger.LogInformation("group {Id} ({Name}) created by {User}, waiting for approval", group.Id, name, me.Id);
        return await ViewAsync(group.Id);
    }

    public async Task<GroupView> UpdateAsync(long id, UpdateGroupRequest request)
    {
        GroupAccess a = await access.GroupAsync(id, GroupPermission.ManageGroup);
        (string name, string description) = CleanInfo(request.Name ?? a.Group.Name, request.Description ?? a.Group.Description);
        try
        {
            await groups.UpdateInfoAsync(id, name, description);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ConflictException($"a group named {name} already exists");
        }
        return await ViewAsync(id);
    }

    /// <summary>Deletes the group and all its containers (owner or admin).</summary>
    public async Task DeleteAsync(long id)
    {
        await access.GroupAsync(id, GroupPermission.ManageGroup);
        foreach (ContainerRecord c in await containers.ListAsync(id))
        {
            await containers.DeleteAsync(c.Id); // 503 if a started one needs root
        }
        await groups.DeleteAsync(id); // members and invites go with it (ON DELETE CASCADE)
        logger.LogInformation("group {Id} deleted by {User}", id, me.Id);
    }

    public async Task<List<GroupMember>> MembersAsync(long id)
    {
        await access.GroupAsync(id, GroupPermission.View);
        return await groups.GetMembersAsync(id);
    }

    /// <summary>
    /// Changes a member's role. Giving "owner" transfers the ownership: the
    /// old owner becomes co-owner.
    /// </summary>
    public async Task<List<GroupMember>> ChangeRoleAsync(long id, long userId, string? role)
    {
        await access.GroupAsync(id, GroupPermission.ManageMembers);
        role = (role ?? "").Trim().ToLowerInvariant();
        if (!GroupRoles.Exists(role)) throw new ArgumentException($"unknown role '{role}' ({string.Join(", ", GroupRoles.Order)})");
        GroupMember member = await MemberAsync(id, userId);
        if (member.Blocked) throw new ConflictException($"{member.Name} is blocked: unblock and invite them again");
        if (member.Role == role) return await groups.GetMembersAsync(id);

        if (role == GroupRoles.Owner)
        {
            GroupMember? owner = (await groups.GetMembersAsync(id)).FirstOrDefault(m => m.Role == GroupRoles.Owner);
            if (owner == null) await groups.SetRoleAsync(id, userId, GroupRoles.Owner); // ownerless (e.g. Default group)
            else await groups.TransferOwnershipAsync(id, owner.UserId, userId);
        }
        else
        {
            if (member.Role == GroupRoles.Owner)
            {
                throw new ConflictException("the owner's role changes by giving the ownership to another member");
            }
            await groups.SetRoleAsync(id, userId, role);
        }
        return await groups.GetMembersAsync(id);
    }

    /// <summary>Removes a member. They can be invited again.</summary>
    public async Task KickAsync(long id, long userId)
    {
        await access.GroupAsync(id, GroupPermission.ManageMembers);
        GroupMember member = await MemberAsync(id, userId);
        if (member.Role == GroupRoles.Owner) throw new ConflictException("the owner can't be removed: give the ownership to someone else first");
        await groups.RemoveMemberAsync(id, userId);
    }

    /// <summary>Blocks a member: no access, and no new invite until unblocked.</summary>
    public async Task<List<GroupMember>> BlockAsync(long id, long userId)
    {
        await access.GroupAsync(id, GroupPermission.ManageMembers);
        GroupMember member = await MemberAsync(id, userId);
        if (member.Role == GroupRoles.Owner) throw new ConflictException("the owner can't be blocked");
        await groups.SetBlockedAsync(id, userId, true);
        await invites.RevokePendingAsync(id, member.Email);
        return await groups.GetMembersAsync(id);
    }

    /// <summary>Lifts a block. The person is out of the group and can be invited again.</summary>
    public async Task UnblockAsync(long id, long userId)
    {
        await access.GroupAsync(id, GroupPermission.ManageMembers);
        GroupMember member = await MemberAsync(id, userId);
        if (!member.Blocked) throw new ConflictException($"{member.Name} isn't blocked");
        await groups.RemoveMemberAsync(id, userId);
    }

    /// <summary>The caller leaves a group. The owner must give the ownership away first.</summary>
    public async Task LeaveAsync(long id)
    {
        GroupMember? member = await groups.GetMemberAsync(id, me.Id);
        if (member == null || member.Blocked) throw new NotFoundException($"group {id} not found");
        if (member.Role == GroupRoles.Owner)
        {
            throw new ConflictException("the owner can't leave: give the ownership to another member, or delete the group");
        }
        await groups.RemoveMemberAsync(id, me.Id);
    }

    // ---- site admin ----

    /// <summary>Admin: every group, optionally with one status (e.g. the pending ones).</summary>
    public async Task<List<GroupView>> AdminListAsync(string? status)
    {
        RequireAdmin();
        if (status != null && !GroupStatus.All.Contains(status)) throw new ArgumentException($"unknown status '{status}'");
        List<GroupView> list = await groups.GetViewsAsync(me.Id, onlyMine: false, status);
        foreach (GroupView g in list) Decorate(g);
        return list;
    }

    /// <summary>
    /// Admin: approve (active), reject, suspend, or reactivate a group.
    /// Rejecting or suspending stops its running containers. The owner gets
    /// an email (best effort).
    /// </summary>
    public async Task<GroupView> SetStatusAsync(long id, GroupStatusRequest request)
    {
        RequireAdmin();
        GroupRecord group = await groups.GetByIdAsync(id) ?? throw new NotFoundException($"group {id} not found");
        string status = (request.Status ?? "").Trim().ToLowerInvariant() switch
        {
            "approve" or "approved" or "activate" => GroupStatus.Active,
            "reject" => GroupStatus.Rejected,
            "suspend" => GroupStatus.Suspended,
            string s => s,
        };
        if (!GroupStatus.All.Contains(status) || status == GroupStatus.Pending)
        {
            throw new ArgumentException("status must be active, rejected or suspended");
        }
        string reason = (request.Reason ?? "").Trim();
        if (reason.Length > 500) throw new ArgumentException("the reason is at most 500 characters");

        await groups.SetStatusAsync(id, status, status == GroupStatus.Active ? "" : reason, me.Id);
        if (status is GroupStatus.Rejected or GroupStatus.Suspended)
        {
            int stopped = await containers.StopGroupAsync(id);
            if (stopped > 0) logger.LogInformation("group {Id} {Status}: stopped {Count} containers", id, status, stopped);
        }
        logger.LogInformation("group {Id} ({Name}) is now {Status} (admin {Admin})", id, group.Name, status, me.Id);

        GroupView view = await ViewAsync(id);
        if (status != group.Status && view.OwnerEmail != null)
        {
            await TrySendAsync(EmailTemplates.GroupReviewed(view.OwnerEmail, group.Name, status, reason, FrontendUrl("/groups")));
        }
        return view;
    }

    /// <summary>Admin: changes a group's quotas. Existing containers keep their limits.</summary>
    public async Task<GroupView> SetQuotaAsync(long id, QuotaRequest request)
    {
        RequireAdmin();
        GroupRecord group = await groups.GetByIdAsync(id) ?? throw new NotFoundException($"group {id} not found");
        if (request.MaxContainers != null) group.MaxContainers = request.MaxContainers.Value;
        if (request.MaxMemory != null) group.MaxMemory = request.MaxMemory.Trim();
        if (request.MaxCpuPercent != null) group.MaxCpuPercent = request.MaxCpuPercent.Value;
        if (request.MaxPids != null) group.MaxPids = request.MaxPids.Value;
        Quotas.Validate(group);
        await groups.SetQuotaAsync(group);
        return await ViewAsync(id);
    }

    /// <summary>Admin: puts an existing user straight into a group (no invite), or changes their role.</summary>
    public async Task<List<GroupMember>> AdminAddMemberAsync(long id, AddMemberRequest request)
    {
        RequireAdmin();
        _ = await groups.GetByIdAsync(id) ?? throw new NotFoundException($"group {id} not found");
        string emailAddress = AuthService.NormalizeEmail(request.Email);
        UserRecord user = await users.GetByEmailAsync(emailAddress)
            ?? throw new NotFoundException($"no account with the email {emailAddress}");
        string role = (request.Role ?? GroupRoles.CoOwner).Trim().ToLowerInvariant();
        if (!GroupRoles.Exists(role)) throw new ArgumentException($"unknown role '{role}'");

        GroupMember? existing = await groups.GetMemberAsync(id, user.Id);
        if (existing != null)
        {
            if (existing.Blocked) await groups.SetBlockedAsync(id, user.Id, false);
            return await ChangeRoleAsync(id, user.Id, role);
        }
        if (role == GroupRoles.Owner)
        {
            await groups.AddMemberAsync(id, user.Id, GroupRoles.CoOwner);
            return await ChangeRoleAsync(id, user.Id, GroupRoles.Owner);
        }
        await groups.AddMemberAsync(id, user.Id, role);
        await invites.RevokePendingAsync(id, user.Email);
        return await groups.GetMembersAsync(id);
    }

    // ---- helpers ----

    private async Task<GroupView> ViewAsync(long id)
    {
        GroupView view = (await groups.GetViewsAsync(me.Id, onlyMine: false, groupId: id)).FirstOrDefault()
            ?? throw new NotFoundException($"group {id} not found");
        Decorate(view);
        return view;
    }

    // The caller's role and permissions in the group (admins: everything).
    private void Decorate(GroupView g)
    {
        if (g.MyRole == "" && me.IsAdmin) g.MyRole = SiteRoles.Admin;
        GroupPermission p = me.IsAdmin ? GroupRoles.All : GroupRoles.Of(g.MyRole);
        g.Permissions = GroupRoles.Names(p);
    }

    private async Task<GroupMember> MemberAsync(long groupId, long userId) =>
        await groups.GetMemberAsync(groupId, userId) ?? throw new NotFoundException($"user {userId} is not in this group");

    private void RequireAdmin()
    {
        if (!me.IsAdmin) throw new ForbiddenException("only site administrators can do this");
    }

    private static (string, string) CleanInfo(string? name, string? description)
    {
        name = (name ?? "").Trim();
        description = (description ?? "").Trim();
        if (name.Length is < 2 or > 64) throw new ArgumentException("the group name must be 2 to 64 characters");
        if (name.Any(char.IsControl)) throw new ArgumentException("the group name can't contain control characters");
        if (description.Length > 500) throw new ArgumentException("the description is at most 500 characters");
        return (name, description);
    }

    private string FrontendUrl(string path) =>
        (config["App:FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/') + path;

    private async Task TrySendAsync(EmailMessage message)
    {
        try
        {
            await email.SendAsync(message);
        }
        catch (Exception e)
        {
            logger.LogWarning("email to {To} failed: {Error}", message.To, e.Message);
        }
    }
}
