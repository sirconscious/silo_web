using System.Text.Json.Serialization;

namespace Silo.Api.Models;

/// <summary>Site roles (users.role).</summary>
public static class SiteRoles
{
    public const string User = "user";
    /// <summary>Manages every user, group and container.</summary>
    public const string Admin = "admin";
}

/// <summary>One row of the users table.</summary>
public class UserRecord
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    [JsonIgnore] public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = SiteRoles.User;
    public bool Disabled { get; set; }
    [JsonIgnore] public int TokenVersion { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    /// <summary>Logging in asks for a code from an authenticator app.</summary>
    public bool TwoFactorEnabled { get; set; }

    [JsonIgnore] public bool IsAdmin => Role == SiteRoles.Admin;
}

/// <summary>Group statuses (groups.status).</summary>
public static class GroupStatus
{
    /// <summary>Waiting for a site admin. No container can be created or started.</summary>
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Rejected = "rejected";
    /// <summary>Was active; an admin stopped it. Its containers are stopped.</summary>
    public const string Suspended = "suspended";

    public static readonly string[] All = [Pending, Active, Rejected, Suspended];
}

/// <summary>One row of the groups table (a tenant).</summary>
public class GroupRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = GroupStatus.Pending;
    public string StatusReason { get; set; } = "";
    public int MaxContainers { get; set; }
    public string MaxMemory { get; set; } = "";
    public int MaxCpuPercent { get; set; }
    public int MaxPids { get; set; }
    public long? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

/// <summary>A group as one user sees it: the group, their role, and counts.</summary>
public class GroupView : GroupRecord
{
    /// <summary>The caller's role in the group, or "admin" for a site admin who isn't a member.</summary>
    public string MyRole { get; set; } = "";
    /// <summary>What the caller may do here (see GroupRoles).</summary>
    public List<string> Permissions { get; set; } = [];
    public int ContainerCount { get; set; }
    public int MemberCount { get; set; }
    public string? OwnerName { get; set; }
    public string? OwnerEmail { get; set; }
}

/// <summary>A member of a group, with the user's name and email.</summary>
public class GroupMember
{
    public long GroupId { get; set; }
    public long UserId { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Blocked { get; set; }
    public DateTime JoinedAt { get; set; }
}

/// <summary>One user's membership, as the admin's user list shows it.</summary>
public class Membership
{
    public long GroupId { get; set; }
    public string GroupName { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Blocked { get; set; }
}

public static class InviteStatus
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Revoked = "revoked";
    /// <summary>Not stored: a pending invite past its expires_at.</summary>
    public const string Expired = "expired";
}

/// <summary>One row of group_invites, with the group's and the inviter's names.</summary>
public class InviteRecord
{
    public long Id { get; set; }
    public long GroupId { get; set; }
    public string GroupName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Role { get; set; } = "";
    [JsonIgnore] public string TokenHash { get; set; } = "";
    public long? InvitedBy { get; set; }
    public string? InvitedByName { get; set; }
    public string Status { get; set; } = InviteStatus.Pending;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RespondedAt { get; set; }
}

/// <summary>A user in the admin's list: the account and its groups.</summary>
public class AdminUserView
{
    public UserRecord User { get; set; } = new();
    public List<Membership> Groups { get; set; } = [];
}

// Request bodies.

public record SignupRequest(string? Email, string? Name, string? Password);
public record LoginRequest(string? Email, string? Password);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public record UpdateProfileRequest(string? Name);
/// <summary>A code from the authenticator app (6 digits), or one of the recovery codes.</summary>
public record TwoFactorCodeRequest(string? Code, string? RecoveryCode);

public record CreateGroupRequest(string? Name, string? Description);
public record UpdateGroupRequest(string? Name, string? Description);
public record InviteRequest(string? Email, string? Role);
public record ChangeRoleRequest(string? Role);
/// <summary>Admin only: puts an existing user straight into a group.</summary>
public record AddMemberRequest(string? Email, string? Role);

/// <summary>Admin: approve / reject / suspend a group, with an optional reason.</summary>
public record GroupStatusRequest(string? Status, string? Reason);
/// <summary>Admin: a group's quotas. Only the given fields change.</summary>
public record QuotaRequest(int? MaxContainers, string? MaxMemory, int? MaxCpuPercent, int? MaxPids);
/// <summary>Admin: change a user's site role or disable them.</summary>
public record AdminUpdateUserRequest(string? Role, bool? Disabled, string? Name);
