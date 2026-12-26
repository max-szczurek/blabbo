using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.HttpTools;
using Blabbo.Core.Mcp;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static class ManagementBindings
{
    internal sealed record Grant(string ToolName, bool RequiresConfirmation, string SchemaHash);
    internal sealed record Link(Guid ConnectionId, string Alias, bool Enabled, Grant[] Tools);
    internal sealed record Selection(Guid[] Skills, Link[] Mcp, HttpToolAssignmentInput[] HttpTools);

    internal static async Task<Selection> LoadAsync(BlabboDbContext db, Guid owner, Guid revision, CancellationToken ct)
    {
        var skills = await db.AgentSkills.AsNoTracking().Where(x => x.AgentId == revision && x.AccountId == owner)
            .OrderBy(x => x.SortOrder).Select(x => x.SkillFileId).ToArrayAsync(ct);
        var http = await db.AgentHttpTools.AsNoTracking().Where(x => x.AgentId == revision && x.AccountId == owner)
            .OrderBy(x => x.HttpToolId).Select(x => new HttpToolAssignmentInput(x.HttpToolId, x.Enabled, x.RequiresConfirmation)).ToArrayAsync(ct);
        var links = await db.AgentConnections.AsNoTracking().Where(x => x.AgentId == revision && x.AccountId == owner).OrderBy(x => x.ConnectionId).ToArrayAsync(ct);
        var ids = links.Select(x => x.Id).ToArray();
        var grants = await db.AgentMcpTools.AsNoTracking().Where(x => x.AccountId == owner && ids.Contains(x.AgentConnectionId)).ToArrayAsync(ct);
        // Return the approved hashes, never silently accept a newly discovered schema on round-trip.
        var mcp = links.Select(l => new Link(l.ConnectionId, l.Alias, l.Enabled, grants.Where(g => g.AgentConnectionId == l.Id).OrderBy(g => g.ToolName, StringComparer.Ordinal)
            .Select(g => new Grant(g.ToolName, g.RequiresConfirmation, Convert.ToBase64String(g.ApprovedSchemaHash))).ToArray())).ToArray();
        return new Selection(skills, mcp, http);
    }

    internal static async Task<IResult> ReadAsync(Guid owner, Guid id, HttpContext ctx)
    {
        var ct = ctx.RequestAborted;
        var services = ctx.RequestServices;
        var db = services.GetRequiredService<BlabboDbContext>();
        var root = await services.GetRequiredService<IAgentService>().GetAsync(owner, id, ct);
        if (root == null) return Results.NotFound(new { error = "not_found" });
        var draft = await services.GetRequiredService<AgentDraftService>().FindAsync(owner, id, ct);
        ctx.Response.Headers.ETag = AgentDetail.VersionTag(draft ?? root, root);
        var effective = await LoadAsync(db, owner, (draft ?? root).Id, ct);
        return Results.Ok(new { effective, published = !root.HasPublished ? null : draft == null ? effective : await LoadAsync(db, owner, id, ct) });
    }

    internal static async Task<IReadOnlyList<string>> SaveAsync(IServiceProvider services, Guid owner, Guid id,
        byte[] stamp, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        var input = ManagementJson.Parse<Selection>(body.Span);
        if (input.Skills.Distinct().Count() != input.Skills.Length ||
            input.HttpTools.Any(x => x == null) || input.HttpTools.DistinctBy(x => x.HttpToolId).Count() != input.HttpTools.Length ||
            input.Mcp.Any(x => x == null || x.Tools.Any(t => t == null)) ||
            input.Mcp.DistinctBy(x => x.ConnectionId).Count() != input.Mcp.Length)
            throw new JsonException();

        return await SaveSelectionAsync(services, owner, id, stamp, input, ct);
    }

    internal static async Task<IReadOnlyList<string>> SaveSelectionAsync(IServiceProvider services, Guid owner,
        Guid id, byte[] stamp, Selection input, CancellationToken ct, string? only = null)
    {
        var drafts = services.GetRequiredService<AgentDraftService>();
        if (only == "skill")
            return await drafts.SaveAssignmentsAsync(owner, id, stamp, draft =>
                services.GetRequiredService<ISkillService>().SetForAgentAsync(owner, draft, input.Skills, ct), ct);
        if (only == "http")
            return await drafts.SaveAssignmentsAsync(owner, id, stamp, draft =>
                services.GetRequiredService<IHttpToolService>().SaveAssignmentsAsync(owner, draft, input.HttpTools, ct), ct);

        var db = services.GetRequiredService<BlabboDbContext>();
        var ids = input.Mcp.Select(x => x.ConnectionId).ToArray();
        var snapshots = await db.McpToolSnapshots.AsNoTracking()
            .Where(x => x.AccountId == owner && x.IsPresent && ids.Contains(x.ConnectionId))
            .Select(x => new { x.ConnectionId, x.ToolName, x.SchemaHash }).ToListAsync(ct);
        foreach (var link in input.Mcp)
            foreach (var grant in link.Tools)
                if (!snapshots.Any(x => x.ConnectionId == link.ConnectionId && x.ToolName == grant.ToolName &&
                    Convert.ToBase64String(x.SchemaHash) == grant.SchemaHash))
                    return ["Review the current MCP tool schema before assigning it."];

        var connections = input.Mcp.Select(l => new ConnectionAssignmentInput(l.ConnectionId, l.Alias, l.Enabled,
            l.Tools.Select(g => new ToolSelection(g.ToolName, g.RequiresConfirmation)).ToArray())).ToArray();
        if (only is "mcp" or "connection")
            return await drafts.SaveAssignmentsAsync(owner, id, stamp, draft =>
                services.GetRequiredService<IAgentToolService>().SaveAsync(owner, draft, connections, ct), ct);
        if (only != null) throw new ArgumentOutOfRangeException(nameof(only));
        return await drafts.SaveAssignmentsAsync(owner, id, stamp, async draft =>
        {
            var errors = await services.GetRequiredService<ISkillService>().SetForAgentAsync(owner, draft, input.Skills, ct);
            if (errors.Count != 0) return errors;
            errors = await services.GetRequiredService<IAgentToolService>().SaveAsync(owner, draft, connections, ct);
            if (errors.Count != 0) return errors;
            return await services.GetRequiredService<IHttpToolService>().SaveAssignmentsAsync(owner, draft, input.HttpTools, ct);
        }, ct);
    }
}
