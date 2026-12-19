using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

static class RecoveryApi
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static void Map(RouteGroupBuilder api, Policy policy, Journal db, Policy? session = null)
    {
        static string Role(HttpContext ctx) => (string)ctx.Items["role"]!;
        static IResult Error(HttpContext ctx, int status, string code) => Results.Json(new
        {
            code,
            message = code,
            trace_id = ctx.TraceIdentifier.Replace(':', '-')
        }, statusCode: status);

        api.MapGet("/restarts", (HttpContext ctx) => Role(ctx) is not (Policy.Operator or Policy.Approver)
          ? Error(ctx, 403, "FORBIDDEN") : Results.Ok(db.Board()));
        api.MapGet("/restarts/{id}", (HttpContext ctx, string id) =>
        {
            if (Role(ctx) is not (Policy.Operator or Policy.Approver)) return Error(ctx, 403, "FORBIDDEN");
            var ticket = db.Get(id);
            return ticket == null ? Error(ctx, 404, "NOT_FOUND") : Results.Ok(ticket);
        });
        api.MapGet("/audit", (HttpContext ctx, string? request_id, string? service_id, long? cursor, int? limit, DateTime? from, DateTime? to) =>
        {
            if (Role(ctx) != Policy.Approver) return Error(ctx, 403, "FORBIDDEN");
            if (service_id != null && service_id != policy.Target || limit is < 1 or > 200 || cursor is <= 0 || from >= to)
                return Error(ctx, 422, "INVALID_FILTER");
            return Results.Ok(db.Events(request_id, cursor ?? long.MaxValue, limit ?? 50,
                from?.ToUniversalTime() ?? DateTime.UnixEpoch, to?.ToUniversalTime() ?? DateTime.UnixEpoch.AddYears(500)));
        });

        async Task<IResult> Change(HttpContext ctx, string? id)
        {
            var actor = Role(ctx);
            var req = ctx.Request;
            IResult Reject(int status, string code)
            {
                db.Denial(actor, code);
                return Error(ctx, status, code);
            }
            if (actor is not (Policy.Operator or Policy.Approver) || req.Headers.Origin != "http://" + req.Host ||
                req.Headers["X-CSRF-Token"] != (session ?? policy).Csrf(actor)) return Reject(403, "FORBIDDEN");
            var key = req.Headers["Idempotency-Key"].ToString();
            if (!Regex.IsMatch(key, @"\A[a-zA-Z0-9_-]{1,80}\z") || !req.HasJsonContentType()
              || req.ContentLength is null or > 4096 or < 2 || (id != null && !Guid.TryParseExact(id, "N", out _)))
                return Reject(422, "INVALID_INPUT");
            CommandBody? body;
            try { body = await req.ReadFromJsonAsync<CommandBody>(Json, ctx.RequestAborted); }
            catch (JsonException) { return Reject(422, "INVALID_INPUT"); }
            if (body == null) return Reject(422, "INVALID_INPUT");
            var result = db.Submit(actor, id, body, key, req.Headers.Authorization.ToString());
            return result.Code == 202 ? Results.Json(result.Request, statusCode: 202) : Error(ctx, result.Code, result.Error);
        }
        api.MapPost("/restarts", (Func<HttpContext, Task<IResult>>)(ctx => Change(ctx, null)));
        api.MapPost("/restarts/{id}/decision", (HttpContext ctx, string id) => Change(ctx, id));
    }
}
