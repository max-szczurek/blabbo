using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;

namespace Blabbo.Web.Help;

internal static partial class HelpPlans
{
    // Choice IDs are recommendations, never commands. Recompute on selection
    // and again on approval so an old chat cannot assert a current problem.
    private static async Task<Dictionary<string,string>> CorrectionsAsync(BlabboDbContext db, Agent root,
        Agent? draft, KnowledgeAssignments assignments, bool knowledge, DateTime now, CancellationToken ct)
    {
        var report = await AgentDiagnostics.ReadAsync(db, root, draft, assignments, knowledge, now, ct);
        return report.Corrections;
    }

    private static readonly string[] Order = ["create", "credentials", "settings", "model", "instructions",
        "appearance", "source", "knowledge", "index", "tools", "hosted", "origins", "visitors", "sample", "compare", "preview", "publish", "enable", "install"];

    private static Snapshot CorrectivePlan(HelpWorkflow? old, string[] selected)
    {
        var repeat = selected.ToHashSet();
        repeat.Add("preview");
        if (repeat.Contains("visitors") || repeat.Contains("knowledge"))
        {
            repeat.Add("knowledge");
            repeat.Add("index");
        }
        if (repeat.Contains("enable")) repeat.Add("publish");
        if (repeat.Overlaps(["enable","publish"])) repeat.Add("install");
        var prior = old?.Steps.ToDictionary(s => s.Kind, s => s.State) ?? [];
        var kinds = Order.Where(k => repeat.Contains(k) || prior.ContainsKey(k)).ToArray();
        var states = kinds.Select(k => repeat.Contains(k) ? "pending" : prior[k]).ToArray();
        var goal = "Review fixes for " + string.Join(", ", Order.Where(selected.Contains).Select(k => k switch
        {
            "origins" => "widget sites", "hosted" => "hosted API", "visitors" => "visitor sources",
            "publish" => "publication", "enable" => "agent availability", "index" => "indexing",
            "model" => "model and limits", _ => k
        })) + ".";
        return new(goal, kinds, states);
    }
}
