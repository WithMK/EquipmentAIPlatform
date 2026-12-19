using System.Text.RegularExpressions;
namespace HubAnalysis;

sealed record Query(string Snapshot, string? From = null, string? To = null, string? Pc = null, string? ExcludeLot = null,
    string? Code = null, bool AlarmsOnly = true, int Page = 0, string? Focus = null, string? CompareAt = null);

static class Report
{
    static object[] Durations(IEnumerable<LogRow> rows, Func<LogRow, bool> included, DateTime? split, List<Issue> issues)
    {
        var pairs = new List<(LogRow Row, long Ms)>();
        var operations = rows.Where(r => r.Phase != "Event");
        var keys = operations.GroupBy(r => (r.Pc, Id: Regex.Match(r.Data, @"\AExecId=([A-Za-z0-9_-]{1,80})\z").Groups[1].Value));
        foreach (var g in keys)
        {
            var first = g.FirstOrDefault(included);
            if (first == null) continue;
            void Reject(string reason) => issues.Add(new(first.FileId, first.Line, reason));
            if (g.Key.Id == "")
            {
                foreach (var r in g.Where(included)) issues.Add(new(r.FileId, r.Line, "NO_ID"));
                continue;
            }
            if (g.Count() == 1) { Reject("UNPAIRED"); continue; }
            var a = g.FirstOrDefault(r => r.Phase == "Start");
            var b = g.FirstOrDefault(r => r.Phase == "End");
            if (g.Count() != 2 || a == null || b == null) { Reject("OVERLAP"); continue; }
            if (!included(a) || !included(b)) { Reject("BOUNDARY"); continue; }
            if (b.At < a.At) { Reject("REVERSED"); continue; }
            if (a.Operation == "" || a.Operation != b.Operation || a.Scope != b.Scope || a.Recipe != b.Recipe ||
                a.Lot != b.Lot || a.Product != b.Product) { Reject("CONFLICT"); continue; }
            if (a.At < split && b.At >= split) { Reject("BOUNDARY"); continue; }
            pairs.Add((a, (b.At - a.At).Ticks / TimeSpan.TicksPerMillisecond));
        }
        static double? Median(long[] x) => x.Length == 0 ? null : (x[(x.Length - 1) / 2] + x[x.Length / 2]) / 2d;
        static long? P95(long[] x) => x.Length == 0 ? null : x[(int)Math.Ceiling(.95 * x.Length) - 1];
        return pairs.GroupBy(p => new { p.Row.Pc, p.Row.Recipe, p.Row.Scope, p.Row.Operation }).Select(g =>
        {
            var prior = g.Where(p => p.Row.At < split).Select(p => p.Ms).Order().ToArray();
            var current = g.Where(p => split == null || p.Row.At >= split).Select(p => p.Ms).Order().ToArray();
            var baseline = Median(prior);
            var median = Median(current);
            return new
            {
                g.Key.Pc,
                g.Key.Recipe,
                g.Key.Scope,
                g.Key.Operation,
                count = current.Length,
                median,
                p95 = P95(current),
                prior_count = prior.Length,
                baseline,
                prior_p95 = P95(prior),
                change = baseline > 0 ? (median - baseline) * 100 / baseline : null
            };
        }).OrderByDescending(g => g.count + g.prior_count).ToArray();
    }

    public static object Build(Export export, Query q, CancellationToken stop)
    {
        var m = export.Info;
        var from = SnapshotReader.Time(q.From ?? m.Start);
        var to = SnapshotReader.Time(q.To ?? m.End);
        DateTime? split = q.CompareAt == null ? null : SnapshotReader.Time(q.CompareAt);
        if (from >= to || from < SnapshotReader.Time(m.Start) || to > SnapshotReader.Time(m.End) || split <= from || split >= to ||
           q.Page is < 0 or > 5000 || q.Pc != null && !m.RequiredPcs.Contains(q.Pc)) throw new InvalidExport("INVALID_FILTER");
        var parsed = SnapshotReader.Read(export, stop);
        bool Included(LogRow r) => r.At >= from && r.At < to && (q.Pc == null || r.Pc == q.Pc) &&
            (string.IsNullOrEmpty(q.ExcludeLot) || r.Lot != q.ExcludeLot);
        var rows = parsed.Rows.Where(Included)
            .OrderBy(r => r.At).ThenBy(r => r.FileId, StringComparer.Ordinal).ThenBy(r => r.Line).ToArray();
        var alarms = rows.Where(r => r.Alarm).ToArray();
        var ranks = alarms.GroupBy(r => r.Operation).Select(g => new { code = g.Key, count = g.Count(), last = g.Last().At })
            .OrderByDescending(g => g.count).ThenBy(g => g.code, StringComparer.Ordinal).ToArray();
        var filtered = rows.Where(r => (!q.AlarmsOnly || r.Alarm) && (q.Code == null || r.Alarm && r.Operation == q.Code))
            .Reverse().ToArray();
        var page = filtered.Skip(20 * q.Page).Take(20).ToArray();
        var focus = q.Focus == null ? page.FirstOrDefault() : page.FirstOrDefault(r => r.Id == q.Focus);
        if (q.Focus != null && focus == null) throw new InvalidExport("INVALID_FILTER");
        var nearby = focus == null ? [] : rows.Where(r => r.Pc == focus.Pc && Math.Abs((r.At - focus.At).TotalSeconds) <= 60).ToArray();
        var index = Array.FindIndex(nearby, r => r.Id == focus?.Id);
        var issues = new List<Issue>();
        var duration = m.ExecutionRule == "none" ? null : Durations(parsed.Rows, Included, split, issues);
        var faults = parsed.Issues.Concat(issues).ToArray();
        return new
        {
            snapshot = export.Id,
            generated_at = DateTime.UtcNow,
            parser = "SEM_LOG 2.0 / 1",
            total = rows.Length,
            alarms = alarms.Length,
            unique = ranks.Length,
            rank = ranks.Take(10),
            duration = duration?.Take(200),
            groups = duration?.Length,
            issues = faults.GroupBy(i => i.Reason).Select(g => new { reason = g.Key, count = g.Count(), sample = g.Take(5) }),
            rejected = parsed.Issues.Count,
            pair_errors = issues.Count,
            matched = filtered.Length,
            items = page,
            focus,
            context = nearby.Skip(Math.Max(0, index - 10)).Take(21),
            nearby_count = nearby.Length,
            source = m.Files.FirstOrDefault(f => f.FileId == focus?.FileId),
            references = m.References.Where(r => focus?.Alarm == true && r.Alarm == focus.Operation &&
                !string.IsNullOrWhiteSpace(m.Deployment) && r.Deployment == m.Deployment)
        };
    }
}
