using System.Text.Json;
namespace HubAnalysis;

static class AnalysisApi
{
    public static void Map(RouteGroupBuilder api, Policy policy, IConfiguration settings)
    {
        var gate = new SemaphoreSlim(1);
        async Task<IResult> Handle(HttpContext ctx)
        {
            var req = ctx.Request;
            IResult Fail(int status, string code) => Results.Json(new { code, message = code, trace_id = ctx.TraceIdentifier.Replace(':', '-') }, statusCode: status);
            if ((string?)ctx.Items["role"] != Policy.Analyst) return Fail(403, "FORBIDDEN");
            var post = HttpMethods.IsPost(req.Method);
            if (post && (req.Headers.Origin != "http://" + req.Host || req.Headers["X-CSRF-Token"] != policy.Csrf(Policy.Analyst))) return Fail(403, "FORBIDDEN");
            if (post && (!req.HasJsonContentType() || req.ContentLength is null or < 1 or > 8192)) return Fail(400, "INVALID_REQUEST");
            var stop = ctx.RequestAborted;
            Query? q = null;
            if (post)
            {
                try { q = await req.ReadFromJsonAsync<Query>(SnapshotReader.Json, stop); }
                catch (Exception e) when (e is JsonException or InvalidOperationException or IOException) { return Fail(400, "INVALID_REQUEST"); }
                if (q == null) return Fail(400, "INVALID_REQUEST");
            }
            if (!await gate.WaitAsync(TimeSpan.FromSeconds(3), stop)) return Fail(503, "BUSY");
            try
            {
                var catalog = SnapshotReader.Catalog(settings);
                var page = 0;
                if (!post && req.Query.ContainsKey("page") && (!int.TryParse(req.Query["page"], out page) || page is < 0 or > 25)) return Fail(400, "INVALID_FILTER");
                var list = post ? [] : catalog.OrderByDescending(x => x.Info.Start, StringComparer.Ordinal)
                    .ThenByDescending(x => x.Info.CollectedAt, StringComparer.Ordinal).ThenByDescending(x => x.Info.Revision).ThenBy(x => x.Id).ToArray();
                if (q == null) return Results.Ok(new
                {
                    collection = Collection.Read(settings),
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
            finally { gate.Release(); }
        }
        api.MapGet("/analysis/snapshots", (Func<HttpContext, Task<IResult>>)Handle);
        api.MapPost("/analysis/report", (Func<HttpContext, Task<IResult>>)Handle);
    }
}
