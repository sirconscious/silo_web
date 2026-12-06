using Microsoft.AspNetCore.Diagnostics;
using Npgsql;
using Silo.Api.Dao;
using Silo.Api.Data;
using Silo.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Postgres: one shared connection pool. The DAOs open a connection per query.
string connectionString = builder.Configuration.GetConnectionString("Silo")
    ?? throw new InvalidOperationException("missing ConnectionStrings:Silo in appsettings.json");
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));

// DAOs and the service hold no per-request state, so one instance each.
builder.Services.AddSingleton<IContainerDao, ContainerDao>();
builder.Services.AddSingleton<IEventDao, EventDao>();
builder.Services.AddSingleton<ContainerService>();
builder.Services.AddSingleton<StatsService>();
builder.Services.AddSingleton<PackageService>();
builder.Services.AddSingleton<ReportService>();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// The Next.js frontend (dev server) calls the API from the browser.
string[] origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()
    .WithExposedHeaders("Content-Disposition"))); // the PDF report's file name

var app = builder.Build();

if (!Environment.IsPrivilegedProcess)
{
    app.Logger.LogWarning("Not running as root: listing works, but start/stop/delete will fail with 503. Run with sudo.");
}

await SchemaInitializer.ApplyAsync(app.Services.GetRequiredService<NpgsqlDataSource>());

// Turns exceptions into JSON problem details with the right status code.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    Exception? e = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    (int status, string title) = e switch
    {
        NotFoundException => (404, "Not found"),
        ArgumentException => (400, "Invalid value"),
        InvalidOperationException => (409, "Not possible in the container's current state"),
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => (409, "Already exists"),
        NotRootException => (503, "Not running as root"),
        ForbiddenOriginException => (403, "Forbidden"),
        PackageException => (422, "Package operation failed"),
        _ => (500, "Engine or database error"),
    };
    context.Response.StatusCode = status;
    // apk's output tells the user what went wrong (e.g. "no such package").
    var extensions = e is PackageException pe ? new Dictionary<string, object?> { ["output"] = pe.Output } : null;
    await Results.Problem(title: title, detail: e?.Message, statusCode: status, extensions: extensions)
        .ExecuteAsync(context);
}));

app.UseCors();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.MapOpenApi(); // the API description, at /openapi/v1.json
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", root = Environment.IsPrivilegedProcess }));
// Live usage of the host and every container (the Monitor page polls it every second).
app.MapGet("/api/stats", (StatsService stats) => stats.GetAllAsync());
// PDF report of every container: settings, usage, processes, packages, events.
app.MapGet("/api/report.pdf", async (ReportService reports, CancellationToken token) =>
    Results.File(await reports.BuildAsync(null, token), "application/pdf", ReportFileName("silo-report")));

app.Run();

static string ReportFileName(string name) =>
    $"{name}-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}.pdf";
