using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Configuration.UserSecrets;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Silo.Api.Dao;
using Silo.Api.Data;
using Silo.Api.Models;
using Silo.Api.Services;
using Silo.Api.Services.Auth;
using Silo.Api.Services.Email;

// "Silo.Api make-admin <email>": makes an existing account a site admin, then exits.
bool makeAdmin = args is ["make-admin", ..];
string[] configArgs = makeAdmin ? args[Math.Min(2, args.Length)..] : args;

var builder = WebApplication.CreateBuilder(configArgs);
AddUserSecrets(builder.Configuration, configArgs);

// Postgres: one shared connection pool. The DAOs open a connection per query.
string connectionString = builder.Configuration.GetConnectionString("Silo")
    ?? throw new InvalidOperationException("missing ConnectionStrings:Silo in appsettings.json");
NpgsqlDataSource dataSource = NpgsqlDataSource.Create(connectionString);
await SchemaInitializer.ApplyAsync(dataSource);

if (makeAdmin)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("usage: Silo.Api make-admin <email>   (sign up in the web UI first)");
        return 1;
    }
    var auth = new AuthService(new UserDao(dataSource), Microsoft.Extensions.Logging.Abstractions.NullLogger<AuthService>.Instance);
    UserRecord admin = await auth.EnsureAdminAsync(args[1], password: null, name: null);
    await StartupTasks.MigrateLegacyContainersAsync(dataSource, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    await StartupTasks.AdoptOwnerlessGroupsAsync(dataSource);
    Console.WriteLine($"{admin.Email} is now a site admin.");
    return 0;
}

builder.Services.AddSingleton(dataSource);

// DAOs and the container services hold no per-request state, so one instance each.
builder.Services.AddSingleton<IContainerDao, ContainerDao>();
builder.Services.AddSingleton<IEventDao, EventDao>();
builder.Services.AddSingleton<IUserDao, UserDao>();
builder.Services.AddSingleton<IGroupDao, GroupDao>();
builder.Services.AddSingleton<IInviteDao, InviteDao>();
builder.Services.AddSingleton<ITwoFactorDao, TwoFactorDao>();
builder.Services.AddSingleton<ContainerService>();
builder.Services.AddSingleton<StatsService>();
builder.Services.AddSingleton<PackageService>();
builder.Services.AddSingleton<ReportService>();

// Accounts. The services that need "who is calling" are per request.
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<TwoFactorService>();
// Encrypts the two-factor secrets. Its keys live in Postgres (DbXmlRepository).
builder.Services.AddDataProtection().SetApplicationName("Silo");
builder.Services.Configure<KeyManagementOptions>(o => o.XmlRepository = new DbXmlRepository(dataSource));
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<AccessService>();
builder.Services.AddScoped<GroupService>();
builder.Services.AddScoped<InviteService>();
builder.Services.AddScoped<AdminService>();

// Email: Resend when a key is configured, otherwise the log (development).
bool resend = !string.IsNullOrWhiteSpace(builder.Configuration["Resend:ApiKey"]);
if (resend) builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>();
else builder.Services.AddSingleton<IEmailSender, LogEmailSender>();

