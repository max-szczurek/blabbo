using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Knowledge;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

// Both readers supply the authenticated owner and a verified root agent.
// Aggregate readers never materialize comments or question text.
public sealed class OwnerPerformance(BlabboDbContext db, DiagnosticWriter diagnostics, TimeProvider clock)
{
    public Task<UsageDaily?> UsageAsync(Guid owner, Guid id, DateOnly today, CancellationToken ct) =>
        db.UsageDailies.AsNoTracking().SingleOrDefaultAsync(u =>
            u.AccountId == owner && u.AgentId == id && u.DateUtc == today, ct);

    public async Task<(AnalyticsSummary Current, AnalyticsSummary Previous, DateOnly? LatestDay, bool HasGaps)>
        MetricsAsync(Guid owner, Guid id, DateOnly today, int days, string traffic, string mode, CancellationToken ct)
    {
        var start = today.AddDays(1-days);
        var from = days == 90 ? start : start.AddDays(-days);
        var rows = await db.Database.SqlQuery<MetricBucket>($"""
            SELECT DateUtc AS [Day], Outcome, FirstBucket, TotalBucket, SUM(Requests) Requests,
                SUM(Accepted) Accepted, SUM(QuotaRejected) Rejections, SUM(Calls) Calls,
                SUM(Retries) Retries, SUM(InputTokens) Inputs, SUM(OutputTokens) Outputs
            FROM dbo.TurnMetricDaily
            WHERE AccountId={owner} AND RootId={id} AND DateUtc BETWEEN {from} AND {today}
              AND ({traffic}='all' OR Traffic={traffic}) AND ({mode}='all' OR Surface={mode})
            GROUP BY DateUtc, Outcome, FirstBucket, TotalBucket
            """).ToListAsync(ct);
        var latestDay = rows.Max(r => (DateOnly?)r.Day);
        var current = new AnalyticsSummary(rows.Where(r => r.Day >= start).ToList());
        var previous = new AnalyticsSummary(rows.Where(r => r.Day < start).ToList());

        // Compare per revision owner and day before filtering. Opposite gaps must not cancel across days.
        var hasGaps = await db.Database.SqlQuery<int>($"""
            SELECT TOP(1) 1 AS [Value] FROM (
                SELECT AgentId, DateUtc, Accepted, QuotaRejected, InputTokens, OutputTokens
                FROM dbo.TurnMetricDaily WHERE AccountId={owner} AND RootId={id} AND DateUtc BETWEEN {from} AND {today}
                UNION ALL
                SELECT u.AgentId, u.DateUtc, -u.Turns, -u.RejectedRequests, -u.InputTokens, -u.OutputTokens
                FROM dbo.UsageDaily u JOIN dbo.Agent a ON a.Id=u.AgentId AND a.AccountId=u.AccountId
                WHERE u.AccountId={owner} AND (a.Id={id} OR a.DraftOfId={id}) AND u.DateUtc BETWEEN {from} AND {today}
            ) d GROUP BY AgentId, DateUtc
            HAVING SUM(Accepted)<>0 OR SUM(QuotaRejected)<>0 OR SUM(InputTokens)<>0 OR SUM(OutputTokens)<>0
            """).AnyAsync(ct);
        return (current, previous, latestDay, hasGaps);
    }

