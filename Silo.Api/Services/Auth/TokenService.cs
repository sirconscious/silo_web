using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Silo.Api.Models;

namespace Silo.Api.Services.Auth;

/// <summary>
/// Login tokens: a JWT signed with HMAC-SHA256, sent to the browser in an
/// httpOnly cookie. JavaScript can't read it (so an XSS can't steal it), and
/// the browser sends it by itself on every API call and on the shell's
/// WebSocket.
/// </summary>
public class TokenService(AuthSettings settings)
{
    public const string CookieName = "silo_auth";
    public const string Issuer = "silo";
    public const string TokenVersionClaim = "tv";

    /// <summary>
    /// Between the password and the authenticator code: a 5-minute token in
    /// its own cookie, with another audience, so it can't be used as a login.
    /// </summary>
    public const string PendingCookieName = "silo_2fa";
    private const string PendingAudience = "silo-2fa";
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(5);

    public string Create(UserRecord user) => Create(user, Issuer, settings.Lifetime);

    private string Create(UserRecord user, string audience, TimeSpan lifetime)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(TokenVersionClaim, user.TokenVersion.ToString()),
        };
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.Add(lifetime),
            signingCredentials: new SigningCredentials(settings.SigningKey, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Sets the login cookie on the response.</summary>
    public void SignIn(HttpResponse response, UserRecord user) =>
        response.Cookies.Append(CookieName, Create(user), CookieOptions(DateTimeOffset.UtcNow.Add(settings.Lifetime)));

    public void SignOut(HttpResponse response) =>
        response.Cookies.Delete(CookieName, CookieOptions(null));

    /// <summary>Password was right, the code is still needed.</summary>
    public void SetPending(HttpResponse response, UserRecord user) =>
        response.Cookies.Append(PendingCookieName, Create(user, PendingAudience, PendingLifetime),
            CookieOptions(DateTimeOffset.UtcNow.Add(PendingLifetime)));

    public void ClearPending(HttpResponse response) =>
        response.Cookies.Delete(PendingCookieName, CookieOptions(null));

    /// <summary>The user id and token version of a valid pending token, or null.</summary>
    public (long UserId, int TokenVersion)? ReadPending(HttpRequest request)
    {
        string? token = request.Cookies[PendingCookieName];
        if (string.IsNullOrEmpty(token)) return null;
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        try
        {
            ClaimsPrincipal p = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = PendingAudience,
                IssuerSigningKey = settings.SigningKey,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.FromSeconds(30),
            }, out _);
            return long.TryParse(p.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out long id)
                && int.TryParse(p.FindFirst(TokenVersionClaim)?.Value, out int tv)
                ? (id, tv)
                : null;
        }
        catch (SecurityTokenException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private CookieOptions CookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        // Lax: sent when the user browses Silo, not on forms or fetches
        // started by other sites (CSRF). localhost:3000 and localhost:5014
        // are the same site, so the UI's fetches carry it.
        SameSite = SameSiteMode.Lax,
        // Only over HTTPS when the API is served over HTTPS (Auth:SecureCookie).
        Secure = settings.SecureCookie,
        Path = "/",
        Expires = expires,
        IsEssential = true,
    };
}

/// <summary>Login settings, read once at startup (Program.cs).</summary>
public class AuthSettings
{
    public required SymmetricSecurityKey SigningKey { get; init; }
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromDays(7);
    public bool SecureCookie { get; init; }
}