// Login: a JWT in the httpOnly cookie "silo_auth" (or an Authorization:
// Bearer header, for scripts). After the signature and expiry are checked,
// the user is loaded from the database: a disabled user, or a token issued
// before a password change, is refused.
var authSettings = new AuthSettings
{
    SigningKey = new SymmetricSecurityKey(await StartupTasks.GetJwtKeyAsync(dataSource, builder.Configuration)),
    Lifetime = TimeSpan.FromHours(builder.Configuration.GetValue("Auth:LifetimeHours", 24 * 7)),
    SecureCookie = builder.Configuration.GetValue("Auth:SecureCookie", false),
};
builder.Services.AddSingleton(authSettings);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false; // keep "sub" as "sub"
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = TokenService.Issuer,
        ValidAudience = TokenService.Issuer,
        IssuerSigningKey = authSettings.SigningKey,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.FromMinutes(1),
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            string? cookie = ctx.Request.Cookies[TokenService.CookieName];
            if (!string.IsNullOrEmpty(cookie)) ctx.Token = cookie;
            return Task.CompletedTask;
        },
        OnTokenValidated = async ctx =>
        {
            IUserDao users = ctx.HttpContext.RequestServices.GetRequiredService<IUserDao>();
            string? sub = ctx.Principal?.FindFirst("sub")?.Value;
            string? version = ctx.Principal?.FindFirst(TokenService.TokenVersionClaim)?.Value;
            UserRecord? user = long.TryParse(sub, out long id) ? await users.GetByIdAsync(id) : null;
            if (user == null || user.Disabled || user.TokenVersion.ToString() != version)
            {
                ctx.Fail("this login is no longer valid");
                return;
            }
            ctx.HttpContext.Items[CurrentUser.ItemKey] = user;
        },
        OnChallenge = async ctx =>
        {
            ctx.HandleResponse();
            await Results.Problem(title: "Not logged in", statusCode: 401,
                    detail: ctx.AuthenticateFailure != null ? "your login expired: log in again" : "log in first")
                .ExecuteAsync(ctx.HttpContext);
        },
    };
});
// Every endpoint needs a login unless it says [AllowAnonymous].
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Slows down password guessing and invite spam.
builder.Services.AddRateLimiter(o =>
{
    int authPerMinute = builder.Configuration.GetValue("RateLimits:AuthPerMinute", 10);
    int invitesPerHour = builder.Configuration.GetValue("RateLimits:InvitesPerHour", 30);
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("invite", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("sub")?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = invitesPerHour, Window = TimeSpan.FromHours(1) }));
    o.OnRejected = async (ctx, token) =>
    {
        ctx.HttpContext.Response.StatusCode = 429;
        await Results.Problem(title: "Too many requests", statusCode: 429, detail: "wait a minute and try again")
            .ExecuteAsync(ctx.HttpContext);
    };
});

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// The Next.js frontend calls the API from the browser, with the login cookie.
string[] origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()
    .AllowCredentials()
    .WithExposedHeaders("Content-Disposition"))); // the PDF report's file name

var app = builder.Build();

if (!Environment.IsPrivilegedProcess)
{
    app.Logger.LogWarning("Not running as root: listing works, but start/stop/delete will fail with 503. Run with sudo.");
}
app.Logger.LogInformation(resend
    ? "Email: sending with Resend as {From}"
    : "Email: no Resend:ApiKey configured, emails are written to this log instead ({From})",
    app.Configuration["Email:From"] ?? "Silo <onboarding@resend.dev>");
if (resend && !app.Configuration["Resend:ApiKey"]!.Trim().StartsWith("re_", StringComparison.Ordinal))
{
    // Resend keys start with "re_"; anything else is refused with 401 at the first email.
    app.Logger.LogWarning("Email: Resend:ApiKey doesn't look like a Resend API key (they start with \"re_\"); invitation emails will fail");
}

// First admin from configuration (Admin:Email + Admin:Password), then the
// containers made before groups existed, then the network rules.
if (app.Configuration["Admin:Email"] is { Length: > 0 } adminEmail)
{
    await app.Services.GetRequiredService<AuthService>()
        .EnsureAdminAsync(adminEmail, app.Configuration["Admin:Password"], app.Configuration["Admin:Name"]);
}
await StartupTasks.MigrateLegacyContainersAsync(dataSource, app.Logger);
await StartupTasks.AdoptOwnerlessGroupsAsync(dataSource);
await app.Services.GetRequiredService<ContainerService>().RestoreIsolationAsync();