    public async Task<DiagnosticSample> SampleAsync(Guid owner, Guid id, DateTime now, int traceDays, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now);
        var sample = new DiagnosticSample();
        // Diagnostics lack a reliable traffic dimension. Never attribute this sample to a filtered cohort.
        var cutoff = today.AddDays(1-traceDays).ToDateTime(TimeOnly.MinValue);
        var rows = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == owner &&
            t.AgentId == id && t.CreatedUtc >= cutoff && t.CreatedUtc <= now &&
            (t.ConversationId == null || db.Conversations.Any(c => c.Id == t.ConversationId &&
                c.AccountId == owner && c.DeletedUtc == null && db.Agents.Any(a => a.Id == c.AgentId &&
                    a.AccountId == owner && (a.Id == id || a.DraftOfId == id)))))
            .OrderByDescending(t => t.CreatedUtc).Take(500)
            .Select(t => new { t.Id, t.ConversationId, t.Payload }).ToListAsync(ct);
        foreach (var row in rows) sample.Add(row.Id, row.ConversationId, TraceReport.Read(row.Payload));
        return sample;
    }

    private sealed record Observation(KnowledgeRead Read, Guid Turn, DateTime Time, bool Selected, bool Cited);
    public async Task<(List<SourcePerformanceModel.Row> Rows, int Sample, int Unknown)> SourcesAsync(
        Guid owner, Guid id, string traffic, CancellationToken ct)
    {
        var owned = db.Agents.Where(a => a.AccountId == owner && a.DeletedUtc == null);
        var rows = new List<SourcePerformanceModel.Row>();
        int sample = 0, unknown = 0;
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-diagnostics.Days);
        var chats = db.Conversations.Where(c => c.AccountId == owner && c.DeletedUtc == null &&
            owned.Any(a => a.Id == c.AgentId && (a.Id == id || a.DraftOfId == id)));
        var reports = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == owner && t.AgentId == id
                && t.CreatedUtc >= since && (t.ConversationId == null || chats.Any(c => c.Id == t.ConversationId)))
            .OrderByDescending(t => t.CreatedUtc).ThenByDescending(t => t.Id).Take(500).ToListAsync(ct);
        var observations = new List<Observation>();
        foreach (var row in reports)
        {
            var report = TraceReport.Read(row.Payload);
            if (report == null || report.Searches == 0 || traffic != (report.Mode switch
                {
                    "Widget" or "Blabbo-managed" or "Host-managed" => "visitors",
                    "Preview" or "Draft test" => "preview",
                    "Published test" => "published",
                    _ => null
                })) continue;
            sample++;
            // Missing attribution must not turn a citation into a negative observation.
            if (report.Outcome is not ("grounded" or "uncited" or "no_evidence" or "clarify")
                || diagnostics.Open(row) is not { Retrieved: { } retrieved, Selected: { } selected, Cited: { } cited }
                || (report.Outcome == "grounded") != (cited.Length > 0)
                || cited.Length > report.Citations || (report.Hits > 0 && retrieved.Length == 0)
                || selected.Except(retrieved).Any()
                || cited.Any(source => selected.Count(r => r.SourceId == source) != 1))
            {
                unknown++;
                continue;
            }
            foreach (var read in retrieved)
                observations.Add(new(read, row.TurnId ?? row.Id, row.CreatedUtc, selected.Contains(read),
                    read.SourceId is Guid source && cited.Contains(source)));
        }
        var names = await KnowledgeInspection.ResolveAsync(db, owner, id,
            observations.Select(o => o.Read).Distinct().ToArray(), traffic == "preview", ct);
        foreach (var group in observations.Where(o => names.ContainsKey(o.Read)).GroupBy(o => o.Read)
                     .OrderBy(g => names[g.Key]).ThenBy(g => g.Key.SourceId))
        {
            var turns = group.GroupBy(o => o.Turn).ToArray();
            var selections = turns.Where(t => t.Any(o => o.Selected)).Select(t => t.Min(o => o.Time)).ToArray();
            var count = turns.Count(t => t.Any(o => o.Cited));
            var label = names[group.Key];
            if (names.Values.Count(n => n == label) > 1)
                label += " · " + group.Key.SourceId!.Value.ToString("N")[^8..];
            rows.Add(new(label, turns.Length, selections.Length, count, unknown == 0 && selections.Length > 0
                && SourcePerformanceModel.RarelyCited(selections.Length, count, selections.Max() - selections.Min())));
        }
        return (rows, sample, unknown);
    }

    public async Task<(bool Enabled, FeedbackModel.Totals Counts)> FeedbackAsync(Guid owner, Guid id, DateTime cutoff, CancellationToken ct)
    {
        var enabled = await db.Database.SqlQuery<bool>($"""
            SELECT Enabled AS Value FROM dbo.FeedbackSetting WHERE AccountId={owner} AND AgentId={id}
            """).SingleOrDefaultAsync(ct);
        var counts = await db.Database.SqlQuery<FeedbackModel.Totals>($"""
            SELECT COUNT(*) Responses, COUNT(Rating) Ratings, COUNT(CASE WHEN Rating=1 THEN 1 END) Positive
            FROM dbo.FeedbackResponse r WHERE AccountId={owner} AND AgentId={id} AND CreatedUtc>{cutoff}
              AND (ConversationId IS NULL OR EXISTS (SELECT 1 FROM dbo.Conversation c
                WHERE c.Id=r.ConversationId AND c.AccountId=r.AccountId AND c.AgentId=r.AgentId AND c.DeletedUtc IS NULL))
            """).SingleAsync(ct);
        return (enabled, counts);
    }

    public sealed class Gaps
    {
        public int Sample, Missing;
        public Dictionary<string,int> Host { get; } = [];
        public Dictionary<string,int> Problems { get; } = [];
        public List<(Guid Id, Guid Chat, Guid Turn, DateTime Time, string Mode, string Reason, byte? Review)> Pending { get; } = [];
    }

    public async Task<Gaps> GapsAsync(Guid owner, Guid id, bool tests, CancellationToken ct)
    {
        var owned = db.Agents.Where(a => a.AccountId == owner && a.DeletedUtc == null);
        var chats = db.Conversations.Where(c => c.AccountId == owner && c.DeletedUtc == null &&
            owned.Any(a => a.Id == c.AgentId && (a.Id == id || a.DraftOfId == id)));
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-diagnostics.Days);
        var gaps = new Gaps();
        var rows = await db.TurnDiagnostics.Where(t => t.AccountId == owner && t.AgentId == id && t.CreatedUtc >= since).Where(t => t.ConversationId == null || chats.Any(c => c.Id == t.ConversationId))
            .OrderByDescending(t => t.CreatedUtc).ThenByDescending(t => t.Id).Take(500)
            .Select(t => new { t.Id,t.ConversationId,t.TurnId,t.CreatedUtc,t.Payload,t.GapReview }).ToListAsync(ct);
        foreach (var row in rows)
        {
            var report = TraceReport.Read(row.Payload);
            if (report == null || !(tests ? report.Mode is "Preview" or "Draft test" or "Published test" :
                report.Mode is "Widget" or "Blabbo-managed" or "Host-managed")) continue;
            gaps.Sample++;
            if (GapsModel.Reason(report) is not string reason) continue;
            if (report.Mode == "Host-managed")
                gaps.Host[reason] = gaps.Host.GetValueOrDefault(reason) + 1;
            else if (report.SearchIssue != null || report.Outcome is not ("no_evidence" or "uncited" or "clarify"))
                gaps.Problems[reason] = gaps.Problems.GetValueOrDefault(reason) + 1;
            else if (row.ConversationId is Guid chat && row.TurnId is Guid turn)
                gaps.Pending.Add((row.Id,chat,turn,row.CreatedUtc,report.Mode,reason,row.GapReview));
            else gaps.Missing++;
        }
        // Use the same visibility rules as the question list. Only project IDs here.
        if (gaps.Pending.Count > 0)
        {
            var chatIds = gaps.Pending.Select(x => x.Chat).Distinct().ToArray();
            var turns = gaps.Pending.Select(x => x.Turn).Distinct().ToArray();
            var pairs = await VisibleQuestions(owner, chatIds, turns)
                .Select(m => new { m.ConversationId, m.TurnId }).ToListAsync(ct);
            var visible = pairs.Select(p => (p.ConversationId, p.TurnId)).ToHashSet();
            gaps.Missing += gaps.Pending.RemoveAll(p => !visible.Contains((p.Chat, p.Turn)));
        }
        return gaps;
    }

    internal IQueryable<ConversationMessage> VisibleQuestions(Guid owner, Guid[] chats, Guid[] turns)
    {
        return db.ConversationMessages.AsNoTracking().Where(m => m.AccountId == owner && m.Role == "user" &&
            chats.Contains(m.ConversationId) && turns.Contains(m.TurnId) && m.KnowledgeReadsJson == null &&
            !m.IsIncomplete && m.DisplayText.Trim() != "" && !m.ContentJson.Contains("\"tool_result\""));
    }
}
