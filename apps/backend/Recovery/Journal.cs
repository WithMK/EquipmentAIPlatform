using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

record Observation(string State, string Instance, bool Idle)
{
    public static Observation Unknown => new("unknown", "", false);
    public bool Allows(string action, bool managed) => Idle && ((action == "start" && State == "stopped")
        || (action == "restart" && (State == "not_ready" || managed && State == "ready") && Instance.Length > 0));
}
record Sample(Observation Observation, long Revision, string Config, DateTime At)
{
    public bool Fresh(DateTime now) => At <= now && now - At <= TimeSpan.FromSeconds(6);
}
record Ticket(string RequestId, string ServiceId, string Action, long StateRevision, string ConfigVersion,
    string RequestedBy, string Reason, DateTime CreatedAt, DateTime ExpiresAt,
    string Status = "pending", string? DecidedBy = null, string? DecisionReason = null, string? ResultCode = null, string? Resolution = null)
{
    public string[] Impact => ServiceId switch { "rag" => ["EquipmentRAG 지식 검색", "Hermes 검색 연동"], "hermes" => ["Hermes AI Assistant"], _ => ["로컬 시험 워커"] };
    [JsonIgnore] public bool Active => Status is "pending" or "approved" or "executing" or "verifying" or "indeterminate";
}
record Audit(string EventId, DateTime At, string? RequestId, string ServiceId, string Actor, string Action, string Result, string TraceId);
record CommandBody(string? ServiceId, string? Action, long? StateRevision, string? Reason, string? Decision);
record Outcome(int Code, string Error, Ticket? Request = null);

