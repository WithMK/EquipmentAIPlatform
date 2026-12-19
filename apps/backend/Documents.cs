using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

static class Documents
{
    record Query(string QueryText, int TopK, string? Unit, string? DocumentType);
    record Source(string SourceId, string FileName, string Revision, string DocumentType, string Section,
        string Subsection, int Page, int Slide, string Sheet, string CellRange, string Text);
    static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static void Map(RouteGroupBuilder api, Policy policy, Settings settings, IConfiguration section)
    {
        var endpoint = settings.Targets.Single(t => t.Id == "rag").Endpoint;
        var project = section["DocumentProject"]?.Trim();
        var timeout = section.GetValue("DocumentTimeoutSeconds", 150);
        if (timeout is < 1 or > 300) throw new InvalidOperationException("Invalid document timeout");
        // Separate limits from the short 16 KiB GET /health probes.
        var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1024 * 1024 };
        var slot = new SemaphoreSlim(1);

        async Task<IResult> Run(HttpContext ctx, bool answering)
        {
            IResult Fail(int status, string code) => Results.Json(new { code, message = code, trace_id = ctx.TraceIdentifier.Replace(':', '-') }, statusCode: status);
            var req = ctx.Request;
            if ((string?)ctx.Items["role"] != Policy.Reader || req.Headers.Origin != "http://" + req.Host ||
               req.Headers["X-CSRF-Token"] != policy.Csrf(Policy.Reader)) return Fail(403, "FORBIDDEN");
            if (!req.HasJsonContentType() || req.ContentLength is null or < 2 or > 16384) return Fail(422, "INVALID_INPUT");
            Query? q;
            try { q = await req.ReadFromJsonAsync<Query>(Strict, ctx.RequestAborted); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Fail(422, "INVALID_INPUT"); }
            if (q == null || string.IsNullOrWhiteSpace(q.QueryText) || q.QueryText.Length > 1200 ||
                q.TopK is < 1 or > 10 || q.Unit?.Length > 80 || q.DocumentType?.Length > 80) return Fail(422, "INVALID_INPUT");
            if (!slot.Wait(0)) return Fail(429, "RAG_BUSY");
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timer.CancelAfter(TimeSpan.FromSeconds(timeout));
            try
            {
                var document = new Dictionary<string, object> { { "document_status", "active" }, { "is_latest", true } };
                if (!string.IsNullOrWhiteSpace(project)) document["project"] = project;
                if (!string.IsNullOrWhiteSpace(q.Unit)) document["unit"] = q.Unit.Trim();
                if (!string.IsNullOrWhiteSpace(q.DocumentType)) document["document_type"] = q.DocumentType.Trim();
                var text = q.QueryText.Trim();
                var body = new Dictionary<string, object>
                {
                    [answering ? "question" : "query"] = text,
                    ["source_type"] = "document",
                    ["top_k"] = q.TopK,
                    ["filters"] = new { document },
                    ["include_content"] = true
                };
                if (answering) body["max_tokens"] = 1024;
                var url = new Uri(endpoint, answering ? "/v1/answer" : "/v1/retrieve");
                // EquipmentRAG requires Content-Length and rejects chunked JSON requests.
                using var payload = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
                payload.Headers.ContentType = new("application/json");
                using var response = await http.PostAsync(url, payload, timer.Token);
                if (!response.IsSuccessStatusCode) return Fail(502, "RAG_ERROR");
                using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timer.Token),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (policy.Identify(req.Headers.Authorization.ToString()) != Policy.Reader) return Fail(401, "LOGIN_REQUIRED");
                return Results.Ok(Parse(json.RootElement, answering, text, q.TopK));
            }
            catch (OperationCanceledException) { return Fail(504, "RAG_TIMEOUT"); }
            catch (HttpRequestException) { return Fail(502, "RAG_UNAVAILABLE"); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                return Fail(502, "INVALID_RAG_RESPONSE");
            }
            finally { slot.Release(); }
        }
        api.MapPost("/documents/search", (Func<HttpContext, Task<IResult>>)(ctx => Run(ctx, false)));
        api.MapPost("/documents/answer", (Func<HttpContext, Task<IResult>>)(ctx => Run(ctx, true)));
    }

    static object Parse(JsonElement root, bool answering, string query, int limit)
    {
        static string Field(JsonElement node, string key, int max = 500)
        {
            if (!node.TryGetProperty(key, out var value)) return "";
            var text = value.GetString()?.Trim() ?? "";
            return text.Length <= max ? text : throw new JsonException();
        }
        static int Number(JsonElement node, string key) => node.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
        if (Field(root, answering ? "question" : "query", 1200) != query) throw new JsonException();
        var sources = new List<Source>();
        var ids = new HashSet<string>();
        foreach (var s in root.GetProperty("sources").EnumerateArray())
        {
            var id = Field(s, "source_id");
            var file = Field(s, "file_name");
            var excerpt = Field(s, "text", 65536);
            if (sources.Count >= limit || Field(s, "source_type") != "document" || Field(s, "document_status") != "active"
                || !Regex.IsMatch(id, @"\AS[1-9][0-9]*\z") || !ids.Add(id) || file.Length == 0 ||
                file.Contains('/') || file.Contains('\\') || excerpt.Length == 0) throw new JsonException();
            sources.Add(new(id, file, Field(s, "revision"), Field(s, "document_type"), Field(s, "section"),
                Field(s, "subsection"), Number(s, "page"), Number(s, "slide"), Field(s, "sheet"), Field(s, "cell_range"), excerpt));
        }
        if (!answering && (Field(root, "source_type") != "document" || root.GetProperty("result_count").GetInt32() != sources.Count))
            throw new JsonException();
        var answer = answering ? Field(root, "answer", 24000) : "";
        var finish = Field(root, "finish_reason");
        var references = Regex.Matches(answer, @"\[([A-Za-z][0-9][^\]\r\n]*)\]").Select(m => m.Groups[1].Value).Distinct().ToArray();
        var state = sources.Count == 0 ? "empty" : !answering ? "results" : finish == "length" ? "incomplete" :
            finish is not ("stop" or "" or "eos") || references.Length == 0 || references.Any(id => !ids.Contains(id)) ? "unverified" : "answered";
        // Only the sources from this very answer can back its inline references.
        return new
        {
            state,
            sources,
            answer = state == "answered" ? answer : null,
            citations = state == "answered" ? references : [],
            model = answering ? Field(root, "model") : ""
        };
    }
}
