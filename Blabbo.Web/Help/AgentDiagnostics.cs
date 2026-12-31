using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Models;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// Only the server can state a finding or recommend a fix. Haiku may prioritize
// one section for the user's symptom, never supply prose, URLs or operations.
internal sealed class AgentDiagnostics
{
    internal Dictionary<string, string> Corrections { get; } = new();
    private readonly List<(string Area, string Advice)> findings = [];

    public static bool Requested(string text) => Regex.IsMatch(text.Trim(),
        @"^(?:(?:can|could|would) you |please )*(?:diagnos(?:e|is|tics?)|troubleshoot|health check|check (?:my |this |the )?(?:agent(?:'s)? )?(?:readiness|health|configuration|setup|for issues)|why (?:isn['’]t|aren['’]t|can['’]t|won['’]t|doesn['’]t|don['’]t|can not|cannot|.{0,100}\b(?:not|fail\w*|unavailable|disabled|blocked|missing|error\w*))|what(?:'s|’s| is) (?:wrong|broken|missing|blocking)|is (?:this|my|the) agent ready|recommend fixes)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public ClaudeRequest Focus(string model, string question) => new(model, 32,
        [new JsonObject { ["type"] = "text", ["text"] =
            "Choose the most relevant diagnostic section for this symptom. Reply only with one exact section name or All for a general check. Sections: "
            + string.Join(", ", findings.Select(f => f.Area).Distinct()) }],
        [new JsonObject { ["role"] = "user", ["content"] = question }]);

    public string Explain(string focus)
    {
        var sections = findings.GroupBy(f => f.Area).OrderByDescending(g => g.Key.Equals(focus.Trim(), StringComparison.OrdinalIgnoreCase));
        return "**Configuration check** · Read only\n\n" +
            string.Join("\n\n", sections.Select(g => $"**{g.Key}**\n" + string.Join("\n", g.Select(f => "- " + f.Advice)))) +
            "\n\nSaved settings only. I didn’t test external services or change your agent or plan.";
    }

