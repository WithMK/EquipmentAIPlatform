using System.Globalization;
using System.Text.RegularExpressions;
namespace HubAnalysis;

sealed record Ask(string Machine, string Question, Plan? Previous = null, bool Review = false);
sealed record Plan(string Machine, DateOnly From, DateOnly To, string Kind, string? Pc, string? ExcludeLot, string? Code, string? Operation, string? Leading = null);
sealed record Answer(object Result, string? ReviewCode, string Deployment);

static class Questions
{
    const string Alarm = @"(?<![A-Za-z0-9_-])[A-Za-z]{1,8}-[0-9]{1,8}(?![A-Za-z0-9_-])";
    static void Require(bool ok, string reason = "CLARIFY")
    {
        if (!ok) throw new InvalidExport(reason);
    }

    // A closed set of read-only queries. Neither model output nor user text becomes SQL.
    static Plan Interpret(Ask input, Export[] catalog)
    {
        var text = input.Question.Trim();
        var prev = input.Previous;
        Require(text.Length is > 0 and <= 500 && (prev == null || (prev.Machine == input.Machine && prev.To.Year < 9999)));
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        bool Has(string pattern) => Regex.IsMatch(text, pattern, options);
        string? One(string pattern)
        {
            var hits = Regex.Matches(text, pattern, options).Select(x => x.Groups[1].Value).Distinct().ToArray();
            Require(hits.Length <= 1);
            return hits.FirstOrDefault();
        }
        Require(!Has(@"재시작|삭제|정지|실행해|명령|초기화|평균|지난주|이번\s*주|지난달|개월|오늘|그제|어제부터|\d+\s*(시(?!간)|월|분(?!석))|\d+:\d+|\d+일\s*전|상위\s*\d+|top\s*\d+|설비별|원인.*확정"));
        var dates = Regex.Matches(text, @"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)").Select(x => x.Value).ToArray();
        DateOnly Parse(string v) => DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new InvalidExport("DATE_RANGE");
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(9)).AddDays(-1);
        var recent = One(@"(?:최근|지난)\s*([0-9]{1,2})\s*일");
        var week = Has(@"(?:최근|지난)\s*(일주일|한\s*주)");
        var latest = Has("최신|마지막 수집");
        Require(dates.Length <= 2 && new[] { dates.Length > 0, Has("어제"), recent != null, week, latest }.Count(x => x) <= 1, "DATE_RANGE");
        Require(!Has(@"\d{4}[./]|\d{4}-\d-") && (!Has(@"(?:최근|지난)\s*\d|\d+\s*일간") || recent != null), "DATE_RANGE");
        var last = Parse(catalog.Max(x => x.Info.Start)![..10]);
        var from = latest ? last : prev?.From ?? last;
        var to = latest ? last : prev?.To ?? last;
        if (dates.Length > 0) { from = Parse(dates[0]); to = Parse(dates[^1]); }
        if (Has("어제") || recent != null || week)
        {
            var n = week ? 7 : recent == null ? 1 : int.Parse(recent, CultureInfo.InvariantCulture);
            from = yesterday.AddDays(1 - n); to = yesterday;
        }
        Require(to.Year < 9999 && to.DayNumber - from.DayNumber is >= 0 and < 7, "DATE_RANGE");

