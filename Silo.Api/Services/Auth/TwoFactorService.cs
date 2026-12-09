using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using OtpNet;
using Silo.Api.Dao;
using Silo.Api.Models;

namespace Silo.Api.Services.Auth;

/// <summary>What the Account page shows about two-factor login.</summary>
public class TwoFactorStatus
{
    public bool Enabled { get; set; }
    public DateTime? EnabledAt { get; set; }
    public int RecoveryCodesLeft { get; set; }
}

/// <summary>A new secret to scan: the QR code, and the same secret as text for typing it in.</summary>
public class TwoFactorSetup
{
    public string Secret { get; set; } = "";
    public string OtpAuthUri { get; set; } = "";
    public string QrPng { get; set; } = "";
}

/// <summary>
/// Two-factor login with an authenticator app (TOTP, RFC 6238: 6 digits,
/// 30 seconds, SHA-1, what Google Authenticator, Authy and others expect).
///
/// Setup: a random 160-bit secret is shown as a QR code and kept as
/// "pending"; it becomes active only after the user types a correct code,
/// so a scan that went wrong can't lock anyone out. Enabling gives 10
/// one-time recovery codes, shown once and stored as SHA-256 hashes. The
/// secrets are encrypted with ASP.NET Data Protection. A code is accepted
/// once (the last used time step is kept), with one step of clock drift
/// either way.
/// </summary>
public class TwoFactorService(ITwoFactorDao dao, IUserDao users, IDataProtectionProvider protection)
{
    public const string Issuer = "Silo";
    private const int RecoveryCodeCount = 10;
    private readonly IDataProtector protector = protection.CreateProtector("Silo.TwoFactor.Secret.v1");

    public async Task<TwoFactorStatus> StatusAsync(UserRecord user)
    {
        TotpRecord? t = await dao.GetAsync(user.Id);
        bool enabled = t is { Enabled: true };
        return new TwoFactorStatus
        {
            Enabled = enabled,
            EnabledAt = enabled ? t!.EnabledAt : null,
            RecoveryCodesLeft = enabled ? await dao.CountUnusedRecoveryCodesAsync(user.Id) : 0,
        };
    }

    public async Task<TwoFactorSetup> BeginSetupAsync(UserRecord user)
    {
        if (user.TwoFactorEnabled) throw new ConflictException("two-factor login is already on: turn it off first");
        byte[] secret = KeyGeneration.GenerateRandomKey(20);
        await dao.SetPendingAsync(user.Id, protector.Protect(Base32Encoding.ToString(secret)));
        string base32 = Base32Encoding.ToString(secret).TrimEnd('=');
        // otpauth://totp/Silo:alice@example.com?secret=...&issuer=Silo
        string label = Uri.EscapeDataString($"{Issuer}:{user.Email}");
        string uri = $"otpauth://totp/{label}?secret={base32}&issuer={Uri.EscapeDataString(Issuer)}&algorithm=SHA1&digits=6&period=30";
        return new TwoFactorSetup
        {
            Secret = string.Join(' ', base32.Chunk(4).Select(c => new string(c))),
            OtpAuthUri = uri,
            QrPng = QrCodes.PngDataUri(uri),
        };
    }

    /// <summary>Confirms the pending secret with a code; returns the recovery codes (shown once).</summary>
    public async Task<List<string>> EnableAsync(UserRecord user, TwoFactorCodeRequest request)
    {
        TotpRecord? t = await dao.GetAsync(user.Id);
        if (t is { Enabled: true }) throw new ConflictException("two-factor login is already on");
        if (t?.PendingSecret == null) throw new ArgumentException("start the setup first (scan the QR code)");
        long? step = Match(t.PendingSecret, request.Code);
        if (step == null) throw new ArgumentException("wrong code: check the time on your phone and try again");
        List<string> codes = NewRecoveryCodes();
        await dao.EnableAsync(user.Id, step.Value, codes.Select(HashCode));
        // Logs out the other sessions: from now on they would need the code.
        user.TokenVersion++;
        user.TwoFactorEnabled = true;
        await users.UpdateAsync(user);
        return codes;
    }

    /// <summary>
    /// Checks a code from the app, or a recovery code (used up). Throws 401
    /// when wrong. Used by the login's second step and to confirm changes.
    /// </summary>
    public async Task VerifyAsync(UserRecord user, TwoFactorCodeRequest request, bool login = false)
    {
        // At login a wrong code is "not logged in" (401); on the Account page
        // the user is logged in, so it's a bad request (400).
        Exception Wrong(string message) => login ? new UnauthorizedException(message) : new ArgumentException(message);
        TotpRecord? t = await dao.GetAsync(user.Id);
        if (t is not { Enabled: true, Secret: not null }) throw new ConflictException("two-factor login is off");
        if (!string.IsNullOrWhiteSpace(request.RecoveryCode))
        {
            if (await dao.TryUseRecoveryCodeAsync(user.Id, HashCode(NormalizeRecoveryCode(request.RecoveryCode))))
            {
                return;
            }
            throw Wrong("wrong or already used recovery code");
        }
        long? step = Match(t.Secret, request.Code);
        if (step == null || !await dao.TryUseStepAsync(user.Id, step.Value))
        {
            throw Wrong(step == null ? "wrong code" : "this code was already used: wait for the next one");
        }
    }

    public async Task DisableAsync(UserRecord user, TwoFactorCodeRequest request)
    {
        await VerifyAsync(user, request);
        await dao.DeleteAsync(user.Id);
        user.TwoFactorEnabled = false;
    }

    public async Task<List<string>> NewRecoveryCodesAsync(UserRecord user, TwoFactorCodeRequest request)
    {
        await VerifyAsync(user, request);
        List<string> codes = NewRecoveryCodes();
        await dao.ReplaceRecoveryCodesAsync(user.Id, codes.Select(HashCode));
        return codes;
    }

    /// <summary>Admin: turns a user's two-factor off (lost phone and recovery codes).</summary>
    public Task<bool> ResetAsync(long userId) => dao.DeleteAsync(userId);

    /// <summary>The time step the code is valid for (now, or one step before/after), or null.</summary>
    private long? Match(string protectedSecret, string? code)
    {
        code = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (code.Length != 6) return null;
        byte[] secret = Base32Encoding.ToBytes(protector.Unprotect(protectedSecret));
        var totp = new Totp(secret);
        return totp.VerifyTotp(code, out long step, new VerificationWindow(previous: 1, future: 1)) ? step : null;
    }

    // 10 characters from an alphabet without look-alikes (no 0/o, 1/l/i): about 50 bits each.
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    private static List<string> NewRecoveryCodes() =>
        Enumerable.Range(0, RecoveryCodeCount).Select(_ =>
        {
            string s = new(Enumerable.Range(0, 10).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
            return s[..5] + "-" + s[5..];
        }).ToList();

    private static string NormalizeRecoveryCode(string code) =>
        new string(code.Trim().ToLowerInvariant().Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()) is { Length: 10 } s
            ? s[..5] + "-" + s[5..]
            : code.Trim().ToLowerInvariant();

    private static string HashCode(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
