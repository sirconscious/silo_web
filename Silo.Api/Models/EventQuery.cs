namespace Silo.Api.Models;

/// <summary>
/// Filters of the Logs page and of the CSV export (all optional), and where
/// the page starts. Pages use the event id as a cursor ("keyset"
/// pagination): page N costs the same as page 1, unlike OFFSET, which reads
/// and throws away every row before the page.
/// </summary>
public class EventQuery
{
    /// <summary>Only this group's events (null: every group, site admins only).</summary>
    public long? GroupId { get; set; }
    public string? ContainerId { get; set; }
    public List<string> Types { get; set; } = [];
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Text to find in the message or the hostname (case-insensitive).</summary>
    public string? Search { get; set; }

    /// <summary>Older page: events with an id below this one.</summary>
    public long? Before { get; set; }
    /// <summary>Newer page: events with an id above this one.</summary>
    public long? After { get; set; }
    /// <summary>The oldest events (last page).</summary>
    public bool Last { get; set; }
    public int Limit { get; set; } = 50;
}

/// <summary>One line of the Logs page: an event and its container's hostname.</summary>
public class EventRow
{
    public long Id { get; set; }
    public string ContainerId { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Type { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class EventPage
{
    /// <summary>Newest first.</summary>
    public List<EventRow> Items { get; set; } = [];
    /// <summary>Events matching the filters, all pages together.</summary>
    public long Total { get; set; }
    /// <summary>How many matching events are newer than this page (its position).</summary>
    public long Offset { get; set; }
    public bool HasNewer { get; set; }
    public bool HasOlder { get; set; }
}
