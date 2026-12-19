using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

record Target(string Id, string Name, string Scope, string Work, Uri Endpoint)
{
    // The browser cannot provide destinations. Hermes must stay on loopback.
    public static Target Create(string id, string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != ""
            || uri.Scheme is not ("http" or "https")
            || (!uri.IsLoopback && (id == "hermes" || uri.Scheme != "https")))
            throw new InvalidOperationException($"Invalid {id} origin. Use a loopback origin or trusted HTTPS for RAG.");
        var probe = new Uri(uri, "/health");
        return id switch
        {
            "rag" => new(id, "EquipmentRAG", "http", "지식 검색", probe),
            "hermes" => new(id, "Hermes", "worker", "AI Assistant", probe),
            _ => throw new ArgumentException("Unknown adapter")
        };
    }
}

record Settings(int Port, int Interval, int Timeout, Target[] Targets)
{
    public static Settings Read(IConfiguration config)
    {
        int port = config.GetValue<int>("Port");
        int interval = config.GetValue<int>("IntervalSeconds");
        int timeout = config.GetValue<int>("TimeoutSeconds");
        if (port is < 1024 or > 65535 || interval is < 2 or > 3600
            || timeout < 1 || timeout >= interval || timeout > 30)
            throw new InvalidOperationException("Invalid Platform port, interval or timeout.");
        Target[] targets = [Target.Create("hermes", config["HermesOrigin"] ?? ""),
                            Target.Create("rag", config["RagOrigin"] ?? "")];
        if (targets.Any(x => x.Endpoint.IsLoopback && x.Endpoint.Port == port)
            || targets[0].Endpoint == targets[1].Endpoint)
            throw new InvalidOperationException("Use separate endpoints for each service.");
        return new(port, interval, timeout, targets);
    }
}

record Reading(string Status, string Live, string Ready, string Reason, string? Version = null)
{
    public static Reading Invalid(string reason) => new("unknown", "up", "unknown", reason);

    public static Reading Parse(string id, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return Invalid("INVALID_PAYLOAD");
        string? Field(string key) => payload.TryGetProperty(key, out var f)
            && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        if (Field("status") != "ok") return Invalid("INVALID_PAYLOAD");
        if (id == "hermes")
        {
            if (Field("mode") != "local-single-user") return Invalid("MODE_MISMATCH");
            if (!payload.TryGetProperty("worker_alive", out var flag)) return Invalid("INVALID_PAYLOAD");
            return flag.ValueKind switch
            {
                JsonValueKind.True => new("ready", "up", "pass", "WORKER_ALIVE"),
                JsonValueKind.False => new("not_ready", "up", "fail", "WORKER_STOPPED"),
                _ => Invalid("INVALID_PAYLOAD")
            };
        }
        if (id != "rag" || Field("service") != "EquipmentRAG" || Field("api_version") != "v1")
            return Invalid("API_MISMATCH");
        var version = Field("release_version");
        if (version != null && !Regex.IsMatch(version, @"\A[0-9][0-9a-zA-Z.+_-]{0,63}\z"))
            return Invalid("INVALID_PAYLOAD");
        return new("reachable", "up", "unsupported", "LIVENESS_ONLY", version);
    }
}

record State(string Id, string Name, string Scope, string Status, string Live, string Ready, string Reason,
    string? Version, DateTime? CheckedAt, DateTime? LastOkAt, int IntervalSeconds, long? LatencyMs,
    long StateRevision, bool RestartAllowed = false)
{
    public State At(DateTime now) => CheckedAt is not null && now > CheckedAt.Value.AddSeconds(IntervalSeconds * 3)
        ? this with { Status = "stale", Reason = "STALE", Live = "unknown", Ready = "unknown", LatencyMs = null }
        : this;

    public string Message() => Reason switch
    {
        "WORKER_ALIVE" => "Hermes 작업 스레드가 응답합니다. 모델 추론은 점검하지 않았습니다.",
        "WORKER_STOPPED" => "서버는 응답하지만 Hermes 작업 스레드가 중단되었습니다.",
        "LIVENESS_ONLY" => "EquipmentRAG 서버 응답을 확인했습니다. 검색 준비는 미확인입니다.",
        "TIMEOUT" => "제한 시간 안에 응답하지 않았습니다.",
        "CONNECTION_ERROR" => "서비스에 연결하지 못했습니다.",
        "ACCESS_DENIED" => "상태 조회 권한을 확인하세요.",
        "STALE" => "점검 결과의 유효 시간이 지났습니다.",
        "WAITING" => "첫 점검을 기다리고 있습니다.",
        "HTTP_ERROR" => "상태 API가 정상 HTTP 응답을 반환하지 않았습니다.",
        _ => "상태 응답이 지원하는 계약과 일치하지 않습니다."
    };
}

sealed class MonitorWorker(Settings settings, Store store, HttpClient http,
    ILogger<MonitorWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) =>
        Task.WhenAll(settings.Targets.Select(t => Watch(t, stop)));

    async Task Watch(Target target, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.Interval));
        do
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var result = await Probe(target, stop);
                store.Record(target, result, watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // An isolated failure must not terminate another service's loop.
                logger.LogError("Probe/store failure for {Service}: {Type}", target.Id, ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }

    async Task<Reading> Probe(Target target, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.Timeout));
        try
        {
            using var response = await http.GetAsync(target.Endpoint, deadline.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                return Reading.Invalid((int)response.StatusCode is 401 or 403 ? "ACCESS_DENIED" : "HTTP_ERROR");
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token),
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            return Reading.Parse(target.Id, json.RootElement);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return new("unreachable", "down", "unknown", "TIMEOUT");
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return Reading.Invalid("INVALID_PAYLOAD");
        }
        catch (HttpRequestException) { return new("unreachable", "down", "unknown", "CONNECTION_ERROR"); }
        catch (JsonException) { return Reading.Invalid("INVALID_PAYLOAD"); }
    }
}
