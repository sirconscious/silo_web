using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Silo.Api.Services.Email;

public record EmailMessage(string To, string Subject, string Html, string Text);

/// <summary>Sends emails. Behind an interface so the provider can change.</summary>
public interface IEmailSender
{
    /// <summary>Throws if the email couldn't be sent.</summary>
    Task SendAsync(EmailMessage message, CancellationToken token = default);
}

/// <summary>
/// Sends through Resend's HTTP API (https://resend.com/docs/api-reference/emails/send-email).
/// The key comes from configuration (Resend:ApiKey, kept in user-secrets or
/// an environment variable, never in a file of the repo).
/// </summary>
public class ResendEmailSender(HttpClient http, IConfiguration config, ILogger<ResendEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken token = default)
    {
        string from = config["Email:From"] ?? "Silo <onboarding@resend.dev>";
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
        {
            Content = JsonContent.Create(new
            {
                from,
                to = new[] { message.To },
                subject = message.Subject,
                html = message.Html,
                text = message.Text,
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["Resend:ApiKey"]);
        using HttpResponseMessage response = await http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
        {
            // Resend's error body says what's wrong (e.g. the test sender only
            // delivers to the account's own address). It never contains the key.
            string body = await response.Content.ReadAsStringAsync(token);
            throw new EmailException($"Resend refused the email ({(int)response.StatusCode}): {Trim(body)}");
        }
        logger.LogInformation("email '{Subject}' sent to {To}", message.Subject, message.To);
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] : s;
}

/// <summary>
/// Used when no Resend key is configured: writes the email to the log
/// instead (the invite link can be copied from there during development).
/// </summary>
public class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken token = default)
    {
        logger.LogWarning("No Resend:ApiKey configured, email not sent. To: {To}, subject: {Subject}\n{Text}",
            message.To, message.Subject, message.Text);
        return Task.CompletedTask;
    }
}

public class EmailException(string message) : Exception(message);
