using System.Text.Json;
using System.Text.RegularExpressions;

// Snapshot the deployment at startup. A browser cannot select a credential or change the scope.
sealed class RagScope(IConfiguration section)
{
    public string Equipment { get; } = section["DocumentEquipment"]?.Trim() ?? "";
    public string Project { get; } = section["DocumentProject"]?.Trim() ?? "";
    public string Build { get; } = section["DocumentBuild"]?.Trim() ?? "";
    public string Generation { get; } = section["DocumentGeneration"]?.Trim() ?? "";
    public string Repository { get; } = section["DocumentRepository"]?.Trim() ?? "";
    public string Machine { get; } = section["AnalysisMachine"]?.Trim() ?? "";
    public string? PortalKey { get; } = Environment.GetEnvironmentVariable("EQUIPMENT_RAG_PORTAL_KEY");
    readonly string? hermesKey = Environment.GetEnvironmentVariable("EQUIPMENT_RAG_API_KEY");
    public bool Enabled => PortalKey != null || Equipment != "" || Build != "" || Generation != "" || Repository != "" || Machine != "";
    static bool Valid(string? key) => key is { Length: >= 24 } && key.All(c => c is >= '!' and <= '~');
    bool Complete => Equipment != "" && Project != "" && Build != "" && Regex.IsMatch(Generation, @"\A[a-f0-9]{32}\z");
    public bool CanRead => Complete && Valid(PortalKey) && PortalKey != hermesKey;
    public bool Matches(JsonElement root, bool mixed = false)
    {
        if (!Complete || !root.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object) return false;
        bool Same(string name, string expected) => scope.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String && value.GetString() == expected;
        return Same("equipment", Equipment) && Same("project", Project) && Same("software_build", Build) &&
               Same("generation", Generation) && (!mixed || (Repository != "" && Same("repository", Repository)));
    }

    public async Task<bool> VerifyHermes(HttpClient http, Uri endpoint, CancellationToken cancel)
    {
        if (!Complete || Repository == "" || !Valid(hermesKey) || PortalKey == hermesKey) return false;
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/v1/scope"));
        req.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        req.Headers.Authorization = new("Bearer", hermesKey);
        using var response = await http.SendAsync(req, cancel);
        if (!response.IsSuccessStatusCode) return false;
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        return Matches(json.RootElement, true);
    }

    // Hermes supplies labels and record IDs. Resolve the alarm against our own approved
    // index too, so a matching citation number from another service cannot pass.
    public async Task<bool> VerifyExtract(HttpClient http, Uri endpoint, string question, JsonElement reply,
        string answer, CancellationToken cancel)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/v1/retrieve"));
        req.Headers.Authorization = new("Bearer", hermesKey);
        req.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new
        {
            query = question, source_type = "all", top_k = 8, include_content = true
        }));
        req.Content.Headers.ContentType = new("application/json");
        using var response = await http.SendAsync(req, cancel);
        if (!response.IsSuccessStatusCode) return false;
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = json.RootElement;
        if (!Matches(root, true) || root.GetProperty("query").GetString() != question) return false;
        var sources = root.GetProperty("sources").EnumerateArray().ToArray();
        var quotes = new Dictionary<string, string>();
        string Read(JsonElement node, string key) => node.GetProperty(key).GetString() ?? throw new JsonException();
        foreach (var e in reply.GetProperty("ao").GetProperty("evidence").EnumerateArray())
        {
            var type = Read(e, "source_type");
            var id = Read(e, "source_id");
            var record = Read(e, "record_id");
            var source = sources.Single(s => Read(s, "source_type") == type && Read(s, "record_id") == record);
            if (record.Length == 0 || Read(source, "file_name") != Read(e, "summary").Split(" | ")[0] ||
                Read(source, "equipment") != Equipment) return false;
            if (type == "code" ? Read(source, "repository") != Repository :
                Read(source, "project") != Project || Read(source, "document_status") != "active" ||
                !source.GetProperty("is_latest").GetBoolean() || string.IsNullOrWhiteSpace(Read(source, "revision"))) return false;
            quotes[id] = Read(source, type == "code" ? "code" : "text");
        }
        foreach (var line in answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var citation = Regex.Match(line, @"\s+\[([SCD][1-9][0-9]*)\]\z");
            if (!citation.Success || !quotes.TryGetValue(citation.Groups[1].Value, out var original)) return false;
            var quote = line[..citation.Index].Trim();
            if (quote.Length == 0 || quote.Contains('[') || quote.Contains(']') ||
                !original.Split('\n', StringSplitOptions.TrimEntries).Contains(quote)) return false;
        }
        return true;
    }
}
