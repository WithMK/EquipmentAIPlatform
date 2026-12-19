using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HubAnalysis;

sealed record SourceFile(string FileId, string Pc, int Revision, string Sha256, int Lines);
sealed record Reference(string Alarm, string Deployment, string Code, string Action);
sealed record Snapshot(int Schema, string Machine, int Revision, string TimeZone, string Start, string End,
    string CollectedAt, string CompleteThrough, string[] Missing, string[] RequiredPcs, bool Complete,
    string Deployment, string AlarmType, string AlarmStatus, string ExecutionRule,
    SourceFile[] Files, Reference[] References, bool Synthetic = false, string? Previous = null);
sealed record Export(string Id, string Directory, Snapshot Info);
sealed record Issue(string FileId, int Line, string Reason);
sealed record LogRow(DateTime At, string Pc, string FileId, int Line, string Type, string Lot, string Recipe,
    string Product, string Status, string Scope, string Operation, string Phase, string Data, bool Alarm)
{
    public string Id => FileId + ":" + Line;
}
sealed record Parsed(List<LogRow> Rows, List<Issue> Issues);
sealed class InvalidExport(string code) : Exception(code);

static class SnapshotReader
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    const string Header = "Datetime\tMachineID\tLogType\tLotID\tRecipe\tProductID\tStatus\tScope\tOperationName\tOperationStatus\tData";
    const string Stamp = "yyyy-MM-dd HH:mm:ss.fff";
    static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]{1,80}\z");
    public static bool ParseTime(string value, out DateTime at) => DateTime.TryParseExact(value, Stamp,
        CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
    public static DateTime Time(string value) => ParseTime(value, out var at) ? at : throw new InvalidExport("INVALID_TIME");
    static void Safe(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidExport("UNSAFE_PATH");
    }
    static FileStream Open(string path, long limit)
    {
        Safe(path);
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= limit) return stream;
        stream.Dispose();
        throw new InvalidExport("LIMIT");
    }

    // Only server-configured, local exports are discoverable. A request never contains a path.
    public static IEnumerable<Export> Catalog(IConfiguration settings)
    {
        var root = settings["HubRoot"];
        var allowed = settings.GetSection("HubMachines").Get<string[]>() ?? [];
        if (string.IsNullOrWhiteSpace(root) || allowed.Length == 0) throw new InvalidExport("NOT_CONFIGURED");
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") || root.StartsWith("//")) throw new InvalidExport("UNSAFE_PATH");
        Safe(root);
        var seen = new HashSet<string>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var path = Path.Combine(folder, "snapshot.json");
            Safe(folder);
            if (!File.Exists(path)) continue;
            using var stream = Open(path, 262144);
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            var id = Convert.ToHexString(SHA256.HashData(bytes));
            var m = JsonSerializer.Deserialize<Snapshot>(bytes, Json) ?? throw new JsonException();
            if (!allowed.Contains(m.Machine)) continue;
            if (!seen.Add(id) || seen.Count > 5000 || m.Schema != 1 || !ValidId(m.Machine) || m.Revision < 1 ||
                m.RequiredPcs.Length == 0 || m.RequiredPcs.Any(pc => !ValidId(pc)) ||
                m.RequiredPcs.Distinct().Count() != m.RequiredPcs.Length || m.Files.Length > 500 ||
                m.Files.Any(f => f == null || !ValidId(f.FileId) || !m.RequiredPcs.Contains(f.Pc) || f.Revision < 1 || f.Lines < 1 ||
                  !Regex.IsMatch(f.Sha256, @"\A[a-fA-F0-9]{64}\z")) ||
                m.Files.Select(f => f.FileId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Files.Length ||
                m.Files.Select(f => f.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Files.Length ||
                m.References.Any(r => r == null) || (m.Previous != null && !Regex.IsMatch(m.Previous, @"\A[A-F0-9]{64}\z")) || string.IsNullOrWhiteSpace(m.TimeZone) ||
                string.IsNullOrWhiteSpace(m.AlarmType) || string.IsNullOrWhiteSpace(m.AlarmStatus) ||
                m.ExecutionRule is not ("none" or "exec-id-v1") || Time(m.Start) >= Time(m.End) ||
                !ParseTime(m.CollectedAt, out _) || !ParseTime(m.CompleteThrough, out _))
                throw new InvalidExport("INVALID_MANIFEST");
            yield return new(id, folder, m);
        }
    }
    public static bool Ready(Snapshot m) => m.Complete && m.Missing.Length == 0 && Time(m.CompleteThrough) >= Time(m.End) &&
        m.RequiredPcs.All(pc => m.Files.Any(f => f.Pc == pc));

    public static Parsed Read(Export export, CancellationToken stop)
    {
        var m = export.Info;
        if (!Ready(m)) throw new InvalidExport("INCOMPLETE");
        var start = Time(m.Start);
        var end = Time(m.End);
        var rows = new List<LogRow>();
        var issues = new List<Issue>();
        long budget = 32 * 1024 * 1024;
        int lines = 0;
        foreach (var file in m.Files)
        {
            using var stream = Open(Path.Combine(export.Directory, file.FileId + ".log"), budget);
            budget -= stream.Length;
            // Parse exactly the bytes whose hash was checked, even on shared storage.
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidExport("HASH_MISMATCH");
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(true, true), false);
            int n = 0;
            while (reader.ReadLine() is { } line)
            {
                stop.ThrowIfCancellationRequested();
                if (++lines > 100000 || line.Length > 16384) throw new InvalidExport("LIMIT");
                n++;
                if (n == 1 && line == "SEM_LOG_Version=2.0" || n <= 2 && line == Header) continue;
                if (line.StartsWith("SEM_LOG_Version=")) throw new InvalidExport("VERSION");
                var f = line.Split('\t', 12);
                void Reject(string reason) => issues.Add(new(file.FileId, n, reason));
                if (f.Length != 11) { Reject("COLUMNS"); continue; }
                if (f[1] != m.Machine) throw new InvalidExport("MACHINE_MISMATCH");
                if (!ParseTime(f[0], out var at)) { Reject("TIME"); continue; }
                if (at < start || at >= end) { Reject("OUTSIDE"); continue; }
                if (f[9] is not ("Start" or "End" or "Event")) { Reject("PHASE"); continue; }
                bool alarm = f[2] == m.AlarmType && f[6] == m.AlarmStatus && f[9] == "Event";
                if (alarm && string.IsNullOrWhiteSpace(f[8])) { Reject("ALARM_CODE"); continue; }
                rows.Add(new(at, file.Pc, file.FileId, n, f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], alarm));
            }
            if (n != file.Lines) throw new InvalidExport("LINE_COUNT");
        }
        return new(rows, issues);
    }
}
