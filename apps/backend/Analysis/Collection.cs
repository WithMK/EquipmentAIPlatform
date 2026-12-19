using System.Text.Json;
using System.Text.RegularExpressions;

namespace HubAnalysis;

// Read only the collector's public progress file. Never expose storage locations or the journal.
sealed record Progress(string Machine, string Day, string Pc, string State, string CheckedAt, int Attempts);
static class Collection
{
    public static object? Read(IConfiguration settings)
    {
        var path = Path.Combine(settings["HubRoot"]!, "collector.json");
        if (!File.Exists(path)) return null;
        try
        {
            var allowed = settings.GetSection("HubMachines").Get<string[]>() ?? [];
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new JsonException();
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1048576) throw new JsonException();
            var rows = JsonSerializer.Deserialize<Progress[]>(stream, SnapshotReader.Json) ?? throw new JsonException();
            if (rows.Any(x => x == null || !Regex.IsMatch(x.Day, @"\A[0-9]{8}\z") ||
                !Regex.IsMatch(x.Pc, @"\A[A-Za-z0-9_-]{0,80}\z") ||
                !Regex.IsMatch(x.State, @"\A[A-Z_]{1,40}\z") ||
                !SnapshotReader.ParseTime(x.CheckedAt, out _) || x.Attempts < 1)) throw new JsonException();
            return new
            {
                available = true,
                items = rows.Where(x => allowed.Contains(x.Machine))
                .OrderBy(x => x.State == "OK").ThenByDescending(x => x.Day, StringComparer.Ordinal).ToArray()
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new { available = false, items = Array.Empty<Progress>() };
        }
    }
}
