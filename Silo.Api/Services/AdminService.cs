using Silo.Api.Dao;
using Silo.Api.Models;
using Silo.Api.Services.Auth;

namespace Silo.Api.Services;

/// <summary>Site administration of users. Groups are in GroupService (Admin* methods).</summary>
public class AdminService(CurrentUser me, IUserDao users, IGroupDao groups, TwoFactorService twoFactor, ILogger<AdminService> logger)
{
    /// <summary>Turns off a user's two-factor login (lost phone and recovery codes). They log in with the password alone.</summary>
    public async Task<AdminUserView> ResetTwoFactorAsync(long id)
    {
        RequireAdmin();
        UserRecord user = await users.GetByIdAsync(id) ?? throw new NotFoundException($"user {id} not found");
        if (!await twoFactor.ResetAsync(id)) throw new ConflictException($"{user.Email} doesn't use two-factor login");
        user.TwoFactorEnabled = false;
        logger.LogInformation("admin {Admin} reset the two-factor login of user {Id}", me.Id, id);
        return new AdminUserView { User = user, Groups = (await groups.GetAllMembershipsAsync()).GetValueOrDefault(id) ?? [] };
    }

    public async Task<List<AdminUserView>> UsersAsync()
    {
        RequireAdmin();
        Dictionary<long, List<Membership>> memberships = await groups.GetAllMembershipsAsync();
        return (await users.GetAllAsync())
            .Select(u => new AdminUserView { User = u, Groups = memberships.GetValueOrDefault(u.Id) ?? [] })
            .ToList();
    }

    /// <summary>Changes a user's site role, name, or disables them (which logs them out everywhere).</summary>
    public async Task<AdminUserView> UpdateUserAsync(long id, AdminUpdateUserRequest request)
    {
        RequireAdmin();
        UserRecord user = await users.GetByIdAsync(id) ?? throw new NotFoundException($"user {id} not found");
        if (request.Role != null)
        {
            string role = request.Role.Trim().ToLowerInvariant();
            if (role is not (SiteRoles.User or SiteRoles.Admin)) throw new ArgumentException("role must be user or admin");
            if (id == me.Id && role != SiteRoles.Admin) throw new ConflictException("you can't remove your own admin role");
            user.Role = role;
        }
        if (request.Disabled != null)
        {
            if (id == me.Id && request.Disabled.Value) throw new ConflictException("you can't disable your own account");
            if (request.Disabled.Value && !user.Disabled) user.TokenVersion++; // logged out at once
            user.Disabled = request.Disabled.Value;
        }
        if (request.Name != null)
        {
            string name = request.Name.Trim();
            if (name.Length is 0 or > 100) throw new ArgumentException("the name must be 1 to 100 characters");
            user.Name = name;
        }
        await users.UpdateAsync(user);
        logger.LogInformation("admin {Admin} updated user {Id}: role={Role} disabled={Disabled}", me.Id, id, user.Role, user.Disabled);
        return new AdminUserView { User = user, Groups = (await groups.GetAllMembershipsAsync()).GetValueOrDefault(id) ?? [] };
    }

    /// <summary>Deletes an account. Refused while they own a group (transfer or delete it first).</summary>
    public async Task DeleteUserAsync(long id)
    {
        RequireAdmin();
        if (id == me.Id) throw new ConflictException("you can't delete your own account");
        UserRecord user = await users.GetByIdAsync(id) ?? throw new NotFoundException($"user {id} not found");
        List<Membership> owned = ((await groups.GetAllMembershipsAsync()).GetValueOrDefault(id) ?? [])
            .Where(m => m.Role == GroupRoles.Owner).ToList();
        if (owned.Count > 0)
        {
            throw new ConflictException(
                $"{user.Email} owns {string.Join(", ", owned.Select(g => g.GroupName))}: give the ownership to someone else or delete the group first");
        }
        await users.DeleteAsync(id); // memberships go with it
        logger.LogInformation("admin {Admin} deleted user {Id} ({Email})", me.Id, id, user.Email);
    }

    private void RequireAdmin()
    {
        if (!me.IsAdmin) throw new ForbiddenException("only site administrators can do this");
    }
}
