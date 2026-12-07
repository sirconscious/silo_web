using Silo.Api.Dao;
using Silo.Api.Models;

namespace Silo.Api.Services.Auth;

/// <summary>What the current user may do in one group.</summary>
public record GroupAccess(GroupRecord Group, string Role, GroupPermission Permissions);

/// <summary>
/// The one place that decides who may do what. Controllers call it before
/// touching a group or a container:
///   - not a member (or blocked): 404, as if the group or container didn't
///     exist, so other tenants can't even learn the ids;
///   - a member whose role lacks the permission: 403;
///   - a group that isn't active (pending approval, rejected, suspended):
///     403 for anything that creates or starts something.
/// Site admins have every permission in every group.
/// </summary>
public class AccessService(CurrentUser me, IGroupDao groups, IContainerDao containers)
{
    public async Task<GroupAccess> GroupAsync(long groupId, GroupPermission need, bool requireActive = false)
    {
        GroupRecord group = await groups.GetByIdAsync(groupId)
            ?? throw new NotFoundException($"group {groupId} not found");
        GroupMember? member = await groups.GetMemberAsync(groupId, me.Id);
        bool isMember = member is { Blocked: false };

        string role;
        GroupPermission permissions;
        if (me.IsAdmin)
        {
            role = isMember ? member!.Role : SiteRoles.Admin;
            permissions = GroupRoles.All;
        }
        else if (isMember)
        {
            role = member!.Role;
            permissions = GroupRoles.Of(role);
        }
        else
        {
            throw new NotFoundException($"group {groupId} not found");
        }

        if (!permissions.HasFlag(need))
        {
            throw new ForbiddenException($"your role in {group.Name} ({role}) doesn't allow this");
        }
        if (requireActive) RequireActive(group);
        return new GroupAccess(group, role, permissions);
    }

    /// <summary>The container (from the database, status not synced) if the user may act on it.</summary>
    public async Task<(ContainerRecord Container, GroupAccess Access)> ContainerAsync(
        string id, GroupPermission need, bool requireActive = false)
    {
        ContainerRecord c = await containers.GetByIdAsync(id)
            ?? throw new NotFoundException($"container {id} not found");
        try
        {
            return (c, await GroupAsync(c.GroupId, need, requireActive));
        }
        catch (NotFoundException)
        {
            // Same answer as an unknown id.
            throw new NotFoundException($"container {id} not found");
        }
    }

    /// <summary>
    /// The group a list (containers, logs, monitor, report) is scoped to.
    /// Members must name one of their groups; a site admin may give none,
    /// which means every group.
    /// </summary>
    public async Task<long?> ScopeAsync(long? groupId)
    {
        if (groupId == null)
        {
            if (me.IsAdmin) return null;
            throw new ArgumentException("groupId is required");
        }
        await GroupAsync(groupId.Value, GroupPermission.View);
        return groupId;
    }

    public static void RequireActive(GroupRecord group)
    {
        if (group.Status == GroupStatus.Active) return;
        string why = group.Status switch
        {
            GroupStatus.Pending => "is waiting for an admin's approval",
            GroupStatus.Rejected => "was rejected by an admin",
            GroupStatus.Suspended => "is suspended by an admin",
            _ => $"is {group.Status}",
        };
        string reason = string.IsNullOrWhiteSpace(group.StatusReason) ? "" : $" ({group.StatusReason})";
        throw new ForbiddenException($"the group {group.Name} {why}{reason}: containers can't be created or started");
    }
}
