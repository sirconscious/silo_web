using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Silo.Api.Dao;
using Silo.Api.Models;
using Silo.Api.Services;
using Silo.Api.Services.Auth;

namespace Silo.Api.Controllers;

/// <summary>
/// Accounts: sign up, log in, log out, who am I. A successful sign up or log
/// in sets the httpOnly login cookie (see TokenService); the body is the user.
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController(
    AuthService auth, TwoFactorService twoFactor, TokenService tokens, IUserDao users, CurrentUser me) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("signup")]
    public async Task<ActionResult<UserRecord>> Signup(SignupRequest request)
    {
        UserRecord user = await auth.SignupAsync(request);
        tokens.SignIn(Response, user);
        return StatusCode(201, user);
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        UserRecord user = await auth.LoginAsync(request);
        if (user.TwoFactorEnabled)
        {
            // Right password; the session starts only after the code (POST login/2fa).
            tokens.SignOut(Response);
            tokens.SetPending(Response, user);
            return Ok(new { twoFactorRequired = true });
        }
        tokens.SignIn(Response, user);
        return Ok(user);
    }

    /// <summary>Second step of a login with two-factor: { code } or { recoveryCode }.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("login/2fa")]
    public async Task<UserRecord> LoginTwoFactor(TwoFactorCodeRequest request)
    {
        var pending = tokens.ReadPending(Request)
            ?? throw new UnauthorizedException("the login timed out: enter your password again");
        UserRecord? user = await users.GetByIdAsync(pending.UserId);
        if (user == null || user.Disabled || user.TokenVersion != pending.TokenVersion || !user.TwoFactorEnabled)
        {
            tokens.ClearPending(Response);
            throw new UnauthorizedException("the login timed out: enter your password again");
        }
        await twoFactor.VerifyAsync(user, request, login: true);
        tokens.ClearPending(Response);
        tokens.SignIn(Response, user);
        return user;
    }

    /// <summary>Removes the cookie. Works even when the login already expired.</summary>
    [AllowAnonymous]
    [HttpPost("logout")]
    public IActionResult Logout()
    {
        tokens.SignOut(Response);
        return NoContent();
    }

    [HttpGet("me")]
    public UserRecord Me() => me.User;

    [HttpPatch("me")]
    public Task<UserRecord> UpdateProfile(UpdateProfileRequest request) => auth.UpdateProfileAsync(me.User, request);

    /// <summary>Changes the password. Other sessions are logged out; this one gets a new cookie.</summary>
    [EnableRateLimiting("auth")]
    [HttpPost("password")]
    public async Task<UserRecord> ChangePassword(ChangePasswordRequest request)
    {
        UserRecord user = await auth.ChangePasswordAsync(me.User, request);
        tokens.SignIn(Response, user);
        return user;
    }

    // Two-factor login (Account page).

    [HttpGet("2fa")]
    public Task<TwoFactorStatus> TwoFactorStatus() => twoFactor.StatusAsync(me.User);

    /// <summary>A new secret as a QR code. Nothing changes until it is confirmed with a code.</summary>
    [HttpPost("2fa/setup")]
    public Task<TwoFactorSetup> TwoFactorSetup() => twoFactor.BeginSetupAsync(me.User);

    /// <summary>{ code }: turns two-factor on and returns the recovery codes (shown once).</summary>
    [EnableRateLimiting("auth")]
    [HttpPost("2fa/enable")]
    public async Task<object> TwoFactorEnable(TwoFactorCodeRequest request)
    {
        List<string> codes = await twoFactor.EnableAsync(me.User, request);
        tokens.SignIn(Response, me.User); // other sessions were logged out, this one stays
        return new { recoveryCodes = codes };
    }

    /// <summary>{ code } or { recoveryCode }: turns two-factor off.</summary>
    [EnableRateLimiting("auth")]
    [HttpPost("2fa/disable")]
    public async Task<IActionResult> TwoFactorDisable(TwoFactorCodeRequest request)
    {
        await twoFactor.DisableAsync(me.User, request);
        return NoContent();
    }

    /// <summary>{ code } or { recoveryCode }: new recovery codes; the old ones stop working.</summary>
    [EnableRateLimiting("auth")]
    [HttpPost("2fa/recovery-codes")]
    public async Task<object> TwoFactorRecoveryCodes(TwoFactorCodeRequest request) =>
        new { recoveryCodes = await twoFactor.NewRecoveryCodesAsync(me.User, request) };
}