sealed class Journal
{
    readonly Policy policy;
    readonly string connection;
    public Journal(Policy policy)
    {
        Directory.CreateDirectory(policy.Data);
        this.policy = policy;
        connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(policy.Data, "recovery.db"),
            Pooling = false,
            DefaultTimeout = 3
        }.ToString();
        using var db = Open();
        using var init = db.CreateCommand();
        init.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS sample(id INTEGER PRIMARY KEY, data TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS tickets(id TEXT PRIMARY KEY, active INTEGER NOT NULL, data TEXT NOT NULL, grants TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS single_active ON tickets(active) WHERE active=1;
            CREATE TABLE IF NOT EXISTS operations(scope TEXT PRIMARY KEY, body TEXT NOT NULL, id TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(seq INTEGER PRIMARY KEY AUTOINCREMENT, ticket TEXT, data TEXT NOT NULL);
            CREATE TRIGGER IF NOT EXISTS no_audit_update BEFORE UPDATE ON audit BEGIN SELECT RAISE(ABORT,'immutable'); END;
            CREATE TRIGGER IF NOT EXISTS no_audit_delete BEFORE DELETE ON audit BEGIN SELECT RAISE(ABORT,'immutable'); END;
            """;
        init.ExecuteNonQuery();
    }
    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    // BEGIN IMMEDIATE serializes submit, approval, claim and audit across both processes.
    T Write<T>(Func<Unit, T> operation)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        var result = operation(new Unit(db, tx, policy));
        tx.Commit();
        return result;
    }

    sealed class Unit(SqliteConnection db, SqliteTransaction tx, Policy policy)
    {
        SqliteCommand Query(string sql, object?[] args)
        {
            var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            for (int i = 0; i < args.Length; ++i) cmd.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
            return cmd;
        }
        public void Run(string sql, params object?[] args)
        {
            using var cmd = Query(sql, args);
            cmd.ExecuteNonQuery();
        }
        public string? Value(string sql, params object?[] args)
        {
            using var cmd = Query(sql, args);
            return cmd.ExecuteScalar() as string;
        }
        public List<T> Rows<T>(string sql, params object?[] args)
        {
            using var cmd = Query(sql, args);
            using var reader = cmd.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(0))!);
            return rows;
        }
        public Ticket? Active => Rows<Ticket>("SELECT data FROM tickets WHERE active=1").SingleOrDefault();
        public Ticket? Find(string id) => Rows<Ticket>("SELECT data FROM tickets WHERE id=$p0", id).SingleOrDefault();
        public Sample? Latest => Rows<Sample>("SELECT data FROM sample WHERE id=1").SingleOrDefault();
        public void Log(string? id, string actor, string action, string result)
        {
            var entry = new Audit(Guid.NewGuid().ToString("N"), DateTime.UtcNow, id, policy.Target, actor, action, result, Guid.NewGuid().ToString("N"));
            Run("INSERT INTO audit(ticket,data) VALUES($p0,$p1)", id, JsonSerializer.Serialize(entry));
        }
        public Ticket Save(Ticket t, string actor, string? grants = null)
        {
            if (grants != null)
                Run("INSERT INTO tickets VALUES($p0,1,$p1,$p2)", t.RequestId, JsonSerializer.Serialize(t), grants);
            else
                Run("UPDATE tickets SET active=$p0,data=$p1 WHERE id=$p2", t.Active ? 1 : 0, JsonSerializer.Serialize(t), t.RequestId);
            Log(t.RequestId, actor, t.Status, t.ResultCode ?? t.Action);
            return t;
        }
    }

    string? Grants() => policy.Roles() is { } r ? r.Operator + ":" + r.Approver : null;
    Ticket? Validate(Unit u)
    {
        var t = u.Active;
        if (t == null || t.Status is not ("pending" or "approved")) return t;
        var now = DateTime.UtcNow;
        var s = u.Latest;
        if (now >= t.ExpiresAt || now < t.CreatedAt)
            return u.Save(t with { Status = "expired", ResultCode = "TTL" }, "system");
        if (s == null || !s.Fresh(now) || s.Config != policy.Version || t.ConfigVersion != policy.Version ||
           s.Revision != t.StateRevision || !s.Observation.Allows(t.Action, policy.Service != null) ||
           u.Value("SELECT grants FROM tickets WHERE id=$p0", t.RequestId) != Grants())
            return u.Save(t with { Status = "invalidated", ResultCode = "PRECONDITION_CHANGED" }, "system");
        return t;
    }

    public void Denial(string role, string reason) => Write(u => { u.Log(null, role, "denied", reason); return true; });
    public Ticket? Get(string id) => Write(u => { Validate(u); return u.Find(id); });
    public object Board() => Write<object>(u =>
    {
        Validate(u);
        var s = u.Latest;
        var ok = s != null && s.Config == policy.Version && s.Fresh(DateTime.UtcNow);
        var observation = ok ? s!.Observation : Observation.Unknown;
        return new
        {
            service_id = policy.Target,
            driver = policy.Driver,
            state = observation.State,
            idle = observation.Idle,
            checked_at = s?.At,
            state_revision = s?.Revision ?? 0,
            executor_online = ok,
            allowed = new[] { "start", "restart" }.Where(a => observation.Allows(a, policy.Service != null)).ToArray(),
            items = u.Rows<Ticket>("SELECT data FROM tickets ORDER BY rowid DESC LIMIT 50")
        };
    });
    public object Events(string? id, long before, int limit, DateTime from, DateTime to) => Write<object>(u =>
    {
        var page = u.Rows<Audit>("""
          SELECT data FROM audit WHERE ($p0 IS NULL OR ticket=$p0) AND seq < $p1
          AND julianday(json_extract(data,'$.At')) >= julianday($p2)
          AND julianday(json_extract(data,'$.At')) < julianday($p3)
          ORDER BY seq DESC LIMIT $p4
          """, id, before, from.ToString("O"), to.ToString("O"), limit + 1);
        var cursor = page.Count <= limit ? null : u.Value("SELECT CAST(seq AS TEXT) FROM audit WHERE json_extract(data,'$.EventId')=$p0", page[limit - 1].EventId);
        return new { items = page.Take(limit), next_cursor = cursor };
    });

    public Outcome Submit(string actor, string? id, CommandBody input, string key, string authorization)
    {
        return Write(u =>
        {
            Outcome Reject(int code, string error)
            {
                u.Log(id != null && u.Find(id) != null ? id : null, actor, "denied", error);
                return new Outcome(code, error);
            }
            var scope = actor + ":" + (id ?? "new") + ":" + key;
            if ((id == null ? Policy.Operator : Policy.Approver) != actor) return Reject(403, "ROLE_DENIED");
            var grants = Grants();
            if (grants == null || policy.Identify(authorization) != actor) return Reject(403, "REVOKED");
            if (input.Reason == null || input.Reason.Trim().Length is < 1 or > 300 || input.Reason.Any(char.IsControl))
                return Reject(422, "INVALID_REASON");
            var body = JsonSerializer.Serialize(input);
            Validate(u);
            var replay = u.Value("SELECT id FROM operations WHERE scope=$p0", scope);
            if (replay != null)
            {
                if (body != u.Value("SELECT body FROM operations WHERE scope=$p0", scope)) return Reject(409, "KEY_CONFLICT");
                return new Outcome(202, "", u.Find(replay));
            }
            Ticket t;
            var now = DateTime.UtcNow;
            if (id == null)
            {
                if (input.ServiceId != policy.Target || input.Action is not ("start" or "restart") || input.Decision != null)
                    return Reject(422, "UNSUPPORTED_TARGET");
                if (u.Active != null) return Reject(409, "IN_PROGRESS");
                var s = u.Latest;
                if (s == null || !s.Fresh(now) || s.Config != policy.Version || s.Revision != input.StateRevision
                    || !s.Observation.Allows(input.Action, policy.Service != null)) return Reject(409, "STATE_CHANGED");
                t = u.Save(new Ticket(Guid.NewGuid().ToString("N"), policy.Target, input.Action, s.Revision,
                    policy.Version, actor, input.Reason.Trim(), now, now.AddMinutes(5)), actor, grants);
            }
            else
            {
                if (input.Decision is not ("approve" or "reject") || input.Action != null || input.ServiceId != null || input.StateRevision != null)
                    return Reject(422, "INVALID_DECISION");
                var old = u.Find(id);
                if (old == null) return Reject(404, "NOT_FOUND");
                if (old.RequestedBy == actor) return Reject(403, "SELF_APPROVAL");
                if (old.Status != "pending") return Reject(409, "ALREADY_CLOSED");
                t = u.Save(old with
                {
                    Status = input.Decision == "approve" ? "approved" : "rejected",
                    DecidedBy = actor,
                    DecisionReason = input.Reason.Trim()
                }, actor);
            }
            u.Run("INSERT INTO operations VALUES($p0,$p1,$p2)", scope, body, t.RequestId);
            return new Outcome(202, "", t);
        });
    }

    public bool StillAuthorized(Ticket t) => Write(u => u.Active == t && t.ExpiresAt > DateTime.UtcNow &&
        t.CreatedAt <= DateTime.UtcNow && t.ConfigVersion == policy.Version &&
        u.Value("SELECT grants FROM tickets WHERE id=$p0", t.RequestId) == Grants());

    // Offline only. Close the uncertain ticket without asserting a successful recovery.
    public bool Reconcile(string id, string authorization, string reason) => Write(u =>
    {
        if (policy.Identify(authorization) != Policy.Approver || reason.Length is < 1 or > 300 ||
            reason.Any(char.IsControl) || u.Active is not { Status: "indeterminate" } t || t.RequestId != id)
            return false;
        u.Save(t with { Status = "failed", ResultCode = "MANUALLY_CLOSED", Resolution = reason }, Policy.Approver);
        return true;
    });

    public void Recover() => Write(u =>
    {
        if (u.Active is { } t && t.Status != "indeterminate")
        {
            var status = t.Status is "executing" or "verifying" ? "indeterminate" : "invalidated";
            u.Save(t with { Status = status, ResultCode = "EXECUTOR_RESTARTED" }, "executor");
        }
        u.Run("DELETE FROM sample");
        return true;
    });

    public Ticket? Observe(Observation observation, bool claim) => Write<Ticket?>(u =>
    {
        var last = u.Latest;
        var now = DateTime.UtcNow;
        var revision = last != null && last.Observation == observation && last.Fresh(now)
            ? last.Revision : (last?.Revision ?? now.Ticks / 10000) + 1;
        var s = new Sample(observation, revision, policy.Version, now);
        u.Run("INSERT OR REPLACE INTO sample VALUES(1,$p0)", JsonSerializer.Serialize(s));
        if (last != null && !last.Fresh(now) && u.Active is { Status: "approved" or "pending" } stale)
            u.Save(stale with { Status = "invalidated", ResultCode = "HEARTBEAT_GAP" }, "executor");
        var t = Validate(u);
        if (!claim || t?.ServiceId != policy.Target || t is not { Status: "approved", RequestedBy: Policy.Operator, DecidedBy: Policy.Approver })
            return null;
        return u.Save(t with { Status = "executing" }, "executor");
    });

    public void Transition(string id, string from, string to, string? code = null) => Write(u =>
    {
        var t = u.Active;
        if (t == null || t.RequestId != id || t.Status != from) throw new InvalidOperationException("Lost execution lease");
        u.Save(t with { Status = to, ResultCode = code }, "executor");
        return true;
    });
}