        var lot = One(@"\b(LOT[-_][a-z0-9_-]+)\s*(?:을|를)?\s*(?:제외|빼)") ??
            One(@"\bLOT\s+([a-z0-9_-]+)\s*(?:을|를)?\s*(?:제외|빼)");
        Require(!Has("LOT|제외|빼") || lot != null || Has(@"전체\s*LOT"));
        var pcNames = catalog.SelectMany(s => s.Info.RequiredPcs).Distinct().ToArray();
        var pcs = pcNames.Where(pc => Has(@"(?<![a-z0-9_-])" + Regex.Escape(pc) + @"(?![a-z0-9_-])")).ToArray();
        Require(pcs.Length <= 1);
        var allPc = Has(@"전체\s*PC|모든\s*PC");
        var pc = allPc ? null : pcs.FirstOrDefault() ?? prev?.Pc;
        var code = One("((?!LOT-)" + Alarm + ")");
        var timing = Has(@"소요|동작\s*시간|중앙값|p95|수행\s*시간|걸렸|처리\s*시간");
        var alarms = Has("알람|알림|경보|alarm");
        var logs = Has("로그|기록|이벤트");
        var context = Has("직전|전후|주변|상세|관련 코드|조치|원인|문서");
        Require(!timing || (!alarms && code == null));
        var kind = timing ? "duration" : code != null || alarms || context ? "alarm" : logs ? "logs" : prev?.Kind;
        Require(kind is "alarm" or "duration" or "logs");
        Require(timing || alarms || code != null || logs || context || lot != null || pcs.Length > 0 || allPc || dates.Length > 0 || week || recent != null || Has("어제|최신|전체 LOT|추이"));
        if (kind == "alarm" && code == null && !Has("전체 알람|순위|가장|빈도|최다")) code = prev?.Code;
        if (context || Has(@"(?:그|해당)\s*알람"))
        {
            code ??= prev?.Leading;
            Require(!string.IsNullOrWhiteSpace(code));
        }
        var op = One(@"(?:동작명|작업명)\s+([a-z][a-z0-9_-]*)");
        // Reject unexplained identifiers instead of silently dropping a PC, LOT or machine filter.
        var words = Regex.Matches(text, @"[a-zA-Z][a-zA-Z0-9_-]*").Select(x => x.Value)
            .Where(x => !new[] { input.Machine, pc, lot, code, op, "PC", "LOT", "P95", "alarm" }.Contains(x, StringComparer.OrdinalIgnoreCase)).Distinct().ToArray();
        if (kind == "duration" && op == null && words.Length == 1 && !Regex.IsMatch(words[0], @"\d")) op = words[0];
        else Require(words.Length == 0);
        Require(!Has(@"\bPC\b") || allPc || pcs.Length == 1);
        return new(input.Machine, from, to, kind!, pc, Has(@"전체\s*LOT") ? null : lot ?? prev?.ExcludeLot,
            kind == "alarm" ? code : null, kind == "duration" ? (Has("전체 동작") ? null : op ?? prev?.Operation) : null);
    }

    public static Answer Run(Ask input, IEnumerable<Export> source, CancellationToken stop)
    {
        var catalog = source.Where(x => x.Info.Machine == input.Machine).ToArray();
        Require(catalog.Length > 0, "NO_DATA");
        var plan = Interpret(input, catalog);
        var selections = new List<Export>();
        for (var i = 0; i <= plan.To.DayNumber - plan.From.DayNumber; i++)
        {
            var day = plan.From.AddDays(i);
            var windows = catalog.Where(s => DateOnly.FromDateTime(SnapshotReader.Time(s.Info.Start)) == day)
                .GroupBy(s => (s.Info.Start, s.Info.End)).ToArray();
            Require(windows.Length > 0, "GAP");
            Require(windows.Length == 1, "AMBIGUOUS");
            var ordered = windows[0].OrderByDescending(x => x.Info.Revision).ToArray();
            Require(ordered.Length == 1 || ordered[0].Info.Revision != ordered[1].Info.Revision, "AMBIGUOUS");
            var pick = ordered[0];
            Require(SnapshotReader.Ready(pick.Info), "INCOMPLETE");
            var start = day.ToDateTime(TimeOnly.MinValue);
            Require(pick.Info.TimeZone == "Asia/Seoul" && SnapshotReader.Time(pick.Info.End) <= start.AddDays(1), "WINDOW");
            if (plan.From != plan.To) Require(SnapshotReader.Time(pick.Info.Start) == start && SnapshotReader.Time(pick.Info.End) == start.AddDays(1), "GAP");
            selections.Add(pick);
        }
        var m = selections[0].Info;
        Require(selections.All(x => x.Info.Synthetic == m.Synthetic && x.Info.Deployment == m.Deployment &&
            x.Info.AlarmType == m.AlarmType && x.Info.AlarmStatus == m.AlarmStatus && x.Info.ExecutionRule == m.ExecutionRule &&
            x.Info.RequiredPcs.Order().SequenceEqual(m.RequiredPcs.Order())), "INCOMPATIBLE");
        Require(plan.Pc == null || m.RequiredPcs.Contains(plan.Pc));
        Require(plan.Kind != "duration" || m.ExecutionRule != "none", "NO_RULE");

        var counts = new Dictionary<string, int>();
        var days = new List<object>();
        var times = new List<(string Day, Report.Timing Value)>();
        var total = 0;
        var rejected = 0;
        var pairErrors = 0;
        var excluded = 0;
        LogRow? focus = null;
        LogRow[] nearby = [];
        Export? basis = null;
        var nearbyCount = 0;
        foreach (var export in selections)
        {
            var info = export.Info;
            var data = SnapshotReader.Read(export, stop);
            rejected += data.Issues.Count;
            bool Included(LogRow r) => (plan.Pc == null || plan.Pc == r.Pc) && (plan.ExcludeLot == null || plan.ExcludeLot != r.Lot);
            excluded += data.Rows.Count(r => (plan.Pc == null || plan.Pc == r.Pc) && plan.ExcludeLot == r.Lot);
            var rows = data.Rows.Where(Included).OrderBy(r => r.At).ThenBy(r => r.FileId, StringComparer.Ordinal).ThenBy(r => r.Line).ToArray();
            var hits = rows.Where(r => plan.Kind switch
            {
                "alarm" => r.Alarm && (plan.Code == null || r.Operation.Equals(plan.Code, StringComparison.OrdinalIgnoreCase)),
                "duration" => r.Phase != "Event" && (plan.Operation == null || r.Operation.Equals(plan.Operation, StringComparison.OrdinalIgnoreCase)),
                _ => true
            }).ToArray();
            int matched = hits.Length;
            if (plan.Kind == "duration")
            {
                var errors = new List<Issue>();
                var stats = Report.Durations(data.Rows, Included, null, errors).Where(t => plan.Operation == null || t.Operation.Equals(plan.Operation, StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(times.Count + stats.Length <= 100, "TOO_MANY");
                times.AddRange(stats.Select(t => (info.Start[..10], t)));
                pairErrors += errors.Count;
                matched = stats.Sum(t => t.Count);
            }
            else if (plan.Kind == "alarm")
            {
                foreach (var r in hits) counts[r.Operation] = counts.GetValueOrDefault(r.Operation) + 1;
            }
            total += matched;
            days.Add(new { snapshot = export.Id, info.Start, info.End, info.Revision, info.CollectedAt, matched, rejected = data.Issues.Count });
            if (hits.Length == 0) continue;
            focus = hits[^1]; basis = export;
            var local = rows.Where(r => r.Pc == focus.Pc && Math.Abs((r.At - focus.At).TotalSeconds) <= 60).ToArray();
            nearbyCount = local.Length;
            nearby = local.Skip(Math.Max(0, Array.IndexOf(local, focus) - 5)).Take(11).ToArray();
        }
        var rank = counts.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).Take(10).Select(k => new { code = k.Key, count = k.Value }).ToArray();
        if (rank.Length == 1 || rank.Length > 1 && rank[0].count > rank[1].count)
            plan = plan with { Leading = rank[0].code.Length <= 80 ? rank[0].code : null };
        var answer = plan.Kind switch
        {
            "logs" => $"조건에 맞는 유효 로그는 {total:N0}행입니다.",
            "duration" => total == 0 ? "계산 가능한 실행 쌍이 없습니다." : $"유효한 실행 {total:N0}건을 PC·레시피·범위·동작별로 계산했습니다.",
            _ => plan.Code != null ? $"{plan.Code} 발생 알람은 {total:N0}건입니다." : total == 0 ? "발생 알람이 없습니다." :
                $"알람 {total:N0}건 중 {rank[0].code}가 {rank[0].count:N0}건으로 가장 많습니다." + (rank.Length > 1 && rank[1].count == rank[0].count ? " (공동 1위)" : "")
        };
        var trend = times.GroupBy(t => (t.Value.Pc, t.Value.Recipe, t.Value.Scope, t.Value.Operation)).SelectMany(group =>
        {
            var first = group.First().Value.Median;
            return group.Select(t => new
            {
                t.Day,
                t.Value.Pc,
                t.Value.Recipe,
                t.Value.Scope,
                t.Value.Operation,
                t.Value.Count,
                t.Value.Median,
                t.Value.P95,
                Change = first > 0 && t.Day != group.First().Day ? (t.Value.Median - first) * 100 / first : null
            });
        }).ToArray();
        if (trend.Length > 0 && trend.Select(x => (x.Pc, x.Recipe, x.Scope, x.Operation)).Distinct().Count() == 1)
        {
            var a = trend.First();
            var b = trend.Last();
            answer = $"{b.Operation} 동작 {total:N0}건을 확인했습니다. ";
            if (a.Day == b.Day) answer += $"{b.Day} 중앙값은 {b.Median:N1}ms, p95는 {b.P95:N0}ms입니다.";
            else
            {
                answer += $"중앙값은 {a.Day} {a.Median:N1}ms에서 {b.Day} {b.Median:N1}ms로 ";
                answer += b.Change switch
                {
                    null => "변했습니다. 기준값이 0이라 증감률은 계산하지 않았습니다.",
                    0 => "동일합니다.",
                    > 0 => $"{b.Change:F1}% 증가했습니다.",
                    _ => $"{Math.Abs(b.Change.Value):F1}% 감소했습니다."
                };
            }
        }
        string? preceding = null;
        if (plan.Code != null && focus != null)
        {
            var before = nearby.LastOrDefault(x => x.At < focus.At);
            preceding = before == null ? "표시된 범위에서 앞선 시각의 기록이 없습니다." :
                $"마지막 발생 {(focus.At - before.At).TotalSeconds:0.###}초 전, {before.Pc}에서 {before.Operation} ({before.Status}) 기록이 있습니다.";
        }
        var reviewCode = plan.Kind == "alarm" && plan.Code != null && focus != null && Regex.IsMatch(focus.Operation, @"\A[A-Za-z]{1,8}-[0-9]{1,8}\z") ? focus.Operation : null;
        return new(new
        {
            plan,
            answer,
            preceding,
            total,
            days,
            rank,
            trend,
            rejected,
            pairErrors,
            excluded,
            m.Deployment,
            m.Synthetic,
            focus,
            nearby,
            nearbyCount,
            snapshot = basis?.Id,
            source = basis?.Info.Files.Single(f => f.FileId == focus!.FileId),
            references = basis?.Info.References.Where(r => focus!.Alarm && r.Alarm == focus.Operation && r.Deployment == m.Deployment && !string.IsNullOrWhiteSpace(m.Deployment)).Take(5) ?? []
        }, reviewCode, m.Deployment);
    }
}
