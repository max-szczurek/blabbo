using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Web.Pages.Agents;

namespace Blabbo.Web.Help;

internal static partial class HelpPlans
{
    // Retain the query only in this private session. Never feed report text to a planner.
    internal sealed record Finding(Guid Id, Guid Owner, Guid Agent, PerformanceHelp.Topic Topic, string Query,
        PerformanceHelp.Report Report, string Stamp, DateTime Expires);

    internal static bool ImprovementsEnabled(HttpContext context)
    {
        var config = context.RequestServices.GetRequiredService<IConfiguration>();
        return config.GetValue("Blabbo:Help:Improvements", true) &&
            config.GetValue("Blabbo:Help:Analytics", true) && config.GetValue("Blabbo:Analytics:Enabled", true);
    }

    internal static async Task<string> StampAsync(BlabboDbContext db, Agent root, Agent? draft,
        KnowledgeOptions options, CancellationToken ct) =>
        Convert.ToHexString(root.ConcurrencyStamp) + await SavedSuites.FingerprintAsync(db, draft ?? root, options, ct);

    private static async Task<bool> CurrentAsync(HttpContext ctx, BlabboDbContext db, Agent root, Agent? draft,
        Finding finding, DateTime now, CancellationToken ct) =>
        ImprovementsEnabled(ctx) && finding.Owner == root.AccountId && finding.Agent == root.Id && finding.Expires > now &&
        finding.Stamp == await StampAsync(db, root, draft, ctx.RequestServices.GetRequiredService<KnowledgeOptions>(), ct) &&
        finding.Report == await ctx.RequestServices.GetRequiredService<PerformanceHelp>()
            .ReadAsync(root.AccountId, root.Id, finding.Topic, finding.Query, ct);

    private static Dictionary<string,string> Improvements(PerformanceHelp.Topic topic, bool knowledge)
    {
        var fixes = new Dictionary<string,string>();
        if (topic is PerformanceHelp.Topic.Capacity or PerformanceHelp.Topic.Cost or PerformanceHelp.Topic.Trends)
            fixes["model"] = topic == PerformanceHelp.Topic.Capacity
                ? "Check the rejected quota and budget before proposing a different limit."
                : "Review model choice and output limits against measured usage before changing the draft.";
        else
        {
            fixes["instructions"] = "Clarify when to cite evidence and when to ask a follow-up. Review the exact draft diff separately.";
            if (knowledge)
            {
                fixes["source"] = "Check coverage. Index a trusted page only if needed, then request assignment separately.";
                fixes["index"] = "Check readiness before testing. Visitor access stays unchanged.";
            }
        }
        if (knowledge)
        {
            fixes["sample"] = "Save a representative question and expected behavior without sending it to a provider.";
            fixes["compare"] = "Review the isolated test separately before spending provider credits.";
        }
        fixes["preview"] = "Verify the answer and citations privately before considering release.";
        return fixes;
    }
}
