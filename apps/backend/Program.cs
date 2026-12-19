using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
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
using var single = new FileStream(Path.Combine(root, "platform.lock"), FileMode.OpenOrCreate,
    FileAccess.ReadWrite, FileShare.None);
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
        await Error(ctx, 403, "LOCAL_ONLY").ExecuteAsync(ctx);
        return;
    }
    if (request.Path.StartsWithSegments("/ai/api"))
    {
        var token = Encoding.UTF8.GetBytes(request.Headers.Authorization.ToString());
        if (!CryptographicOperations.FixedTimeEquals(token, expected))
        {
            await Error(ctx, 401, "LOGIN_REQUIRED").ExecuteAsync(ctx);
            return;
        }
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
api.MapGet("/session", () => new
{
    mode = "live",
    user_id = "local-viewer",
    csrf_token = (string?)null,
    projects = new[] { new { id = "local", name = "로컬 AI 서버", permissions = new[] { "portal.read", "services.read" } } }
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
api.MapGet("/audit", (HttpContext ctx) => Error(ctx, 403, "FORBIDDEN"));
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
