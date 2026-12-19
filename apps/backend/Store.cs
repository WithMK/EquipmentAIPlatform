using Microsoft.Data.Sqlite;
using System.Text.Json;

record Entry(DateTime At, string Code, string Message);

sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    readonly object gate = new();
    readonly Dictionary<string, State> latest = new();
    readonly Dictionary<string, State> previousRun = new();
    public Store(string root, Settings settings)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "status.db"),
            Pooling = false
        }.ToString());
        db.Open();
        Execute("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS states(id TEXT PRIMARY KEY, source TEXT, payload TEXT);
            CREATE TABLE IF NOT EXISTS history(seq INTEGER PRIMARY KEY, id TEXT, tick INTEGER, payload TEXT);
            CREATE INDEX IF NOT EXISTS service_history ON history(id, seq);
            """);
        foreach (var t in settings.Targets)
        {
            var source = t.Endpoint.AbsoluteUri;
            using var cmd = Command("SELECT payload FROM states WHERE id=$id AND source=$source",
                ("$id", t.Id), ("$source", source));
            var previous = cmd.ExecuteScalar() as string;
            if (previous == null)
            {
                Execute("DELETE FROM history WHERE id=$id", ("$id", t.Id));
                Execute("DELETE FROM states WHERE id=$id", ("$id", t.Id));
            }
            // Never show an old 'ready' as the first live result after restart.
            var old = previous == null ? null : JsonSerializer.Deserialize<State>(previous);
            if (old != null) previousRun[t.Id] = old;
            latest[t.Id] = new(t.Id, t.Name, t.Scope, "unknown", "unknown", "unknown", "WAITING",
                null, null, old?.LastOkAt, settings.Interval, null, old?.StateRevision ?? 0);
        }
    }

    SqliteCommand Command(string sql, params (string, object)[] values)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (key, value) in values) c.Parameters.AddWithValue(key, value);
        return c;
    }

    void Execute(string sql, params (string, object)[] values)
    {
        using var cmd = Command(sql, values);
        cmd.ExecuteNonQuery();
    }

    public void Record(Target t, Reading r, long latency)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            var prev = previousRun.GetValueOrDefault(t.Id, latest[t.Id]);
            var changed = prev.Status != r.Status || prev.Reason != r.Reason || prev.Version != r.Version;
            var next = new State(t.Id, t.Name, t.Scope, r.Status, r.Live, r.Ready, r.Reason, r.Version, now,
                r.Status is "ready" or "reachable" ? now : prev.LastOkAt,
                latest[t.Id].IntervalSeconds, latency, prev.StateRevision + (changed ? 1 : 0));
            using var transaction = db.BeginTransaction();
            using var cmd = Command("INSERT OR REPLACE INTO states VALUES ($id,$source,$data)",
                ("$id", t.Id), ("$source", t.Endpoint.AbsoluteUri), ("$data", JsonSerializer.Serialize(next)));
            cmd.Transaction = transaction;
            cmd.ExecuteNonQuery();
            if (changed)
            {
                using var insert = Command("INSERT INTO history(id,tick,payload) VALUES ($id,$tick,$data)",
                    ("$id", t.Id), ("$tick", now.Ticks),
                    ("$data", JsonSerializer.Serialize(new Entry(now, r.Reason, next.Message()))));
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }
            using var prune = Command("DELETE FROM history WHERE tick < $cut", ("$cut", now.AddDays(-30).Ticks));
            prune.Transaction = transaction;
            prune.ExecuteNonQuery();
            transaction.Commit();
            previousRun.Remove(t.Id);
            latest[t.Id] = next;
        }
    }

    public State[] List(DateTime now)
    {
        lock (gate) return latest.Values.Select(s => s.At(now)).ToArray();
    }

    public (State, List<Entry>) Detail(string id, DateTime now)
    {
        lock (gate)
        {
            var events = new List<Entry>();
            using var cmd = Command("SELECT payload FROM history WHERE id=$id ORDER BY seq DESC LIMIT 20", ("$id", id));
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) events.Add(JsonSerializer.Deserialize<Entry>(reader.GetString(0))!);
            return (latest[id].At(now), events);
        }
    }
    public void Dispose() => db.Dispose();
}
