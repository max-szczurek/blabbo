using System.Data.Common;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AnalyticsModel(BlabboDbContext db, ICurrentAccountAccessor accounts, IConfiguration config,
    KnowledgeOptions knowledge, Blabbo.Web.Widget.VisitorFeedback feedback, OwnerAlertOptions alerts, ITurnMetrics metrics, DiagnosticWriter diagnostics, TimeProvider clock, ILogger<AnalyticsModel> log) : PageModel
{
    public static readonly Dictionary<string,string> TrafficOptions = new()
    {
        ["visitor"]="Visitors", ["all"]="All traffic", ["preview"]="Preview", ["draft-test"]="Draft tests",
        ["published-test"]="Published tests", ["regression"]="Regression", ["continuation"]="Continuations", ["help"]="Blabbo Help"
    };
    public static readonly Dictionary<string,string> Modes = new()
    {
        ["all"]="All modes", ["widget"]="Widget", ["managed"]="Blabbo-managed", ["host"]="Host-managed", ["account"]="Account Help"
    };
    [BindProperty(SupportsGet=true)] public int Days { get; set; } = 7;
    [BindProperty(SupportsGet=true)] public string? Traffic { get; set; } = "visitor";
    [BindProperty(SupportsGet=true)] public string? Mode { get; set; } = "all";
    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public DateTime Now { get; } = clock.GetUtcNow().UtcDateTime;
    public DateOnly Today => DateOnly.FromDateTime(Now);
    public DateOnly Start => Today.AddDays(1-Days);
    public bool ShowFeedback => feedback.Pilot(Id);
    public bool ShowGaps { get; private set; }
    public bool ShowPerformance => ShowGaps && config.GetValue("Blabbo:Analytics:SourcePerformance", true);
    public bool ShowAlerts { get; private set; }
    public bool Collecting => metrics.Collect(Id);
    public bool Unavailable { get; private set; }
    public DateOnly? LatestDay { get; private set; }
    public bool HasGaps { get; private set; }
    public AnalyticsSummary Current { get; private set; } = new([]);
    public AnalyticsSummary Previous { get; private set; } = new([]);
    public AgentLimits Limits { get; private set; } = new();
    public UsageDaily? Usage { get; private set; }
    public List<AgentIncident> Incidents { get; private set; } = [];
    public DiagnosticSample Sample { get; } = new();
    public int TraceDays => Math.Min(Days, diagnostics.Days);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (!config.GetValue("Blabbo:Analytics:Enabled", true)) return NotFound();
        if (!ModelState.IsValid || Days is not (7 or 30 or 90) || Traffic == null || Mode == null ||
            !TrafficOptions.ContainsKey(Traffic) || !Modes.ContainsKey(Mode)) return BadRequest();
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        var owner = account.Id;
        var agent = await db.Agents.AsNoTracking().Where(a => a.AccountId == owner && a.Id == id &&
            a.DraftOfId == null && a.DeletedUtc == null).Select(a => new { a.Name, a.LimitsJson }).SingleOrDefaultAsync(ct);
        if (agent == null) return NotFound();
        Id = id;
        Name = agent.Name;
        ShowGaps = knowledge.Allows(owner);
        Limits = AgentLimits.FromJson(agent.LimitsJson);
        try
        {
            ShowAlerts = alerts.Dispatch && alerts.Agents.Contains(id) ||
                await db.Set<OwnerAlertPreference>().AnyAsync(p => p.AccountId == owner && p.AgentId == id,ct);
            Usage = await db.UsageDailies.AsNoTracking().SingleOrDefaultAsync(u =>
                u.AccountId == owner && u.AgentId == id && u.DateUtc == Today, ct);
            var expiry = Now.AddDays(-30);
            Incidents = await db.Set<AgentIncident>().AsNoTracking().Where(i => i.AccountId == owner &&
                i.AgentId == id && i.LastUtc >= expiry).OrderByDescending(i => i.FirstUtc).Take(8).ToListAsync(ct);
            await LoadMetrics(owner, ct);
            await LoadSample(owner, ct);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            log.LogWarning("Analytics read failed ({Kind})", ex.GetType().Name);
            Unavailable = true;
        }
        return Page();
    }

    private async Task LoadMetrics(Guid owner, CancellationToken ct)
    {
        var from = Days == 90 ? Start : Start.AddDays(-Days);
        var rows = await db.Database.SqlQuery<MetricBucket>($"""
            SELECT DateUtc AS [Day], Outcome, FirstBucket, TotalBucket, SUM(Requests) Requests,
                SUM(Accepted) Accepted, SUM(QuotaRejected) Rejections, SUM(Calls) Calls,
                SUM(Retries) Retries, SUM(InputTokens) Inputs, SUM(OutputTokens) Outputs
            FROM dbo.TurnMetricDaily
            WHERE AccountId={owner} AND RootId={Id} AND DateUtc BETWEEN {from} AND {Today}
              AND ({Traffic}='all' OR Traffic={Traffic}) AND ({Mode}='all' OR Surface={Mode})
            GROUP BY DateUtc, Outcome, FirstBucket, TotalBucket
            """).ToListAsync(ct);
        LatestDay = rows.Max(r => (DateOnly?)r.Day);
        Current = new(rows.Where(r => r.Day >= Start).ToList());
        Previous = new(rows.Where(r => r.Day < Start).ToList());

        // Compare per revision owner and day before filtering. Opposite gaps must not cancel across days.
        HasGaps = await db.Database.SqlQuery<int>($"""
            SELECT TOP(1) 1 AS [Value] FROM (
                SELECT AgentId, DateUtc, Accepted, QuotaRejected, InputTokens, OutputTokens
                FROM dbo.TurnMetricDaily WHERE AccountId={owner} AND RootId={Id} AND DateUtc BETWEEN {from} AND {Today}
                UNION ALL
                SELECT u.AgentId, u.DateUtc, -u.Turns, -u.RejectedRequests, -u.InputTokens, -u.OutputTokens
                FROM dbo.UsageDaily u JOIN dbo.Agent a ON a.Id=u.AgentId AND a.AccountId=u.AccountId
                WHERE u.AccountId={owner} AND (a.Id={Id} OR a.DraftOfId={Id}) AND u.DateUtc BETWEEN {from} AND {Today}
            ) d GROUP BY AgentId, DateUtc
            HAVING SUM(Accepted)<>0 OR SUM(QuotaRejected)<>0 OR SUM(InputTokens)<>0 OR SUM(OutputTokens)<>0
            """).AnyAsync(ct);
    }

    private async Task LoadSample(Guid owner, CancellationToken ct)
    {
        // Diagnostics lack a reliable traffic dimension. Never attribute this sample to a filtered cohort.
        var cutoff = Today.AddDays(1-TraceDays).ToDateTime(TimeOnly.MinValue);
        var rows = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == owner &&
            t.AgentId == Id && t.CreatedUtc >= cutoff && t.CreatedUtc <= Now &&
            (t.ConversationId == null || db.Conversations.Any(c => c.Id == t.ConversationId &&
                c.AccountId == owner && c.DeletedUtc == null && db.Agents.Any(a => a.Id == c.AgentId &&
                    a.AccountId == owner && (a.Id == Id || a.DraftOfId == Id)))))
            .OrderByDescending(t => t.CreatedUtc).Take(500)
            .Select(t => new { t.Id, t.ConversationId, t.Payload }).ToListAsync(ct);
        foreach (var row in rows) Sample.Add(row.Id, row.ConversationId, TraceReport.Read(row.Payload));
    }
}
