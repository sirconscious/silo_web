using Silo.Api.Models;

namespace Silo.Api.Services.Auth;

/// <summary>
/// The logged-in user of this request. The JWT handler (Program.cs) loads
/// the user from the database after checking the token, so a disabled or
/// deleted user, or a role change, takes effect on the next request.
/// </summary>
public class CurrentUser(IHttpContextAccessor http)
{
    public const string ItemKey = "silo.user";

    /// <summary>The user, or null when nobody is logged in.</summary>
    public UserRecord? Maybe => http.HttpContext?.Items[ItemKey] as UserRecord;

    public UserRecord User => Maybe ?? throw new UnauthorizedException("log in first");

    public long Id => User.Id;

    public bool IsAdmin => User.IsAdmin;
}
