using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;
using Change = Blabbo.Web.Help.DraftProposal.Change;

namespace Blabbo.Web.Help;

// The selected agent comes from the owner-scoped route, never from tool input.
internal sealed record LifecycleProposal(string Action, string Stamp)
{
    internal static JsonObject Tool() => JsonNode.Parse("""
        {"name":"propose_lifecycle","description":"Review one explicit request for the selected agent. Publish promotes a saved draft without changing status. Enable or disable changes only the published agent's availability. Delete requires a disabled agent and exact name confirmation in the UI.",
        "input_schema":{"type":"object","additionalProperties":false,"required":["action"],
        "properties":{"action":{"type":"string","enum":["publish","enable","disable","delete"]}}}}
        """)!.AsObject();

    internal static async Task<DraftProposal?> PrepareAsync(Agent root, Agent working, JsonObject call, Guid help,
        BlabboDbContext db, KnowledgeAssignments assignments, DateTimeOffset now, CancellationToken ct)
    {
        if (call["input"] is not JsonObject { Count: 1 } args ||
            args["action"]?.GetValueKind() != JsonValueKind.String) return null;
        return await BuildAsync(root, working, args["action"]!.ToString(), help, db, assignments, now, ct);
    }

    private static async Task<DraftProposal?> BuildAsync(Agent root, Agent working, string action, Guid help,
        BlabboDbContext db, KnowledgeAssignments assignments, DateTimeOffset now, CancellationToken ct)
    {
        if (root.Id == help || root.Status is not ("Enabled" or "Disabled")) return null;
        bool draft = !root.HasPublished || working.Id != root.Id;
        bool enabled = root.Status == "Enabled";
        bool deleting = action == "delete";
        bool publish = action == "publish";
        var allowed = action switch
        {
            "publish" => draft && (root.HasPublished || !enabled),
            "enable" => root.HasPublished && !enabled,
            "disable" => root.HasPublished && enabled,
            "delete" => !enabled,
            _ => false
        };
        if (!allowed) return null;

        var owner = root.AccountId;
        var effective = publish ? working : root;
        var after = deleting ? "Deleted" : publish ? root.Status : action == "enable" ? "Enabled" : "Disabled";
        var changes = new List<Change>
        {
            new("Availability", root.Status, after),
            new("Published version", root.HasPublished ? root.Name : "None", deleting ? "None" : effective.Name),
            new("Private draft", draft ? working.Name : "None", deleting ? "None" : publish ? "Promoted to published" : draft ? "Kept private" : "None")
        };
        var hosts = await db.HostedIntegrations.AsNoTracking().Where(h => h.AccountId == owner && h.AgentId == root.Id)
            .OrderBy(h => h.Id).Select(h => new { h.Id, h.Name, h.Enabled, h.UpdatedUtc,
                Keys = db.HostedIntegrationKeys.Count(k => k.IntegrationId == h.Id && k.RevokedUtc == null) }).ToArrayAsync(ct);
        string Hosts(string status) => List(hosts.Select(h =>
            $"{h.Name} · {(h.Enabled && status == "Enabled" ? "enabled" : "unavailable")} · {h.Keys} active keys"));
        changes.Add(new("Hosted integrations", Hosts(root.Status), Hosts(after)));

        var before = root.HasPublished ? await ExposureAsync(root, db, assignments, ct) : null;
        var next = publish || (deleting && draft) ? await ExposureAsync(working, db, assignments, ct) : before!;
        if (deleting)
        {
            if (before != null)
                foreach (var (label, value) in before.Fields) changes.Add(new(label, value, "Removed from agent"));
            if (draft)
                foreach (var (label, value) in next.Fields) changes.Add(new("Draft · " + label, value, "Removed from agent"));
            var sessions = await db.VisitorSessions.CountAsync(s => s.AccountId == owner && s.RevokedUtc == null &&
                (s.AgentId == root.Id || db.Agents.Any(a => a.Id == s.AgentId && a.DraftOfId == root.Id)), ct);
            changes.Add(new("Unrevoked visitor and preview sessions", sessions.ToString(), "0"));
            changes.Add(new("History, shared resources, integrations and keys", "Retained", "Retained"));
        }
        else
        {
            foreach (var (label, value) in next.Fields)
                changes.Add(new(label, before?.Fields[label] ?? "None", value));
        }
        if (publish)
        {
            // This diff goes directly to the authenticated owner, never into model messages.
            changes.AddRange(DraftProposal.Compare(root.HasPublished ? AgentService.ToInput(root) : null,
                AgentService.ToInput(working), !root.HasPublished).Where(c => c.Field != "Allowed origins"));
        }
        var stamp = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { action, root.Id, workingId = working.Id, hosts, before, next, changes })));
        return new(owner, AgentDetail.VersionTag(working, root), default,
            new(Guid.NewGuid(), root.Id, root.Name, now.AddMinutes(10), changes.ToArray(), action),
            Lifecycle: new(action, stamp));
    }

    private static string List(IEnumerable<string> values) => string.Join("\n", values.DefaultIfEmpty("None"));

    private sealed record Exposure(Dictionary<string, string> Fields, object Revision);

    private static async Task<Exposure> ExposureAsync(Agent agent, BlabboDbContext db, KnowledgeAssignments assignments, CancellationToken ct)
    {
        var knowledge = await assignments.LoadAsync(agent, ct);
        var grants = knowledge.VisitorSources!.OrderBy(g => g.SourceId).ToArray();
        var ids = grants.Select(g => g.SourceId).ToArray();
        var sources = await (from s in db.KnowledgeSources join l in db.KnowledgeLibraries on s.LibraryId equals l.Id
            where s.AccountId == agent.AccountId && l.AccountId == agent.AccountId && ids.Contains(s.Id)
            orderby s.Id select new { l.Name, s.DocumentName, s.SeedUrl, s.ApprovalVersion }).ToArrayAsync(ct);
        var catalog = await BindingProposal.LoadAsync(db, agent, ct);
        var bindings = catalog.Current;
        var selected = catalog.Items.Where(i => bindings.Skills.Contains(i.Id) ||
            bindings.HttpTools.Any(t => t.HttpToolId == i.Id) || bindings.Mcp.Any(m => m.ConnectionId == i.Id &&
                (i.Kind == "connection" || m.Tools.Any(t => t.ToolName == i.Name)))).ToArray();
        string Name(Guid id) => selected.FirstOrDefault(i => i.Id == id)?.Name ?? "Unavailable";
        static string Confirmation(bool confirm) => confirm ? "confirmation required" : "automatic";
        var libraryIds = knowledge.Libraries.Order().ToArray();
        var libraries = await db.KnowledgeLibraries.Where(l => l.AccountId == agent.AccountId && libraryIds.Contains(l.Id))
            .OrderBy(l => l.Id).Select(l => l.Name).ToArrayAsync(ct);
        return new(new()
        {
            ["Widget origins"] = List(agent.Origins.Select(o => o.Origin).Order(StringComparer.Ordinal)),
            ["Assigned libraries"] = List(libraries),
            ["Knowledge required"] = knowledge.Required ? "Yes" : "No",
            ["Approved visitor sources"] = List(sources.Select(s => $"{s.Name} · {s.DocumentName ?? s.SeedUrl} · version {s.ApprovalVersion}")),
            ["Skills"] = List(bindings.Skills.Select(Name)),
            ["HTTP tools"] = List(bindings.HttpTools.Select(t => $"{Name(t.HttpToolId)} · {(t.Enabled ? Confirmation(t.RequiresConfirmation) : "disabled")}")),
            ["MCP tools"] = List(bindings.Mcp.SelectMany(m => m.Tools.Select(t =>
                $"{Name(m.ConnectionId)} · {m.Alias} · {t.ToolName} · {(m.Enabled ? Confirmation(t.RequiresConfirmation) : "disabled")}")))
        }, new { libraryIds, grants, knowledge.VisitorApprovalNeedsReview, bindings, selected });
    }

    internal async Task<IResult?> ApplyAsync(DraftProposal proposal, Agent root, Agent working, Guid help,
        BlabboDbContext db, AgentDraftService drafts, IServiceProvider services, TimeProvider clock, CancellationToken ct)
    {
        var fresh = await BuildAsync(root, working, Action, help, db, services.GetRequiredService<KnowledgeAssignments>(), clock.GetUtcNow(), ct);
        if (fresh?.Lifecycle?.Stamp != Stamp || proposal.Card.Expires <= clock.GetUtcNow()) return Results.StatusCode(412);
        if (Action == "delete")
        {
            if (!await services.GetRequiredService<IAgentService>().DeleteAsync(root.AccountId, root.Id, ct))
                return Results.StatusCode(412);
        }
        else if (Action == "publish")
        {
            var result = await drafts.PublishAsync(root.AccountId, root.Id, working.ConcurrencyStamp, ct);
            if (!result.Success) return result.Conflict ? Results.StatusCode(412) :
                Results.UnprocessableEntity(new { message = result.Errors.FirstOrDefault() ?? "Review the draft in the editor." });
        }
        else if (!await services.GetRequiredService<IAgentService>().SetEnabledAsync(root.AccountId, root.Id, Action == "enable", ct))
            return Results.StatusCode(412);
        return null;
    }
}
