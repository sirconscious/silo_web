namespace Silo.Api.Services.Auth;

/// <summary>What someone may do in a group. A role is a set of these.</summary>
[Flags]
public enum GroupPermission
{
    None = 0,
    /// <summary>List and read containers, monitor, logs, CSV and PDF exports.</summary>
    View = 1,
    /// <summary>Create, delete, start, stop, change limits, install packages.</summary>
    Operate = 2,
    /// <summary>Open a web shell (root inside the container, so it is write access).</summary>
    Shell = 4,
    /// <summary>Invite, kick, block, change roles.</summary>
    ManageMembers = 8,
    /// <summary>Rename the group, delete it.</summary>
    ManageGroup = 16,
}

/// <summary>
/// The roles inside a group and what each one may do. To add a role (for
/// example "member" = View + Operate without Shell), add a constant, a line in
/// Permissions, and its place in Order. The database stores the name only.
/// </summary>
public static class GroupRoles
{
    /// <summary>Everything, including members. Exactly one per group.</summary>
    public const string Owner = "owner";
    /// <summary>All container work, but not the members.</summary>
    public const string CoOwner = "coowner";
    /// <summary>Read only: sees the containers, the monitor and the logs.</summary>
    public const string Supervisor = "supervisor";

    public const GroupPermission All =
        GroupPermission.View | GroupPermission.Operate | GroupPermission.Shell |
        GroupPermission.ManageMembers | GroupPermission.ManageGroup;

    private static readonly Dictionary<string, GroupPermission> Permissions = new()
    {
        [Owner] = All,
        [CoOwner] = GroupPermission.View | GroupPermission.Operate | GroupPermission.Shell,
        [Supervisor] = GroupPermission.View,
    };

    /// <summary>Most powerful first (member lists are sorted this way).</summary>
    public static readonly string[] Order = [Owner, CoOwner, Supervisor];

    /// <summary>The roles an owner can give with an invite (not owner: ownership is transferred).</summary>
    public static readonly string[] Invitable = [CoOwner, Supervisor];

    public static bool Exists(string role) => Permissions.ContainsKey(role);

    public static GroupPermission Of(string role) => Permissions.GetValueOrDefault(role);

    /// <summary>The permission names for the UI ("view", "operate"...).</summary>
    public static List<string> Names(GroupPermission p) =>
        Enum.GetValues<GroupPermission>()
            .Where(f => f != GroupPermission.None && p.HasFlag(f))
            .Select(f => char.ToLowerInvariant(f.ToString()[0]) + f.ToString()[1..])
            .ToList();

    public static int Rank(string role)
    {
        int i = Array.IndexOf(Order, role);
        return i < 0 ? Order.Length : i;
    }
}
