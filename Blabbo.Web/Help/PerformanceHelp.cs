using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Pages.Agents;
using Blabbo.Web.Services;
using Blabbo.Web.Widget;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// Only the signed-in picker supplies identity. Never infer an agent from user text.
public sealed class PerformanceHelp(BlabboDbContext db, OwnerPerformance performance,
    ITurnMetrics metrics, KnowledgeOptions knowledge, VisitorFeedback feedback, DiagnosticWriter diagnostics,
    IConfiguration config, TimeProvider clock)
{
    public sealed record Report(string Text, string? Path = null, bool Actionable = false);
    public enum Topic { Trends, Capacity, Cost, Gaps, Sources, Feedback }

    public static Topic? Intent(string question)
    {
        var q = question.Trim().ToLowerInvariant();
        if (Regex.IsMatch(q, @"^\s*(?:(?:could|can|would) you )?(?:please )?(set|change|add|increase|decrease|remove|assign|create|save|publish|enable|disable|delete|update|approve|run)\b"))
            return null;
        if (Regex.IsMatch(q, @"\b(feedback|ratings?|thumbs|helpfulness|helpful answers|helpful were|how helpful)\b")) return Topic.Feedback;
        if (Regex.IsMatch(q, @"\b(unanswered|knowledge gaps?|missed questions|couldn.t answer|can.t answer|could not answer|didn.t answer|not answered|no evidence|fallbacks?|failed to answer)\b")) return Topic.Gaps;
        if (Regex.IsMatch(q, @"\b(sources?|documents?|files?|libraries|library)\b") &&
            Regex.IsMatch(q, @"\b(cited|citations?|retrieved|selected|used most|performance|rarely|most|least)\b")) return Topic.Sources;
        if (Regex.IsMatch(q, @"\b(costs?|spend|spending|spent|pricing|price)\b")) return Topic.Cost;
        if (Regex.IsMatch(q, @"\b(capacity|blocked|rejections?|rejected|quota|rate limited|turns left|turns remaining|hit the limit)\b")) return Topic.Capacity;
        if (Regex.IsMatch(q, @"\b(analytics|trends?|latency|performance|traffic|usage|response times?|citation rate|how (is|has) (my|this) agent (doing|performing|performed)|how many (requests|turns|messages|questions|tokens))\b"))
            return Topic.Trends;
        return null;
    }

    public async Task<Report> ReadAsync(Guid owner, Guid id, Topic topic, string question, CancellationToken ct)
    {
        var unavailable = new Report("Performance reporting is unavailable for the selected agent.");
        if (!config.GetValue("Blabbo:Help:Analytics", true) || !config.GetValue("Blabbo:Analytics:Enabled", true))
            return unavailable;
        var agent = await db.Agents.AsNoTracking().Where(a => a.AccountId == owner && a.Id == id &&
            a.DraftOfId == null && a.DeletedUtc == null).Select(a => new { a.LimitsJson }).SingleOrDefaultAsync(ct);
        if (agent == null) return unavailable;

        var q = question.Trim().ToLowerInvariant();
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var days = Regex.IsMatch(q, @"\b90[ -]days?\b") ? 90 :
            Regex.IsMatch(q, @"\b(30[ -]days?|month)\b") ? 30 : 7;
        var traffic = q.Contains("regression") ? "regression" : q.Contains("preview") ? "preview" :
            q.Contains("draft test") ? "draft-test" : q.Contains("published test") ? "published-test" :
            q.Contains("all traffic") ? "all" : "visitor";
        var mode = q.Contains("host-managed") || q.Contains("host managed") ? "host" :
            q.Contains("blabbo-managed") || q.Contains("blabbo managed") ? "managed" :
            q.Contains("widget") ? "widget" : "all";
        string Dashboard() => $"/Agents/Analytics/{id}?Days={days}&Traffic={traffic}&Mode={mode}";
        var recording = diagnostics.Enabled ? "" : " Diagnostic recording is off.";
        if (topic == Topic.Feedback)
        {
            if (!feedback.Pilot(id)) return new("Visitor feedback is unavailable for this agent. No rating data was read.");
            var (enabled, counts) = await performance.FeedbackAsync(owner, id, feedback.Cutoff, ct);
            return new($"**Visitor feedback · last {VisitorFeedback.Days} days**\n\n" +
                $"{counts.Ratings} ratings on {counts.Responses} eligible replies ({FeedbackModel.Rate(counts.Ratings, counts.Responses)} participation). " +
                (counts.Ratings == 0 ? "No ratings to evaluate." :
                    $"{counts.Positive} helpful, {counts.Ratings-counts.Positive} unhelpful ({FeedbackModel.Rate(counts.Positive, counts.Ratings)} positive).") +
                (!enabled || !feedback.Collect ? " Collection is off." : "") +
                (!feedback.Render ? " Widget invitations are off." : ""), $"/Agents/Feedback/{id}", counts.Ratings > counts.Positive);
        }
        if ((topic is Topic.Gaps or Topic.Sources) && !knowledge.Allows(owner)) return unavailable;
        var window = $"latest 500 retained reports over {diagnostics.Days} days (UTC)";
        if (topic == Topic.Gaps)
        {
            bool tests = Regex.IsMatch(q, @"\b(tests?|previews?)\b");
            var gaps = await performance.GapsAsync(owner, id, tests, ct);
            var open = gaps.Pending.Where(p => p.Review == null).ToArray();
            var reasons = open.Select(p => p.Reason).GroupBy(x => x)
                .Select(g => $"{g.Key} · {g.Count()}").Concat(gaps.Host.Select(x => $"Host-managed · {x.Key} · {x.Value}"))
                .Concat(gaps.Problems.Select(x => $"Operational problem · {x.Key} · {x.Value}")).ToArray();
            return new($"**Knowledge gaps · {(tests ? "previews and tests" : "visitors")}**\n\n" +
                $"{gaps.Sample} matching diagnostics among the {window}. {gaps.Missing} missing references. {open.Length} open occurrence{(open.Length == 1 ? "" : "s")}, {gaps.Pending.Count - open.Length} reviewed or dismissed.{recording}\n\n" +
                (reasons.Length == 0 ? "No open gaps in this sample." : "- " + string.Join("\n- ", reasons)) +
                "\n\nOpen Knowledge gaps to review available questions. Host-managed history supplies counts only.",
                $"/Agents/Gaps/{id}?tests={(tests ? "true" : "false")}", open.Length > 0 || gaps.Host.Count > 0);
        }
        if (topic == Topic.Sources)
        {
            if (!config.GetValue("Blabbo:Analytics:SourcePerformance", true)) return unavailable;
            var filter = traffic switch { "preview" or "draft-test" => "preview", "published-test" => "published", _ => "visitors" };
            var (rows, sample, unknown) = await performance.SourcesAsync(owner, id, filter, ct);
            var least = q.Contains("least") || q.Contains("rarely");
            var sorted = least ? rows.OrderBy(x => x.Cited) : rows.OrderByDescending(x => x.Cited);
            var lines = sorted.ThenByDescending(x => x.Selected).Take(5)
                .Select(x => $"{Label(x.Name)} · {x.Cited} cited / {x.Selected} selected / {x.Retrieved} retrieved");
            var audience = filter switch { "preview" => "preview and draft tests", "published" => "published tests", _ => "visitors" };
            return new($"**Source performance · {audience}**\n\n{sample} matching searches among the {window}. " +
                $"{unknown} with incomplete attribution.{recording}\n\n" +
                (rows.Count == 0 ? "No observations for current sources." : $"{(least ? "Lowest" : "Top")} {Math.Min(5,rows.Count)} of {rows.Count} observed sources by cited turns\n\n- " + string.Join("\n- ", lines)),
                $"/Agents/SourcePerformance/{id}?traffic={filter}", rows.Count > 0);
        }
        if (topic == Topic.Cost)
        {
            var traceDays = Math.Min(days, diagnostics.Days);
            var sample = await performance.SampleAsync(owner, id, now, traceDays, ct);
            traffic = mode = "all";
            return new($"**Estimated model cost · all traffic · {traceDays} UTC days through {today:yyyy-MM-dd}**\n\n" +
                (sample.Priced == 0 ? "Estimate unavailable." : $"USD {sample.Cost:0.000000} estimated.") +
                $" Pricing covers {sample.Priced} of {sample.Count} recent diagnostic reports (up to 500). " +
                $"This sample cannot determine the total invoice or isolate one traffic type.{recording}", Dashboard(), sample.Priced > 0);
        }
        var (current, prior, latest, gapsFound) = await performance.MetricsAsync(owner, id, today, days, traffic, mode, ct);
        var linesOut = new List<string> {
            $"**{AnalyticsModel.TrafficOptions[traffic]} · {AnalyticsModel.Modes[mode]} · {today.AddDays(1-days):yyyy-MM-dd} to {today:yyyy-MM-dd} UTC**",
            current.Requests == 0 ? "No measured requests match these filters." : $"{current.Accepted} accepted turns across {current.Requests} requests."
        };
        if (topic == Topic.Capacity)
        {
            var blocked = current.Outcomes(true).ToArray();
            var used = (await performance.UsageAsync(owner, id, today, ct))?.Turns ?? 0;
            var limits = AgentLimits.FromJson(agent.LimitsJson);
            linesOut.Add(blocked.Length == 0 ? "No quota rejections recorded in this sample." :
                $"{blocked.Sum(b=>b.Count)} quota rejections\n\n- " + string.Join("\n- ", blocked.Select(b=>$"{Label(b.Name)} · {b.Count}")));
            linesOut.Add($"Today’s shared allowance · {used}/{limits.TurnsPerDay} turns, all traffic excluding separate drafts. " +
                "Resets at midnight UTC. Hourly limits also apply." +
                (limits.ManagedDailyMonitorOnly ? " Blabbo-managed daily limit is monitor only." : "") +
                (limits.HostedDailyMonitorOnly ? " Host-managed daily limit is monitor only." : ""));
        }
        else
        {
            if (current.Requests > 0)
                linesOut.Add("- " + string.Join("\n- ", current.Measures().Skip(1).Select(m => $"{m.Label} · {m.Value}")));
            linesOut.Add(days == 90 || prior.Requests == 0 ? "Previous period unavailable." :
                $"Previous {days} days · {prior.Accepted} accepted turns across {prior.Requests} requests.");
        }
        if (!metrics.Collect(id)) linesOut.Add("Collection is off. Only retained measurements are shown.");
        if (gapsFound) linesOut.Add("Partial coverage. Usage differs from measurements across all traffic.");
        linesOut.Add($"Today is incomplete. Last measured day in these periods · {latest?.ToString("yyyy-MM-dd") ?? "unavailable"}.");
        return new(string.Join("\n\n", linesOut), Dashboard(), topic == Topic.Capacity ? current.Outcomes(true).Any() : current.Requests > 0);
    }

    // Source labels are untrusted. Keep them single-line and inert in Markdown.
    private static string Label(string name) =>
        new(name.Take(100).Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' ? c : ' ').ToArray());
}
