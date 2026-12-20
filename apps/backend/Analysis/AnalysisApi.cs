using System.Text.Json;
namespace HubAnalysis;

static class AnalysisApi
{
    public static void Map(RouteGroupBuilder api, Policy policy, IConfiguration settings, Func<string, string, string, Task<object>> review)
    {
        var gate = new SemaphoreSlim(1);
        var enabled = settings.GetValue("AnalysisHermes", false);
        async Task<IResult> Handle(HttpContext ctx, bool ask = false)
        {
            var req = ctx.Request;
            IResult Fail(int status, string code) => Results.Json(new { code, message = code, trace_id = ctx.TraceIdentifier.Replace(':', '-') }, statusCode: status);
            if ((string?)ctx.Items["role"] != Policy.Analyst) return Fail(403, "FORBIDDEN");
            var post = HttpMethods.IsPost(req.Method);
            if (post && (req.Headers.Origin != "http://" + req.Host || req.Headers["X-CSRF-Token"] != policy.Csrf(Policy.Analyst))) return Fail(403, "FORBIDDEN");
            if (post && (!req.HasJsonContentType() || req.ContentLength is null or < 1 or > 8192)) return Fail(400, "INVALID_REQUEST");
            var stop = ctx.RequestAborted;
            Query? q = null;
            Ask? input = null;
            if (post)
            {
                try { if (ask) input = await req.ReadFromJsonAsync<Ask>(SnapshotReader.Json, stop); else q = await req.ReadFromJsonAsync<Query>(SnapshotReader.Json, stop); }
                catch (Exception e) when (e is JsonException or InvalidOperationException or IOException) { return Fail(400, "INVALID_REQUEST"); }
                if (q == null && input == null) return Fail(400, "INVALID_REQUEST");
            }
            if (!await gate.WaitAsync(TimeSpan.FromSeconds(3), stop)) return Fail(503, "BUSY");
            bool held = true;
            try
            {
                var catalog = SnapshotReader.Catalog(settings);
                if (input != null)
                {
                    var response = Questions.Run(input, catalog, stop);
                    var progress = Collection.Read(settings);
                    var pending = progress != null && (!progress.Available || progress.Items.Any(x => x.Machine == input.Machine && x.State != "OK"));
                    gate.Release(); held = false;
                    object? advice = null;
                    if (input.Review) advice = !enabled ? new { status = "DISABLED" } : response.ReviewCode == null ? new { status = "NEED_CODE" } : await review(response.ReviewCode, input.Machine, response.Deployment);
                    if (policy.Identify(req.Headers.Authorization.ToString()) != Policy.Analyst) return Fail(401, "LOGIN_REQUIRED");
                    return Results.Ok(new { response.Result, advice, pending });
                }
                var page = 0;
                if (!post && req.Query.ContainsKey("page") && (!int.TryParse(req.Query["page"], out page) || page is < 0 or > 25)) return Fail(400, "INVALID_FILTER");
                var list = post ? [] : catalog.OrderByDescending(x => x.Info.Start, StringComparer.Ordinal)
                    .ThenByDescending(x => x.Info.CollectedAt, StringComparer.Ordinal).ThenByDescending(x => x.Info.Revision).ThenBy(x => x.Id).ToArray();
                if (q == null) return Results.Ok(new
                {
                    collection = Collection.Read(settings),
                    machines = list.Select(x => x.Info.Machine).Distinct().Order(),
                    hermes = enabled,
                    total = list.Length,
                    items = list.Skip(page * 200).Take(200).Select(x =>
                    {
                        var m = x.Info;
                        return new
                        {
                            x.Id,
                            m.Machine,
                            m.Revision,
                            m.TimeZone,
                            m.Start,
                            m.End,
                            m.CollectedAt,
                            m.CompleteThrough,
                            m.RequiredPcs,
                            m.Deployment,
                            m.ExecutionRule,
                            m.Missing,
                            m.Synthetic,
                            m.Previous,
                            m.AlarmType,
                            m.AlarmStatus,
                            ready = SnapshotReader.Ready(m)
                        };
                    })
                });
                var export = catalog.FirstOrDefault(x => x.Id == q.Snapshot);
                return export == null ? Fail(404, "UNKNOWN_SNAPSHOT") : Results.Ok(Report.Build(export, q, stop));
            }
            catch (InvalidExport e) { return Fail(422, e.Message); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Fail(422, "INVALID_EXPORT");
            }
            finally { if (held) gate.Release(); }
        }
        api.MapPost("/analysis/ask", (Func<HttpContext, Task<IResult>>)(ctx => Handle(ctx, true)));
        api.MapGet("/analysis/snapshots", (Func<HttpContext, Task<IResult>>)(ctx => Handle(ctx)));
        api.MapPost("/analysis/report", (Func<HttpContext, Task<IResult>>)(ctx => Handle(ctx)));
    }
}
