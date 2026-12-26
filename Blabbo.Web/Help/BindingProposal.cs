using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using static Blabbo.Web.Services.ManagementBindings;

namespace Blabbo.Web.Help;

// Resolve names against this owner's catalog. The client and model never submit IDs,
// credentials, schemas, confirmation flags or the replacement assignment arrays.
internal sealed record BindingProposal(string Stamp, Selection Next, string Kind, string Action)
{
    internal static JsonObject Tool() => JsonNode.Parse("""
        {"name":"propose_binding","description":"Prepare one draft assignment or removal by exact catalog name. For mcp include connection and one discovered tool name. For connection removal use the connection name as name. New tools always require confirmation.",
         "input_schema":{"type":"object","additionalProperties":false,"required":["action","kind","name"],
         "properties":{"action":{"type":"string","enum":["assign","remove"]},"kind":{"type":"string","enum":["skill","http","mcp","connection"]},
         "name":{"type":"string"},"connection":{"type":"string"}}}}
        """)!.AsObject();

    internal sealed record Item(string Kind, string Name, Guid Id, int Version, string? Connection = null,
        DateTime? ConnectionVersion = null, string? Hash = null);

    internal sealed record Catalog(Item[] Items, Selection Current)
    {
        internal string Stamp() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
        internal object ForModel() => Items.Select(x => new { x.Kind, x.Name, x.Connection });
    }

    internal static async Task<Catalog> LoadAsync(BlabboDbContext db, Agent working, CancellationToken ct)
    {
        var owner = working.AccountId;
        var selection = await ManagementBindings.LoadAsync(db, owner, working.Id, ct);
        var items = await db.SkillFiles.AsNoTracking().Where(x => x.AccountId == owner && x.DeletedUtc == null)
            .OrderBy(x => x.Id).Select(x => new Item("skill", x.DisplayName, x.Id, x.Version, null, null, null)).ToListAsync(ct);
        var connections = db.Connections.AsNoTracking().Where(c => c.AccountId == owner && c.DeletedUtc == null);
        items.AddRange(await (from t in db.HttpTools.AsNoTracking()
            join c in connections on t.ConnectionId equals c.Id
            where t.AccountId == owner && t.DeletedUtc == null && c.Kind == "Http"
            orderby t.Id select new Item("http", t.Name, t.Id, t.Version, c.Name, c.UpdatedUtc, null)).ToListAsync(ct));
        var mcp = connections.Where(c => c.Kind == "Mcp");
        items.AddRange(await mcp.Where(c => db.AgentConnections.Any(a => a.AccountId == owner &&
            a.AgentId == working.Id && a.ConnectionId == c.Id)).OrderBy(c => c.Id)
            .Select(c => new Item("connection", c.Name, c.Id, 0, null, c.UpdatedUtc, null)).ToListAsync(ct));
        var tools = await (from t in db.McpToolSnapshots.AsNoTracking()
            join c in mcp on t.ConnectionId equals c.Id
            where t.AccountId == owner && t.IsPresent orderby t.Id
            select new { t.ToolName, c.Id, c.Name, c.UpdatedUtc, t.SchemaHash }).ToListAsync(ct);
        items.AddRange(tools.Select(x => new Item("mcp", x.ToolName, x.Id, 0, x.Name, x.UpdatedUtc, Convert.ToBase64String(x.SchemaHash))));
        return new(items.ToArray(), selection);
    }

    internal static DraftProposal? Create(Agent root, Agent working, Catalog catalog, JsonObject block, DateTimeOffset now)
    {
        if (block["input"] is not JsonObject args || args.Any(p => p.Key is not ("action" or "kind" or "name" or "connection")
            || p.Value?.GetValueKind() != JsonValueKind.String)) return null;
        var kind = args["kind"]?.ToString();
        var action = args["action"]?.ToString();
        var name = args["name"]?.ToString();
        var connection = args["connection"]?.ToString();
        if (action is not ("assign" or "remove") || string.IsNullOrWhiteSpace(name) ||
            (kind == "mcp") != (connection != null)) return null;
        var matches = catalog.Items.Where(x => x.Kind == kind && x.Name == name &&
            (kind != "mcp" || x.Connection == connection)).ToArray();
        if (matches.Length != 1) return null;
        var item = matches[0];
        var add = action == "assign";
        var current = catalog.Current;
        var label = name;
        var before = add ? "Unassigned" : "Assigned";
        var after = add ? "Enabled · confirmation required before each call" : "Unassigned";
        Selection next;
        switch (kind)
        {
            case "skill":
                if (current.Skills.Contains(item.Id) == add) return null;
                next = current with { Skills = add ? [..current.Skills, item.Id] : current.Skills.Where(id => id != item.Id).ToArray() };
                label = $"Skill · {name} (v{item.Version})";
                if (add) after = $"Append at position {next.Skills.Length} · included in model instructions";
                break;
            case "http":
                if (current.HttpTools.Any(t => t.HttpToolId == item.Id) == add) return null;
                next = current with { HttpTools = add ? [..current.HttpTools, new(item.Id, true, true)] :
                    current.HttpTools.Where(t => t.HttpToolId != item.Id).ToArray() };
                label = $"HTTP tool · {name} (v{item.Version}) via {item.Connection}";
                break;
            case "connection" when !add:
            case "mcp":
                var link = current.Mcp.SingleOrDefault(x => x.ConnectionId == item.Id);
                var others = current.Mcp.Where(x => x.ConnectionId != item.Id).ToArray();
                var tools = link?.Tools ?? [];
                if (kind == "connection")
                {
                    if (link == null) return null;
                    label = $"MCP connection · {name} ({link.Alias})";
                    before = tools.Length == 0 ? "Assigned" : "Assigned tools: " + string.Join(", ", tools.Select(t => t.ToolName));
                    next = current with { Mcp = others };
                    break;
                }
                if (tools.Any(t => t.ToolName == name) == add || add && link?.Enabled == false) return null;
                var alias = link?.Alias ?? McpAnnotations.SuggestAlias(connection!);
                if (others.Any(x => x.Alias == alias) || alias is "http" or "web" or "web_search") return null;
                label = $"MCP tool · {name} via {connection} ({alias})";
                if (link == null) after += " · attach connection";
                Grant[] updated = add ? [..tools, new(name, true, item.Hash!)] : tools.Where(t => t.ToolName != name).ToArray();
                if (updated.Length == 0) after = "Unassigned · detach empty connection";
                next = current with { Mcp = updated.Length == 0 ? others :
                    [..others, new(item.Id, alias, link?.Enabled ?? true, updated)] };
                break;
            default: return null;
        }
        return new(root.AccountId, AgentDetail.VersionTag(working, root), default,
            new(Guid.NewGuid(), root.Id, root.Name, now.AddMinutes(10), [new(label, before, after)], "binding"),
            Binding: new(catalog.Stamp(), next, kind, action));
    }
}
