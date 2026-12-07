using System.Net;

namespace Silo.Api.Services.Email;

/// <summary>The emails Silo sends. Every value from users is HTML-encoded.</summary>
public static class EmailTemplates
{
    public static EmailMessage Invite(
        string to, string groupName, string inviterName, string role, string link, DateTime expiresAt)
    {
        string roleText = RoleText(role);
        string expires = expiresAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'");
        string subject = $"{inviterName} invited you to {groupName} on Silo";
        string text = $"""
            {inviterName} invited you to join the group "{groupName}" on Silo as {roleText}.

            Accept or decline the invitation here:
            {link}

            You need a Silo account with this email address ({to}). The link expires on {expires}.
            You can also find the invitation under Notifications once you are logged in.
            """;
        string html = Layout($"""
            <p><strong>{H(inviterName)}</strong> invited you to join the group
            <strong>{H(groupName)}</strong> on Silo as <strong>{H(roleText)}</strong>.</p>
            <p style="margin:28px 0">
              <a href="{H(link)}" style="background:#18181b;color:#fff;padding:10px 18px;border-radius:6px;text-decoration:none;font-weight:600">View the invitation</a>
            </p>
            <p style="color:#71717a;font-size:13px">You need a Silo account with this email address ({H(to)}).
            The link expires on {H(expires)}. You can also find the invitation under
            <em>Notifications</em> once you are logged in.</p>
            <p style="color:#71717a;font-size:12px">If the button doesn't work, open this link: {H(link)}</p>
            """);
        return new EmailMessage(to, subject, html, text);
    }

    public static EmailMessage GroupReviewed(string to, string groupName, string status, string reason, string link)
    {
        string what = status switch
        {
            "active" => "was approved: you can now create containers in it",
            "rejected" => "was rejected by an administrator",
            "suspended" => "was suspended by an administrator: its containers were stopped",
            _ => $"is now {status}",
        };
        string because = string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason}";
        string subject = $"Your Silo group {groupName} {(status == "active" ? "was approved" : $"is {status}")}";
        string text = $"Your group \"{groupName}\" {what}.{because}\n\n{link}\n";
        string html = Layout($"""
            <p>Your group <strong>{H(groupName)}</strong> {H(what)}.</p>
            {(because == "" ? "" : $"<p>{H(because.Trim())}</p>")}
            <p><a href="{H(link)}">Open Silo</a></p>
            """);
        return new EmailMessage(to, subject, html, text);
    }

    private static string RoleText(string role) => role switch
    {
        "coowner" => "co-owner",
        "supervisor" => "supervisor (read only)",
        _ => role,
    };

    private static string Layout(string body) => $"""
        <div style="font-family:system-ui,-apple-system,Segoe UI,sans-serif;max-width:520px;margin:0 auto;padding:24px;color:#18181b">
          <p style="font-weight:700;font-size:18px;margin:0 0 20px">Silo</p>
          {body}
        </div>
        """;

    private static string H(string s) => WebUtility.HtmlEncode(s);
}
