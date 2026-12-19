using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args.FirstOrDefault() is "--issue" or "--reconcile" or "--executor" or "--test-worker" ? [] : args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddWindowsService(options => options.ServiceName = "EquipmentAIPlatform");
var section = builder.Configuration.GetSection("Platform");
var settings = Settings.Read(section);
if (builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
    throw new InvalidOperationException("Only the configured Platform loopback listener is supported.");
var root = Path.GetFullPath(section["DataDir"] ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EquipmentAIPlatform"));
Directory.CreateDirectory(root);
var driver = section["RecoveryDriver"] ?? "off";
if (driver is not ("off" or "windows" or "lab" or "managed")) throw new InvalidOperationException("Unsupported recovery driver");
var revision = section["RecoveryRevision"] ?? "1";
Policy[] policies = driver == "managed" ? Managed.Read(section, settings).Select(m => new Policy(root, driver, revision, m)).ToArray()
    : [new Policy(root, driver, revision)];
var policy = policies[0];
if (args.FirstOrDefault() == "--issue")
{
    policy.Issue(args.Length == 2 ? args[1] : "");
    return;
}
if (args.FirstOrDefault() is "--executor" or "--test-worker")
{
    await RecoveryHost.Run(args[0], policies);
    return;
}
var journals = policies.Where(p => p.Enabled).ToDictionary(p => p.Target, p => new Journal(p));
var journal = journals.GetValueOrDefault(policy.Target);
using var single = new FileStream(Path.Combine(root, "platform.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
if (args.FirstOrDefault() == "--reconcile")
{
    using var lease = new FileStream(Path.Combine(root, "executor.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    if (driver == "managed") journal = args.Length == 3 ? journals.GetValueOrDefault(args[2]) : null;
    if (args.Length != (driver == "managed" ? 3 : 2) || journal == null || Console.IsInputRedirected) throw new InvalidOperationException("Interactive --reconcile <id> required");
    Console.WriteLine("Approver key (hidden), then press Enter:");
    var secret = new StringBuilder();
    while (true)
    {
        var c = Console.ReadKey(true);
        if (c.Key == ConsoleKey.Enter) break;
        if (c.Key == ConsoleKey.Backspace && secret.Length > 0) secret.Length--;
        else if (!char.IsControl(c.KeyChar) && secret.Length < 128) secret.Append(c.KeyChar);
    }
    Console.WriteLine("Record the verified worker state and audit review (no secrets):");
    if (!journal.Reconcile(args[1], "Bearer " + secret, Console.ReadLine()?.Trim() ?? ""))
        throw new InvalidOperationException("Reconciliation denied.");
    Console.WriteLine("Closed as failed. No command was sent.");
    return;
}
var keyPath = Path.Combine(root, "viewer.key");
if (!File.Exists(keyPath))
{
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    using var file = new FileStream(keyPath, options);
    file.Write(Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
}
var key = File.ReadAllText(keyPath).Trim();
if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new InvalidOperationException("Invalid viewer.key");
var expected = Encoding.ASCII.GetBytes("Bearer " + key);
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, settings.Port));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(_ => new Store(root, settings));
builder.Services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseProxy = false,
    UseCookies = false,
    PooledConnectionLifetime = TimeSpan.FromMinutes(2)
})
{ Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 16384 });
builder.Services.AddHostedService<MonitorWorker>();

var app = builder.Build();
app.Logger.LogInformation("Local portal http://127.0.0.1:{Port}/ai/ · viewer key file: {KeyFile}",
    settings.Port, keyPath);

static IResult Error(HttpContext ctx, int status, string code) =>
    Results.Json(new { code, message = code, trace_id = ctx.TraceIdentifier.Replace(':', '-') }, statusCode: status);

app.Use(async (ctx, next) =>
{
    var request = ctx.Request;
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'";
    if (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
        request.Host.Host is not ("localhost" or "127.0.0.1") || request.Host.Port != settings.Port ||
        request.Headers["Sec-Fetch-Site"] == "cross-site" ||
        (request.Headers.TryGetValue("Origin", out var origin) && origin != "http://" + request.Host))
    {
        if (HttpMethods.IsPost(request.Method) && journal != null)
        {
            var rejected = request.Path.StartsWithSegments("/ai/api/v1/managed/hermes") ? journals.GetValueOrDefault("hermes") : journal;
            try { rejected?.Denial("unknown", "LOCAL_ONLY"); }
            catch (Microsoft.Data.Sqlite.SqliteException) { /* Always reject. */ }
        }
        await Error(ctx, 403, "LOCAL_ONLY").ExecuteAsync(ctx);
        return;
    }
    if (request.Path.StartsWithSegments("/ai/api"))
    {
        var token = Encoding.UTF8.GetBytes(request.Headers.Authorization.ToString());
        var role = CryptographicOperations.FixedTimeEquals(token, expected) ? Policy.Viewer :
            policy.Identify(request.Headers.Authorization.ToString());
        if (role == null)
        {
            await Error(ctx, 401, "LOGIN_REQUIRED").ExecuteAsync(ctx);
            return;
        }
        ctx.Items["role"] = role;
        if (request.Path != "/ai/api/v1/session" && request.Query["project_id"] != "local")
        {
            await Error(ctx, 404, "NOT_FOUND").ExecuteAsync(ctx);
            return;
        }
    }
    try { await next(); }
    catch (Microsoft.Data.Sqlite.SqliteException) when (!ctx.Response.HasStarted)
    {
        await Error(ctx, 503, "STORE_UNAVAILABLE").ExecuteAsync(ctx);
    }
});

var api = app.MapGroup("/ai/api/v1");
Documents.Map(api, policy, settings, section);
var review = Assistant.Map(api, policy, settings, section);
HubAnalysis.AnalysisApi.Map(api, policy, section, review);
api.MapGet("/session", (HttpContext ctx) =>
{
    var role = (string)ctx.Items["role"]!;
    var permissions = new List<string> { "portal.read", "services.read" };
    if (role == Policy.Analyst) permissions.Add("analysis.read");
    if (role == Policy.Assistant) permissions.Add("assistant.chat");
    if (role == Policy.Reader) permissions.Add("documents.read");
    if (role == Policy.Operator) permissions.Add("restart.request");
    if (role == Policy.Approver) permissions.AddRange(["restart.decide", "audit.read"]);
    return new
    {
        mode = "live",
        managed_services = policies.Where(p => p.Service != null).Select(p => p.Target),
        user_id = role,
        csrf_token = policy.Csrf(role),
        projects = new[] { new { id = "local", name = "로컬 AI 서버", permissions } }
    };
});
api.MapGet("/services", (Store store) =>
{
    var at = DateTime.UtcNow;
    return new { mode = "live", observed_at = at, items = store.List(at) };
});
api.MapGet("/services/{id}", (HttpContext ctx, string id, Store store) =>
{
    var target = settings.Targets.FirstOrDefault(t => t.Id == id);
    if (target == null) return Error(ctx, 404, "NOT_FOUND");
    var at = DateTime.UtcNow;
    var (service, events) = store.Detail(id, at);
    return Results.Ok(new
    {
        observed_at = at,
        service,
        affected_work = new[] { target.Work },
        events,
        logs_supported = false
    });
});
api.MapGet("/work", (Store store) => new
{
    items = store.List(DateTime.UtcNow).Select(s => new
    {
        id = s.Id,
        name = settings.Targets.Single(t => t.Id == s.Id).Work,
        impact = s.Status is "unreachable" or "not_ready" ? "limited" : s.Status == "ready" ? "passed" : "check",
        entry = s.Id == "hermes" ? "local_guide" : "disabled",
        message = s.Message(),
        link_id = (string?)null
    })
});
api.MapGet("/services/{id}/logs", (HttpContext ctx) => Error(ctx, 403, "FORBIDDEN"));
if (driver == "managed")
{
    foreach (var p in policies) RecoveryApi.Map(api.MapGroup("/managed/" + p.Target), p, journals[p.Target], policy);
}
else if (journal != null) RecoveryApi.Map(api, policy, journal);
else api.MapGet("/audit", (HttpContext ctx) => Error(ctx, 403, "FORBIDDEN"));
app.MapFallback("/ai/api/{**rest}", (HttpContext ctx) => Error(ctx, 404, "NOT_FOUND"));

var ui = Path.Combine(AppContext.BaseDirectory, "portal");
if (Directory.Exists(ui))
{
    app.UseStaticFiles(new StaticFileOptions { RequestPath = "/ai", FileProvider = new PhysicalFileProvider(ui) });
    app.MapGet("/", () => Results.Redirect("/ai/"));
    app.MapGet("/ai/{*page:nonfile}", (HttpContext ctx) =>
        ctx.Request.Path.StartsWithSegments("/ai/api") ? Error(ctx, 404, "NOT_FOUND")
        : Results.File(Path.Combine(ui, "index.html"), "text/html; charset=utf-8"));
}
app.Run();