    public static async Task<AgentDiagnostics> ReadAsync(BlabboDbContext db, Agent root, Agent? draft,
        KnowledgeAssignments assignments, bool knowledge, DateTime now, CancellationToken ct)
    {
        var report = new AgentDiagnostics();
        var fixes = report.Corrections;
        var working = draft ?? root;
        void Add(string area, string advice, string? fix = null)
        {
            report.findings.Add((area, advice));
            if (fix != null) fixes.TryAdd(fix, advice);
        }
        if (!root.HasPublished || draft != null) fixes["publish"] = "Review and publish the draft for visitors.";
        if (root.Status != "Enabled") fixes["enable"] = "Enable visitor access after publication.";
        var owner = root.AccountId;
        if (!root.HasPublished)
            Add("Availability", "Draft only. Test in private preview before publishing for visitors.");
        else if (draft != null)
            Add("Availability", "Unpublished changes. Visitors use the published version. Compare settings and preview before publishing.");
        if (root.Status != "Enabled")
            Add("Availability", "Disabled. Visitors cannot chat. Keep it disabled for private testing. Enable only when ready for visitors.");
        else if (root.HasPublished) Add("Availability", "Published and enabled.");

        var credential = await db.ProviderCredentials.Where(c => c.AccountId == owner && c.Provider == "Anthropic" && c.ReplacedUtc == null)
            .Select(c => new { c.Status, Models = db.ModelCatalogSnapshots.Where(s => s.ProviderCredentialId == c.Id)
                .Select(s => s.ModelsJson).FirstOrDefault() }).FirstOrDefaultAsync(ct);
        var status = credential?.Status;
        ModelInfoDto[]? models = null;
        if (credential?.Models is string json)
        {
            try { models = JsonSerializer.Deserialize<ModelInfoDto[]>(json, JsonSerializerOptions.Web); }
            catch (JsonException) { /* A corrupt snapshot is not evidence of missing models. */ }
        }
        if (status == "Valid" && models == null)
            Add("Model", "No readable saved model catalog. Refresh the catalog in Settings to check availability.", "credentials");
        if (status != "Valid")
            Add("Model", status == null ? "No Anthropic key saved. Add one in Settings, never in chat."
                : "The saved Anthropic key is invalid or unverified. Check it in Settings before testing.", "credentials");
        var today = DateOnly.FromDateTime(now);
        var used = await db.UsageDailies.Where(u => u.AgentId == root.Id && u.AccountId == owner && u.DateUtc == today)
            .Select(u => u.Turns).FirstOrDefaultAsync(ct);
        foreach (var agent in new[] { root, draft }.OfType<Agent>().DistinctBy(a => a.Id))
        {
            string? ForWorking(string kind) => agent == working ? kind : null;
            var label = agent.HasPublished ? "Published" : "Draft";
            if (!agent.Origins.Any(o => o.AccountId == owner))
                Add("Widget", $"{label}: no allowed sites. For embedding, add the exact site origin in the editor and publish. Hosted API use does not need an origin.", ForWorking("origins"));
            var input = AgentService.ToInput(agent);
            if (AgentService.Validate(input, out _, out _).Count != 0)
                Add("Settings", $"{label}: editor validation failed. Open the editor and resolve the highlighted settings.", ForWorking("settings"));
            if (!input.AllowedModelFamilies.Contains(input.DefaultModelFamily))
                Add("Model", $"{label}: choose a default model from the allowed families.", ForWorking("model"));
            if (models != null)
            {
                var pin = agent.PinnedModelId is string id ? ModelResolver.ResolvePinned(models, id) : null;
                if (agent.PinnedModelId != null && pin == null)
                    Add("Model", $"{label}: the saved catalog cannot resolve the pinned model. Refresh it in Settings and review the pin.", ForWorking("model"));
                if (pin == null && !ModelResolver.ResolveFamilies(models, now).ContainsKey(input.DefaultModelFamily))
                    Add("Model", $"{label}: the default family is unavailable in the saved catalog. Refresh it and choose an available model to avoid fallback.", ForWorking("model"));
            }
            var count = report.findings.Count;
            await report.CheckToolsAsync(db, agent, label, ct);
            if (agent == working && report.findings.Count > count) fixes["tools"] = report.findings[count].Advice;
            var limits = AgentLimits.FromJson(agent.LimitsJson);
            if (used >= limits.TurnsPerDay && agent == working) fixes["model"] = "Review the exhausted daily turn budget.";
            if (agent == root)
                Add("Limits", $"{label}: {used}/{limits.TurnsPerDay} daily turns used (UTC). " +
                    $"Host history is {(limits.HostedDailyMonitorOnly ? "monitor only" : "capped")}. " +
                    $"Blabbo-managed history is {(limits.ManagedDailyMonitorOnly ? "monitor only" : "capped")}. " +
                    "Hosted turns count toward the widget cap. Hourly limits apply per server instance. " +
                    (used >= limits.TurnsPerDay ? "Daily limit reached. Wait for midnight UTC or review the daily cap." :
                    $"Hourly caps are {limits.TurnsPerSessionPerHour} per session and {limits.TurnsPerIpPerHour} per IP. Hourly usage was not checked."));
            if (!knowledge) continue;
            var selection = await assignments.LoadAsync(agent, ct);
            var ids = selection.Libraries.ToArray();
            if (ids.Length == 0)
            {
                Add("Knowledge", $"{label}: no assigned libraries. For document answers, assign a library under Knowledge.", ForWorking("knowledge"));
                continue;
            }
            var libraries = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                .Where(l => l.AccountId == owner && ids.Contains(l.Id)).ToListAsync(ct);
            var eligible = libraries.Where(KnowledgeVisitorAccess.CanSearch)
                .SelectMany(l => l.Sources.Where(s => KnowledgeVisitorAccess.CanApprove(l, s))).ToList();
            var available = eligible.Count(s => selection.VisitorSources!.Contains(new(s.Id, s.ApprovalVersion)));
            if (libraries.Any(l => l.State != "Ready" || l.Sources.Count == 0 || l.Sources.Any(s => !KnowledgeVisitorAccess.CanApprove(l, s))))
                Add("Knowledge", $"{label}: indexing is incomplete. Check source status in Knowledge, retry failures and wait for Ready. Unchanged sources may still be available.", ForWorking("index"));
            if (selection.VisitorApprovalNeedsReview)
                Add("Knowledge", $"{label}: visitor approvals need review. Review changed versions before approving them again.", ForWorking("visitors"));
            if (available == 0)
                Add("Knowledge", $"{label}: no searchable visitor sources. " +
                    (eligible.Count == 0 ? "Check processing status first. " : "") +
                    "For visitor answers, approve only intended sources in the agent’s Knowledge tab and publish. Private preview is separate.", ForWorking("visitors"));
            else Add("Knowledge", $"{label}: {available} searchable source(s) approved for visitors. Draft changes require publication.");
        }

        var hosts = await db.HostedIntegrations.Where(h => h.AccountId == owner && h.AgentId == root.Id)
            .Select(h => new { h.Enabled, Key = db.HostedIntegrationKeys.Any(k => k.IntegrationId == h.Id && k.RevokedUtc == null) }).ToListAsync(ct);
        if (hosts.Count == 0)
            Add("Hosted API", "No hosted integration. If using a backend, create one in Hosted integrations and issue a key for the server. Skip this for widget-only use.", "hosted");
        else
        {
            if (hosts.Any(h => !h.Enabled)) Add("Hosted API", "A hosted integration is disabled. Check which integration your backend uses before enabling it.", "hosted");
            if (hosts.Any(h => h.Enabled && !h.Key)) Add("Hosted API", "An enabled integration has no active key. Issue one in Hosted integrations and store it on your server.", "hosted");
        }

        return report;
    }

