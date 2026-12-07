using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Silo.Api.Dao;
using Silo.Api.Models;
using Silo.Api.Services.Auth;

namespace Silo.Api.Controllers;

/// <summary>
/// The events of every container (the Logs page): server-side pages, filters
/// and a CSV export. Pages use the event id as a cursor (keyset pagination).
/// </summary>
[ApiController]
[Route("api/events")]
public class EventsController(IEventDao events, AccessService access) : ControllerBase
{
    /// <summary>
    /// One page, newest first. groupId: the group (required unless site
    /// admin). Filters: containerId, type (repeatable), from, to (ISO dates),
    /// q (text). Where: nothing (newest page), before={id} (older page),
    /// after={id} (newer page) or last=true (oldest page).
    /// </summary>
    [HttpGet]
    public async Task<EventPage> Search([FromQuery] EventQueryParams p) =>
        await events.SearchAsync(p.ToQuery(await access.ScopeAsync(p.GroupId)));

    /// <summary>The event types that exist (for the type filter).</summary>
    [HttpGet("types")]
    public Task<List<string>> Types() => events.GetTypesAsync();

    /// <summary>
    /// Every event matching the filters as CSV, newest first. Rows are
    /// streamed from Postgres to the response: nothing is held in memory.
    /// </summary>
    [HttpGet("export.csv")]
    public async Task Export([FromQuery] EventQueryParams p, CancellationToken token)
    {
        EventQuery query = p.ToQuery(await access.ScopeAsync(p.GroupId));
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"silo-logs-{stamp}.csv\"";

        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(false), 64 * 1024);
        await writer.WriteAsync("id,time,container_id,hostname,type,message\r\n");
        int rows = 0;
        await foreach (EventRow e in events.StreamAsync(query, token))
        {
            await writer.WriteAsync(string.Join(',',
                e.Id.ToString(CultureInfo.InvariantCulture),
                e.CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                Csv(e.ContainerId),
                Csv(e.Hostname),
                Csv(e.Type),
                Csv(e.Message)) + "\r\n");
            // Send what we have now and then, so a big export starts downloading at once.
            if (++rows % 1000 == 0) await writer.FlushAsync(token);
        }
    }

    /// <summary>
    /// One CSV field (RFC 4180): quoted when it holds a comma, quote or line
    /// break, with quotes doubled. A field that a spreadsheet would run as a
    /// formula (=, +, -, @, tab, CR) gets a leading ' so it stays text.
    /// </summary>
    private static string Csv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        if (value.IndexOfAny([',', '"', '\n', '\r']) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}

/// <summary>The query string of GET /api/events and /api/events/export.csv.</summary>
public class EventQueryParams
{
    public long? GroupId { get; set; }
    public string? ContainerId { get; set; }
    /// <summary>Repeat for several types: ?type=started&amp;type=stopped.</summary>
    public string[]? Type { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? Q { get; set; }
    public long? Before { get; set; }
    public long? After { get; set; }
    public bool Last { get; set; }
    public int Limit { get; set; } = 50;

    /// <summary>groupId: the checked scope (never the raw query value).</summary>
    public EventQuery ToQuery(long? groupId) => new()
    {
        GroupId = groupId,
        ContainerId = ContainerId,
        Types = (Type ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct().ToList(),
        From = From,
        To = To,
        Search = Q,
        Before = Before,
        After = After,
        Last = Last,
        Limit = Limit,
    };
}
