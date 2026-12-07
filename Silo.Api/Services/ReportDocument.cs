using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// The PDF layout of the report (QuestPDF): host summary, a table of the
/// containers, then one page per container with its settings, usage against
/// its limits, top processes, installed packages and recent events.
/// </summary>
public static class ReportDocument
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Accent = "#2563eb";
    private const string Muted = "#6b7280";
    private const string Line = "#e5e7eb";

    static ReportDocument()
    {
        // Free for individuals and companies under $1M revenue (questpdf.com/license).
        QuestPDF.Settings.License = LicenseType.Community;
        // Only QuestPDF's bundled font (Lato) is used, so the PDF looks the same on any machine.
    }

    public static byte[] Render(Report report) => Document.Create(doc =>
    {
        doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(32);
            page.DefaultTextStyle(t => t.FontSize(9).FontColor("#111827"));

            page.Header().PaddingBottom(12).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(report.Single
                            ? $"Silo report: {report.Containers[0].Record.Hostname}"
                            : report.Title != null ? $"Silo report: {report.Title}" : "Silo report")
                        .FontSize(18).Bold();
                    if (report.Containers.Count > 0 && (report.Single || report.Title != null))
                        c.Item().Text($"Group: {report.Containers[0].Record.GroupName}").FontColor(Muted);
                    c.Item().Text($"Generated {Time(report.Time)} UTC").FontColor(Muted);
                });
                row.ConstantItem(140).AlignRight().AlignMiddle()
                    .Text(report.Single ? "1 container" : Plural(report.Containers.Count, "container"))
                    .FontColor(Muted);
            });

            page.Content().Column(col =>
            {
                col.Spacing(14);
                if (!report.Root)
                {
                    col.Item().Background("#fef3c7").Padding(8).Text(
                        "The API isn't running as root: usage and packages may be missing.");
                }
                col.Item().Element(c => HostSection(c, report.Host));
                if (!report.Single)
                {
                    col.Item().Element(c => SummaryTable(c, report.Containers));
                }
                if (report.Containers.Count == 0)
                {
                    col.Item().Text("No containers.").FontColor(Muted);
                }
                foreach (ContainerReport item in report.Containers)
                {
                    if (!report.Single) col.Item().PageBreak();
                    col.Item().Element(c => ContainerSection(c, item));
                }
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text("Silo container engine").FontColor(Muted).FontSize(8);
                row.RelativeItem().AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontColor(Muted).FontSize(8));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        });
    }).GeneratePdf();

    private static void HostSection(IContainer container, HostStats host)
    {
        container.Column(col =>
        {
            col.Spacing(6);
            col.Item().Element(Heading).Text("Host");
            col.Item().Row(row =>
            {
                row.Spacing(16);
                row.RelativeItem().Element(c => Meter(c, "CPU",
                    $"{Num(host.CpuPercent)} % of {host.CpuCount} cores", host.CpuPercent / 100));
                row.RelativeItem().Element(c => Meter(c, "Memory",
                    $"{Bytes(host.MemoryUsedBytes)} / {Bytes(host.MemoryTotalBytes)}",
                    Fraction(host.MemoryUsedBytes, host.MemoryTotalBytes)));
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("Load average").FontColor(Muted);
                    c.Item().Text(string.Join("  ", host.LoadAverage.Select(Num))).Bold();
                    c.Item().Text("1, 5 and 15 minutes").FontColor(Muted).FontSize(7);
                });
            });
        });
    }

    private static void SummaryTable(IContainer container, List<ContainerReport> items)
    {
        container.Column(col =>
        {
            col.Spacing(6);
            col.Item().Element(Heading).Text("Containers");
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(3);
                    c.RelativeColumn(2.4f);
                    c.RelativeColumn(1.6f);
                    c.RelativeColumn(2);
                    c.RelativeColumn(2.4f);
                    c.RelativeColumn(3);
                    c.RelativeColumn(1.6f);
                    c.RelativeColumn(1.4f);
                });
                table.Header(h =>
                {
                    foreach (string title in new[] { "Hostname", "ID", "Status", "IP", "CPU", "Memory", "PIDs", "Packages" })
                        h.Cell().Element(HeaderCell).Text(title);
                });
                foreach (ContainerReport item in items)
                {
                    ContainerRecord r = item.Record;
                    ContainerStats? s = item.Stats;
                    bool running = r.Status == ContainerStatus.Running;
                    table.Cell().Element(Cell).Text(r.Hostname).Bold();
                    table.Cell().Element(Cell).Text(r.Id);
                    table.Cell().Element(Cell).Element(c => Status(c, r.Status));
                    table.Cell().Element(Cell).Text(r.Ip);
                    table.Cell().Element(Cell).Text(running && s != null
                        ? $"{Num(s.CpuPercent)} / {r.CpuPercent} %"
                        : $"limit {r.CpuPercent} %");
                    table.Cell().Element(Cell).Text(running && s != null
                        ? $"{Bytes(s.MemoryBytes)} / {LimitBytes(s.MemoryLimitBytes, r.Memory)}"
                        : $"limit {r.Memory}");
                    table.Cell().Element(Cell).Text(running && s != null ? $"{s.Pids} / {r.MaxPids}" : $"max {r.MaxPids}");
                    table.Cell().Element(Cell).Text(item.Packages?.Count.ToString(Inv) ?? "—");
                }
            });
        });
    }

    private static void ContainerSection(IContainer container, ContainerReport item)
    {
        ContainerRecord r = item.Record;
        ContainerStats? s = item.Stats;
        bool running = r.Status == ContainerStatus.Running;

        container.Column(col =>
        {
            col.Spacing(12);
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(r.Hostname).FontSize(15).Bold();
                    c.Item().Text(r.Id).FontColor(Muted);
                });
                row.ConstantItem(80).AlignRight().AlignMiddle().Element(c => Status(c, r.Status));
            });

            // Settings
            col.Item().Column(c =>
            {
                c.Spacing(4);
                c.Item().Element(Heading).Text("Settings");
                c.Item().Table(table =>
                {
                    table.ColumnsDefinition(d =>
                    {
                        d.ConstantColumn(90);
                        d.RelativeColumn();
                        d.ConstantColumn(90);
                        d.RelativeColumn();
                    });
                    void Pair(string label, string value)
                    {
                        table.Cell().PaddingVertical(2).Text(label).FontColor(Muted);
                        table.Cell().PaddingVertical(2).Text(value);
                    }
                    Pair("IP address", r.Ip);
                    Pair("Memory limit", r.Memory);
                    Pair("CPU limit", $"{r.CpuPercent} % of a core");
                    Pair("Max processes", r.MaxPids.ToString(Inv));
                    Pair("Created", Time(r.CreatedAt));
                    Pair("Updated", Time(r.UpdatedAt));
                    Pair("Last started", Time(r.StartedAt));
                    Pair("Last stopped", Time(r.StoppedAt));
                });
            });

            // Usage
            col.Item().Column(c =>
            {
                c.Spacing(6);
                c.Item().Element(Heading).Text("Usage now");
                if (!running || s == null)
                {
                    c.Item().Text("Not running: no live usage.").FontColor(Muted);
                    return;
                }
                c.Item().Row(row =>
                {
                    row.Spacing(16);
                    row.RelativeItem().Element(e => Meter(e, "CPU",
                        $"{Num(s.CpuPercent)} % of {s.CpuLimitPercent} %", Fraction(s.CpuPercent, s.CpuLimitPercent)));
                    row.RelativeItem().Element(e => Meter(e, "Memory",
                        $"{Bytes(s.MemoryBytes)} of {LimitBytes(s.MemoryLimitBytes, r.Memory)}",
                        Fraction(s.MemoryBytes, s.MemoryLimitBytes ?? 0)));
                    row.RelativeItem().Element(e => Meter(e, "Processes",
                        $"{s.Pids} of {s.PidsLimit?.ToString(Inv) ?? "no limit"}", Fraction(s.Pids, s.PidsLimit ?? 0)));
                });
                c.Item().Element(e => MemorySplit(e, s));
                c.Item().Table(table =>
                {
                    table.ColumnsDefinition(d =>
                    {
                        d.ConstantColumn(90);
                        d.RelativeColumn();
                        d.ConstantColumn(90);
                        d.RelativeColumn();
                    });
                    void Pair(string label, string value)
                    {
                        table.Cell().PaddingVertical(2).Text(label).FontColor(Muted);
                        table.Cell().PaddingVertical(2).Text(value);
                    }
                    Pair("Memory peak", Bytes(s.MemoryPeakBytes));
                    Pair("Out-of-memory kills", s.OomKills.ToString(Inv));
                    Pair("Network in", $"{Bytes(s.NetRxBytes)} total, {Bytes((long)s.NetRxBytesPerSec)}/s");
                    Pair("Network out", $"{Bytes(s.NetTxBytes)} total, {Bytes((long)s.NetTxBytesPerSec)}/s");
                    Pair("CPU throttled", $"{s.CpuThrottledCount.ToString(Inv)} times");
                    Pair("Processes", item.ProcessCount.ToString(Inv));
                });
            });

            // Processes
            if (item.Processes.Count > 0)
            {
                col.Item().Column(c =>
                {
                    c.Spacing(4);
                    c.Item().Element(Heading).Text(item.ProcessCount > item.Processes.Count
                        ? $"Top {item.Processes.Count} of {item.ProcessCount} processes"
                        : "Processes");
                    c.Item().Table(table =>
                    {
                        table.ColumnsDefinition(d =>
                        {
                            d.ConstantColumn(40);
                            d.RelativeColumn(5);
                            d.ConstantColumn(40);
                            d.ConstantColumn(50);
                            d.ConstantColumn(60);
                            d.ConstantColumn(45);
                        });
                        table.Header(h =>
                        {
                            foreach (string title in new[] { "PID", "Command", "State", "CPU", "Memory", "Threads" })
                                h.Cell().Element(HeaderCell).Text(title);
                        });
                        foreach (ProcessStats p in item.Processes)
                        {
                            table.Cell().Element(Cell).Text((p.ContainerPid ?? p.Pid).ToString(Inv));
                            table.Cell().Element(Cell).Text(Shorten(string.IsNullOrEmpty(p.Command) ? p.Name : p.Command, 90))
                                .FontSize(8);
                            table.Cell().Element(Cell).Text(p.State);
                            table.Cell().Element(Cell).Text($"{Num(p.CpuPercent)} %");
                            table.Cell().Element(Cell).Text(Bytes(p.MemoryBytes));
                            table.Cell().Element(Cell).Text(p.Threads.ToString(Inv));
                        }
                    });
                });
            }

            // Packages
            col.Item().Column(c =>
            {
                c.Spacing(4);
                c.Item().Element(Heading).Text("Installed packages");
                if (item.Packages == null)
                {
                    c.Item().Text(item.PackagesError ?? "Not running: start the container to read its packages.")
                        .FontColor(Muted);
                    return;
                }
                List<PackageInfo> added = item.Packages
                    .Where(p => p.Explicit && !PackageService.Protected.Contains(p.Name))
                    .OrderBy(p => p.Name).ToList();
                c.Item().Text(
                    $"{Plural(item.Packages.Count, "package")} in total, {added.Count} added on top of the base system.")
                    .FontColor(Muted);
                if (added.Count > 0)
                {
                    c.Item().Element(e => PackageTable(e, added));
                }
                List<PackageInfo> rest = item.Packages.Except(added).OrderBy(p => p.Name).ToList();
                if (rest.Count > 0)
                {
                    c.Item().PaddingTop(4).Text("Base system and dependencies").SemiBold();
                    c.Item().Text(string.Join(", ", rest.Select(p => $"{p.Name} {p.Version}")))
                        .FontSize(7.5f).FontColor(Muted);
                }
            });

            // Events
            col.Item().Column(c =>
            {
                c.Spacing(4);
                c.Item().Element(Heading).Text($"Last {item.Events.Count} events");
                if (item.Events.Count == 0)
                {
                    c.Item().Text("No events.").FontColor(Muted);
                    return;
                }
                c.Item().Table(table =>
                {
                    table.ColumnsDefinition(d =>
                    {
                        d.ConstantColumn(100);
                        d.ConstantColumn(95);
                        d.RelativeColumn();
                    });
                    table.Header(h =>
                    {
                        foreach (string title in new[] { "Time (UTC)", "Type", "Message" })
                            h.Cell().Element(HeaderCell).Text(title);
                    });
                    foreach (ContainerEvent e in item.Events)
                    {
                        table.Cell().Element(Cell).Text(Time(e.CreatedAt));
                        table.Cell().Element(Cell).Text(e.Type).FontSize(8);
                        table.Cell().Element(Cell).Text(Shorten(e.Message, 400));
                    }
                });
            });
        });
    }

    private static void PackageTable(IContainer container, List<PackageInfo> list)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(d =>
            {
                d.RelativeColumn(2);
                d.RelativeColumn(1.5f);
                d.RelativeColumn(5);
            });
            table.Header(h =>
            {
                foreach (string title in new[] { "Package", "Version", "Description" })
                    h.Cell().Element(HeaderCell).Text(title);
            });
            foreach (PackageInfo p in list)
            {
                table.Cell().Element(Cell).Text(p.Name).SemiBold();
                table.Cell().Element(Cell).Text(p.Version);
                table.Cell().Element(Cell).Text(p.Description).FontColor(Muted);
            }
        });
    }

    /// <summary>Label, value and a bar that turns amber past 70 % and red past 90 %.</summary>
    private static void Meter(IContainer container, string label, string value, double fraction)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        string color = fraction >= 0.9 ? "#dc2626" : fraction >= 0.7 ? "#d97706" : Accent;
        container.Column(c =>
        {
            c.Spacing(3);
            c.Item().Row(r =>
            {
                r.RelativeItem().Text(label).FontColor(Muted);
                r.AutoItem().Text($"{Num(fraction * 100)} %").FontColor(Muted);
            });
            c.Item().Text(value).Bold();
            c.Item().Element(e => Bar(e, [(fraction, color)]));
        });
    }

    /// <summary>Memory split into processes, file cache and kernel, as one stacked bar.</summary>
    private static void MemorySplit(IContainer container, ContainerStats s)
    {
        long total = s.MemoryLimitBytes ?? Math.Max(s.MemoryBytes, 1);
        (string Label, long Bytes, string Color)[] parts =
        [
            ("processes", s.MemoryAnonBytes, Accent),
            ("file cache", s.MemoryFileBytes, "#0d9488"),
            ("kernel", s.MemoryKernelBytes, "#9333ea"),
        ];
        container.Column(c =>
        {
            c.Spacing(3);
            c.Item().Text("Memory split").FontColor(Muted);
            c.Item().Element(e => Bar(e, parts.Select(p => (Fraction(p.Bytes, total), p.Color)).ToArray()));
            c.Item().Row(r =>
            {
                r.Spacing(12);
                foreach (var p in parts)
                {
                    r.AutoItem().Row(x =>
                    {
                        x.AutoItem().PaddingTop(2).Width(7).Height(7).Background(p.Color);
                        x.AutoItem().PaddingLeft(4).Text($"{p.Label} {Bytes(p.Bytes)}").FontSize(8);
                    });
                }
            });
        });
    }

    private static void Bar(IContainer container, (double Fraction, string Color)[] segments)
    {
        container.Height(7).Background(Line).Row(row =>
        {
            double used = 0;
            foreach ((double f, string color) in segments)
            {
                double part = Math.Clamp(f, 0, 1 - used);
                if (part < 0.002) continue;
                row.RelativeItem((float)part).Background(color);
                used += part;
            }
            if (1 - used >= 0.002) row.RelativeItem((float)(1 - used));
        });
    }

    private static void Status(IContainer container, string status)
    {
        (string bg, string fg) = status switch
        {
            ContainerStatus.Running => ("#d1fae5", "#065f46"),
            ContainerStatus.Stopped => ("#f3f4f6", "#374151"),
            _ => ("#e0f2fe", "#075985"),
        };
        container.AlignLeft().Background(bg).PaddingHorizontal(6).PaddingVertical(1)
            .Text(status).FontColor(fg).FontSize(8).SemiBold();
    }

    private static IContainer Heading(IContainer c) =>
        c.BorderBottom(1).BorderColor(Line).PaddingBottom(3).DefaultTextStyle(t => t.FontSize(11).SemiBold());

    private static IContainer HeaderCell(IContainer c) =>
        c.BorderBottom(1).BorderColor("#d1d5db").PaddingVertical(3).PaddingRight(4)
            .DefaultTextStyle(t => t.SemiBold().FontColor(Muted).FontSize(8));

    private static IContainer Cell(IContainer c) =>
        c.BorderBottom(0.5f).BorderColor(Line).PaddingVertical(3).PaddingRight(4);

    private static double Fraction(double value, double max) => max > 0 ? value / max : 0;

    private static string Num(double v) => v.ToString(v >= 100 ? "0" : "0.#", Inv);

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    private static string Time(DateTime? t) =>
        t == null ? "—" : t.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv);

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string LimitBytes(long? bytes, string configured) => bytes == null ? configured : Bytes(bytes.Value);

    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB"];

    private static string Bytes(long bytes)
    {
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < Units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{bytes} B" : $"{v.ToString("0.0", Inv)} {Units[i]}";
    }
}
