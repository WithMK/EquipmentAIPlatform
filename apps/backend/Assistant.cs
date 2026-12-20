using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

static class Assistant
{
    record Input(string? Question, [property: JsonRequired] int Version);
    record Evidence(string Id, string Type, string Label);
    record Turn(string Question, DateTime At, string Status, string? Answer = null, string? TaskId = null,
        Evidence[]? Evidence = null, int ContextPairs = 0);
    record Chat(string Id, List<Turn> Turns)
    {
        public int Version => Turns.Count;
    }
    record Message(string role, string content);
    static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    // The platform process holds platform.lock for the lifetime of this store.
    sealed class Store
    {
        readonly string connection;
        public Store(string root)
        {
            connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "assistant.db"), Pooling = false }.ToString();
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS chats(owner TEXT,id TEXT,title TEXT,updated TEXT,turns TEXT,PRIMARY KEY(owner,id));
                UPDATE chats SET turns=json_set(turns,'$[#-1].Status','INTERRUPTED')
                WHERE json_extract(turns,'$[#-1].Status')='sending';
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection Open()
        {
            var db = new SqliteConnection(connection);
            db.Open();
            return db;
        }
        public object List(string owner)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id,title,updated FROM chats WHERE owner=$o ORDER BY updated DESC";
            cmd.Parameters.AddWithValue("$o", owner);
            using var r = cmd.ExecuteReader();
            var items = new List<object>();
            while (r.Read()) items.Add(new { id = r.GetString(0), title = r.GetString(1), updated = r.GetString(2) });
            return new { items };
        }
        public Chat? Get(string owner, string id)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT turns FROM chats WHERE owner=$o AND id=$id";
            cmd.Parameters.AddWithValue("$o", owner);
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() is string json ? new(id, JsonSerializer.Deserialize<List<Turn>>(json)!) : null;
        }
        public void Save(string owner, Chat chat, bool delete = false)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = delete ? "DELETE FROM chats WHERE owner=$o AND id=$id" :
                "INSERT OR REPLACE INTO chats VALUES($o,$id,$title,$updated,$turns)";
            cmd.Parameters.AddWithValue("$o", owner);
            cmd.Parameters.AddWithValue("$id", chat.Id);
            if (!delete)
            {
                cmd.Parameters.AddWithValue("$title", string.Concat(chat.Turns[0].Question.EnumerateRunes().Take(44)));
                cmd.Parameters.AddWithValue("$updated", DateTime.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$turns", JsonSerializer.Serialize(chat.Turns));
            }
            cmd.ExecuteNonQuery();
        }
    }

    public static Func<string, string, string, Task<object>> Map(RouteGroupBuilder api, Policy policy, Settings settings, IConfiguration section)
    {
        var url = new Uri(settings.Targets.Single(t => t.Id == "hermes").Endpoint, "/v1/chat/completions");
        var rag = settings.Targets.Single(t => t.Id == "rag").Endpoint;
        var scope = new RagScope(section);
        var model = section["AssistantModel"]?.Trim();
        if (string.IsNullOrEmpty(model)) model = "ao/equipment/" + (section["WorkspaceId"] ?? "local");
        var secret = Environment.GetEnvironmentVariable("AO_API_KEY");
        var timeout = section.GetValue("AssistantTimeoutSeconds", 180);
        var history = new Lazy<Store>(() => new Store(policy.Root));
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 512 * 1024 };
        var gate = new SemaphoreSlim(1);
        bool Authorized(HttpContext ctx) => (string?)ctx.Items["role"] == Policy.Assistant;
        string Owner(HttpContext ctx) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { ctx.Request.Headers.Authorization.ToString(), url.AbsoluteUri, model, section["ContextOrigin"], section["ContextModel"] }
            .Concat(scope.Enabled ? [rag.AbsoluteUri, scope.Equipment, scope.Project, scope.Build, scope.Generation, scope.Repository] : []))));
        static IResult Fail(int status, string code) => Results.Json(new { code }, statusCode: status);
        var chats = api.MapGroup("/assistant/chats");
        async Task<bool> ScopeApproved(HttpContext ctx)
        {
            if (!scope.Enabled) return true;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            cancel.CancelAfter(TimeSpan.FromSeconds(5));
            try { return await scope.VerifyHermes(http, rag, cancel.Token); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                return false;
            }
        }
        async Task<IResult> ReadHistory(HttpContext ctx, string? id)
        {
            if (!Authorized(ctx)) return Fail(403, "FORBIDDEN");
            if (!await ScopeApproved(ctx)) return Fail(502, "SCOPE_MISMATCH");
            if (id == null) return Results.Ok(history.Value.List(Owner(ctx)));
            var chat = history.Value.Get(Owner(ctx), id);
            return chat == null ? Fail(404, "NOT_FOUND") : Results.Ok(chat);
        }
        chats.MapGet("", (Func<HttpContext, Task<IResult>>)(ctx => ReadHistory(ctx, null)));
        chats.MapGet("/{id}", (HttpContext ctx, string id) => ReadHistory(ctx, id));

        async Task<IResult> Change(HttpContext ctx, string id, bool delete)
        {
            var req = ctx.Request;
            if (!Authorized(ctx) || req.Headers.Origin != "http://" + req.Host || req.Headers["X-CSRF-Token"] != policy.Csrf(Policy.Assistant))
                return Fail(403, "FORBIDDEN");
            if (!Guid.TryParseExact(id, "N", out _) || !req.HasJsonContentType() || req.ContentLength is null or < 2 or > 24576)
                return Fail(422, "INVALID_INPUT");
            Input? input;
            try { input = await req.ReadFromJsonAsync<Input>(Strict, ctx.RequestAborted); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return Fail(422, "INVALID_INPUT"); }
            if (input == null || input.Version < 0 || (!delete && (string.IsNullOrWhiteSpace(input.Question) || input.Question.Length > 3000)))
                return Fail(422, "INVALID_INPUT");
            if (!gate.Wait(0)) return Fail(409, "BUSY");
            try
            {
                if (!delete && !await ScopeApproved(ctx)) return Fail(502, "SCOPE_MISMATCH");
                var owner = Owner(ctx);
                var chat = history.Value.Get(owner, id);
                if (chat == null && (delete || input.Version != 0)) return Fail(404, "NOT_FOUND");
                chat ??= new(id, []);
                if (chat.Version != input.Version) return Fail(409, "STALE");
                if (delete)
                {
                    history.Value.Save(owner, chat, true);
                    return Results.Ok(new { deleted = true });
                }
                if (chat.Version >= 100) return Fail(409, "FULL");
                if (!Configured()) return Fail(503, "SETUP");
                var question = input.Question!.Trim();
                var (bytes, count) = Prompt(chat, model, question);
                var turn = new Turn(question, DateTime.UtcNow, "sending", ContextPairs: count);
                chat.Turns.Add(turn);
                history.Value.Save(owner, chat);
                // A disconnected browser can reopen the pending turn. Never replay it.
                turn = await Send(bytes, turn);
                chat.Turns[^1] = turn;
                history.Value.Save(owner, chat);
                if (policy.Identify(req.Headers.Authorization.ToString()) != Policy.Assistant) return Fail(401, "LOGIN_REQUIRED");
                return Results.Ok(chat);
            }
            finally { gate.Release(); }
        }
        chats.MapPost("/{id}/turns", (HttpContext ctx, string id) => Change(ctx, id, false));
        chats.MapPost("/{id}/delete", (HttpContext ctx, string id) => Change(ctx, id, true));
        // Analysis sends only a server-validated alarm code, never a user prompt or raw log.
        return async (code, machine, deployment) =>
        {
            if (scope.Machine == "" || scope.Machine != machine || scope.Build == "" || scope.Build != deployment)
                return new { status = "SCOPE_MISMATCH" };
            if (!Configured()) return new { status = "SETUP" };
            if (!await gate.WaitAsync(0)) return new { status = "BUSY" };
            try
            {
                var question = $"설비 알람 {code} 관련 코드와 점검 문서에서 원문 한 줄 전체를 그대로 발췌하고 공백 뒤에 출처 하나를 붙이세요. 각 줄에 같은 형식을 쓰세요. 제목, 설명, 조작 지시를 추가하지 마세요.";
                var (bytes, _) = Prompt(new Chat("", []), model, question);
                var reply = await Send(bytes, new Turn(question, DateTime.UtcNow, "sending"), extract: true);
                if (reply.Status != "ok" || reply.Evidence is not { Length: > 0 }) return new { status = reply.Status == "ok" ? "empty" : reply.Status };
                return new { reply.Status, reply.Answer, reply.Evidence, reply.TaskId };
            }
            finally { gate.Release(); }
        };

        bool Configured() => !(secret == null || secret.Length < 16 || secret.Any(c => c < '!' || c > '~') || timeout is < 1 or > 600 ||
                    !Regex.IsMatch(model, @"\Aao/(equipment|document)/[\w-]+(/project/[\w-]+)?\z"));
        async Task<Turn> Send(byte[] bytes, Turn turn, bool extract = false)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
            try
            {
                if (extract && !await scope.VerifyHermes(http, rag, limit.Token))
                    return turn with { Status = "SCOPE_MISMATCH" };
                using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(bytes) };
                message.Content.Headers.ContentType = new("application/json");
                message.Headers.Add("Authorization", "Bearer " + secret);
                using var response = await http.SendAsync(message, limit.Token);
                if (!response.IsSuccessStatusCode)
                {
                    string? taskId = null;
                    try
                    {
                        using var failure = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(limit.Token));
                        if (failure.RootElement.ValueKind == JsonValueKind.Object &&
                            failure.RootElement.TryGetProperty("task_id", out var value) && value.ValueKind == JsonValueKind.String &&
                            Regex.IsMatch(value.GetString()!, @"\Aweb-[a-f0-9]{32}\z")) taskId = value.GetString();
                    }
                    catch (JsonException) { /* Never expose upstream errors. */ }
                    turn = turn with
                    {
                        TaskId = taskId,
                        Status = (int)response.StatusCode switch
                        {
                            401 or 403 or 404 => "SETUP",
                            429 => "QUEUE_FULL",
                            504 => "TIMEOUT",
                            _ => "UPSTREAM"
                        }
                    };
                }
                else
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(limit.Token),
                        new JsonDocumentOptions { AllowDuplicateProperties = false });
                    var parsed = Parse(doc.RootElement, turn, model);
                    if (scope.Enabled && (parsed.Status == "empty" || parsed.Evidence is not { Length: > 0 }))
                        return turn with { Status = "empty" };
                    if (extract && parsed.Status == "ok" &&
                        !await scope.VerifyExtract(http, rag, turn.Question, doc.RootElement, parsed.Answer!, limit.Token))
                        return turn with { Status = "UNVERIFIED" };
                    turn = parsed;
                }
            }
            catch (OperationCanceledException) { turn = turn with { Status = "TIMEOUT" }; }
            catch (HttpRequestException) { turn = turn with { Status = "UNAVAILABLE" }; }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
            {
                turn = turn with { Status = "INVALID_RESPONSE" };
            }
            return turn;
        }
    }

    // Hermes accepts 40 history messages, 30k history characters and 64 KiB per HTTP request.
    static (byte[], int) Prompt(Chat chat, string model, string question)
    {
        var messages = new List<Message> { new("user", question) };
        byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(new
        {
            model,
            messages,
            stream = false,
            max_tokens = 1200,
            ao = new { use_memory = false, retrieval_mode = "auto", create_artifact = false }
        });
        var bytes = Encode();
        int chars = 0, count = 0;
        foreach (var t in chat.Turns.AsEnumerable().Reverse().Where(t => t.Status == "ok").Take(10))
        {
            chars += t.Question.Length + t.Answer!.Length;
            if (chars > 30000) break;
            messages.InsertRange(0, [new("user", t.Question), new("assistant", t.Answer)]);
            var candidate = Encode();
            if (candidate.Length > 64000) break;
            bytes = candidate;
            count++;
        }
        return (bytes, count);
    }

    static Turn Parse(JsonElement root, Turn turn, string model)
    {
        string Read(JsonElement node, string key) => node.GetProperty(key).GetString() ?? throw new JsonException();
        var ao = root.GetProperty("ao");
        var task = Read(ao, "task_id");
        var choice = root.GetProperty("choices")[0];
        var msg = choice.GetProperty("message");
        if (!Regex.IsMatch(task, @"\Aweb-[a-f0-9]{32}\z") || Read(root, "model") != model ||
            Read(choice, "finish_reason") != "stop" || Read(msg, "role") != "assistant") throw new JsonException();
        var answer = Read(msg, "content");
        var footer = answer.LastIndexOf("\n\n---\nA/O Task: `" + task + "`", StringComparison.Ordinal);
        if (footer >= 0) answer = answer[..footer];
        answer = answer.Trim();
        if (answer.Length is 0 or > 30000) throw new JsonException();
        var evidence = new List<Evidence>();
        foreach (var e in ao.GetProperty("evidence").EnumerateArray())
        {
            var type = Read(e, "source_type");
            var label = Read(e, "summary").Split(" | ")[0];
            if (type is not ("code" or "document") || evidence.Count >= 64) throw new JsonException();
            var id = Read(e, "source_id");
            if (!Regex.IsMatch(id, @"\A[SCD][1-9][0-9]*\z") || evidence.Any(item => item.Id == id)) throw new JsonException();
            evidence.Add(new(id, type, label));
        }
        var finish = Read(ao, "finish_reason");
        var cited = Regex.Matches(answer, @"\[([^\[\]\n]+)\]").Select(m => m.Groups[1].Value).ToArray();
        if (Regex.IsMatch(Regex.Replace(answer, @"\[[SCD][1-9][0-9]*\]", ""), @"\[\s*[a-zA-Z]\s*\d") ||
            finish is not ("stop" or "" or "no_evidence") || (evidence.Count > 0 && cited.Length == 0) ||
            cited.Any(id => !evidence.Any(e => e.Id == id))) throw new JsonException();
        return turn with { Status = finish == "no_evidence" ? "empty" : "ok", Answer = answer, TaskId = task, Evidence = evidence.ToArray() };
    }
}