// Turns exceptions into JSON problem details with the right status code.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    Exception? e = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    (int status, string title) = e switch
    {
        NotFoundException => (404, "Not found"),
        UnauthorizedException => (401, "Not logged in"),
        ForbiddenException => (403, "Not allowed"),
        QuotaException => (403, "Over the group's quota"),
        ConflictException => (409, "Conflict"),
        ArgumentException => (400, "Invalid value"),
        InvalidOperationException => (409, "Not possible in the container's current state"),
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => (409, "Already exists"),
        NotRootException => (503, "Not running as root"),
        ForbiddenOriginException => (403, "Forbidden"),
        PackageException => (422, "Package operation failed"),
        ContainerActionException ce => (ce.Status, ce.Title),
        EmailException => (502, "Email failed"),
        _ => (500, "Engine or database error"),
    };
    context.Response.StatusCode = status;
    // apk's output tells the user what went wrong (e.g. "no such package").
    // An engine failure: "code" for the UI, "output" for the raw details.
    var extensions = e switch
    {
        PackageException pe => new Dictionary<string, object?> { ["output"] = pe.Output },
        ContainerActionException ce => new Dictionary<string, object?> { ["code"] = ce.Code, ["output"] = ce.Output },
        _ => null,
    };
    await Results.Problem(title: title, detail: e?.Message, statusCode: status, extensions: extensions)
        .ExecuteAsync(context);
}));

app.UseCors();

// CSRF guard: a request that changes something and comes from a web page
// must come from one of our origins. (SameSite=Lax already keeps the cookie
// off other sites' requests; this also covers other ports of localhost.)
app.Use(async (context, next) =>
{
    string method = context.Request.Method;
    string? origin = context.Request.Headers.Origin;
    if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && origin != null && !origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = 403;
        await Results.Problem(title: "Forbidden", statusCode: 403, detail: $"origin {origin} is not allowed")
            .ExecuteAsync(context);
        return;
    }
    await next();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapOpenApi().AllowAnonymous(); // the API description, at /openapi/v1.json
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", root = Environment.IsPrivilegedProcess }))
    .AllowAnonymous();
// Live usage of the host and the containers of a group (every container for
// an admin without groupId). The Monitor page polls it every second.
app.MapGet("/api/stats", async (long? groupId, AccessService access, StatsService stats) =>
    await stats.GetAllAsync(await access.ScopeAsync(groupId)));
// PDF report of a group's containers (or every container, admins).
app.MapGet("/api/report.pdf", async (long? groupId, AccessService access, ReportService reports, CancellationToken token) =>
{
    string? title = null;
    if (groupId != null) title = (await access.GroupAsync(groupId.Value, GroupPermission.View)).Group.Name;
    else await access.ScopeAsync(null); // admins only
    string name = title == null ? "silo-report" : $"silo-{FileSafe(title)}";
    return Results.File(await reports.BuildAsync(groupId, null, token, title), "application/pdf", ReportFileName(name));
});

app.Run();
return 0;

static string ReportFileName(string name) =>
    $"{name}-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}.pdf";

static string FileSafe(string s) =>
    new string(s.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray()).Trim('-');

// User secrets (dotnet user-secrets) hold the Resend key. ASP.NET only loads
// them in Development, and under sudo HOME is root's, so they are added here
// from the developer's home too (SUDO_USER). Environment variables and the
// command line are added again after them, so they still win.
static void AddUserSecrets(ConfigurationManager config, string[] args)
{
    string? id = typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()?.UserSecretsId;
    if (id == null) return;
    var paths = new List<string>();
    string? sudoUser = Environment.GetEnvironmentVariable("SUDO_USER");
    if (!string.IsNullOrEmpty(sudoUser) && sudoUser != "root" && HomeOf(sudoUser) is { } home)
    {
        paths.Add(Path.Combine(home, ".microsoft", "usersecrets", id, "secrets.json"));
    }
    paths.Add(PathHelper.GetSecretsPathFromSecretsId(id));
    foreach (string path in paths.Distinct())
    {
        config.AddJsonFile(path, optional: true, reloadOnChange: false);
    }
    config.AddEnvironmentVariables();
    config.AddCommandLine(args);
}

// The home folder of a user, from /etc/passwd ("name:x:uid:gid:info:home:shell").
static string? HomeOf(string user)
{
    try
    {
        return File.ReadLines("/etc/passwd")
            .Select(line => line.Split(':'))
            .FirstOrDefault(f => f.Length >= 6 && f[0] == user)?[5];
    }
    catch (IOException)
    {
        return null;
    }
}