    private async Task CheckToolsAsync(BlabboDbContext db, Agent working, string scope, CancellationToken ct)
    {
        var owner = working.AccountId;
        var connections = db.Connections.Where(c => c.AccountId == owner && c.DeletedUtc == null);
        var http = await (from link in db.AgentHttpTools
            where link.AgentId == working.Id && link.AccountId == owner && link.Enabled
            join tool in db.HttpTools.Where(t => t.AccountId == owner && t.DeletedUtc == null) on link.HttpToolId equals tool.Id into tools
            from tool in tools.DefaultIfEmpty()
            join c in connections on tool.ConnectionId equals c.Id into matches
            from c in matches.DefaultIfEmpty()
            select c.Status).ToListAsync(ct);
        var mcp = await (from link in db.AgentConnections
            where link.AgentId == working.Id && link.AccountId == owner && link.Enabled
            join c in connections on link.ConnectionId equals c.Id into matches
            from c in matches.DefaultIfEmpty()
            select new { c.Status, Selected = db.AgentMcpTools.Any(t => t.AccountId == owner && t.AgentConnectionId == link.Id) }).ToListAsync(ct);
        void Warn(string advice) => findings.Add(("Tools", $"{scope}: {advice}"));
        if (mcp.Any(m => !m.Selected)) Warn("An enabled MCP connection has no selected tools. Discover and select only the tools you need.");
        foreach (var (kind, states) in new[] { ("HTTP", http.ToArray()), ("MCP", mcp.Select(m => m.Status).ToArray()) })
        {
            if (states.Any(s => s == null || s == "Error")) Warn($"A connection for {kind} tools is missing or failed its last check. Review the binding and test in Connections.");
            if (states.Contains("Untested")) Warn($"A connection for {kind} tools is untested. Test it in Connections before relying on it.");
        }
    }
}
