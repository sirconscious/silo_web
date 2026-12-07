using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Silo.Api.Dao;
using Silo.Api.Models;

namespace Silo.Api.Services.Auth;

/// <summary>Sign up, log in, change password. Passwords go through ASP.NET Core's PasswordHasher.</summary>
public class AuthService(IUserDao users, ILogger<AuthService> logger)
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;

    private static readonly PasswordHasher<UserRecord> Hasher = new();

    // Checked when the email is unknown, so a wrong email takes as long as a
    // wrong password (no "which emails have an account" by timing).
    private static readonly string DummyHash = Hasher.HashPassword(new UserRecord(), Guid.NewGuid().ToString());

    public async Task<UserRecord> SignupAsync(SignupRequest request)
    {
        string email = NormalizeEmail(request.Email);
        string name = CleanName(request.Name ?? "");
        CheckPassword(request.Password);
        if (await users.GetByEmailAsync(email) != null)
        {
            throw new ConflictException("an account with this email already exists");
        }
        var user = new UserRecord { Email = email, Name = name, Role = SiteRoles.User };
        user.PasswordHash = Hasher.HashPassword(user, request.Password!);
        await users.InsertAsync(user);
        logger.LogInformation("new account {Id} ({Email})", user.Id, user.Email);
        return user;
    }

    /// <summary>The user if the email and password match an enabled account; 401 otherwise.</summary>
    public async Task<UserRecord> LoginAsync(LoginRequest request)
    {
        const string wrong = "wrong email or password";
        string email = (request.Email ?? "").Trim().ToLowerInvariant();
        string password = request.Password ?? "";
        UserRecord? user = email == "" ? null : await users.GetByEmailAsync(email);
        if (user == null)
        {
            Hasher.VerifyHashedPassword(new UserRecord(), DummyHash, password);
            throw new UnauthorizedException(wrong);
        }
        PasswordVerificationResult result = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            throw new UnauthorizedException(wrong);
        }
        if (user.Disabled)
        {
            throw new ForbiddenException("this account is disabled: ask an administrator");
        }
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, password);
            await users.UpdateAsync(user);
        }
        await users.TouchLoginAsync(user.Id);
        return user;
    }

    /// <summary>Changes the password and logs out every other session (token version + 1).</summary>
    public async Task<UserRecord> ChangePasswordAsync(UserRecord user, ChangePasswordRequest request)
    {
        if (Hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "")
            == PasswordVerificationResult.Failed)
        {
            throw new ArgumentException("the current password is wrong");
        }
        CheckPassword(request.NewPassword);
        user.PasswordHash = Hasher.HashPassword(user, request.NewPassword!);
        user.TokenVersion++;
        await users.UpdateAsync(user);
        return user;
    }

    public async Task<UserRecord> UpdateProfileAsync(UserRecord user, UpdateProfileRequest request)
    {
        user.Name = CleanName(request.Name ?? "");
        await users.UpdateAsync(user);
        return user;
    }

    /// <summary>Creates an admin, or makes an existing account admin (startup seed and the make-admin command).</summary>
    public async Task<UserRecord> EnsureAdminAsync(string emailText, string? password, string? name)
    {
        string email = NormalizeEmail(emailText);
        UserRecord? user = await users.GetByEmailAsync(email);
        if (user == null)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new ArgumentException($"no account {email}: sign up first, or give a password to create it");
            }
            CheckPassword(password);
            user = new UserRecord { Email = email, Name = CleanName(name ?? "Admin"), Role = SiteRoles.Admin };
            user.PasswordHash = Hasher.HashPassword(user, password);
            await users.InsertAsync(user);
            logger.LogInformation("created admin account {Email}", email);
        }
        else if (!user.IsAdmin || user.Disabled)
        {
            user.Role = SiteRoles.Admin;
            user.Disabled = false;
            await users.UpdateAsync(user);
            logger.LogInformation("made {Email} an admin", email);
        }
        return user;
    }

    public static string NormalizeEmail(string? text)
    {
        string email = (text ?? "").Trim().ToLowerInvariant();
        if (email.Length is 0 or > 254 || !MailAddress.TryCreate(email, out MailAddress? parsed)
            || parsed.Address != email || !email.Contains('.', StringComparison.Ordinal))
        {
            throw new ArgumentException("invalid email address");
        }
        return email;
    }

    private static string CleanName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new ArgumentException("the name must be 1 to 100 characters");
        if (name.Any(char.IsControl)) throw new ArgumentException("the name can't contain control characters");
        return name;
    }

    private static void CheckPassword(string? password)
    {
        if (password == null || password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
        {
            throw new ArgumentException(
                $"the password must be {MinPasswordLength} to {MaxPasswordLength} characters");
        }
    }
}
