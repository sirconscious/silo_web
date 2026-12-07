using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Silo.Api.Models;
using Silo.Api.Services.Auth;

namespace Silo.Api.Controllers;

/// <summary>
/// Accounts: sign up, log in, log out, who am I. A successful sign up or log
/// in sets the httpOnly login cookie (see TokenService); the body is the user.
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController(AuthService auth, TokenService tokens, CurrentUser me) : ControllerBase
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
    public async Task<UserRecord> Login(LoginRequest request)
    {
        UserRecord user = await auth.LoginAsync(request);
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
}
