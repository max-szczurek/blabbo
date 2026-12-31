using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static class ManagementWrites
{
    public static void MapAgentWrites(this RouteGroupBuilder api)
    {
        api.MapPost("/agents", (Delegate)((HttpContext ctx) => WriteAsync(ctx, "create", null)));
        api.MapPut("/agents/{id:guid}/bindings", (Guid id, HttpContext ctx) => WriteAsync(ctx, "bindings", id));
        api.MapPatch("/agents/{id:guid}/knowledge", (Guid id, HttpContext ctx) => WriteAsync(ctx, "approval", id));
        api.MapPut("/agents/{id:guid}/knowledge", (Guid id, HttpContext ctx) => WriteAsync(ctx, "knowledge", id));
        api.MapPatch("/agents/{id:guid}/draft", (Guid id, HttpContext ctx) => WriteAsync(ctx, "draft", id));
        api.MapDelete("/agents/{id:guid}", (Guid id, HttpContext ctx) => WriteAsync(ctx, "delete", id));
        foreach (var operation in new[] { "duplicate", "discard", "publish", "enable", "disable" })
            api.MapPost("/agents/{id:guid}/" + operation, (Guid id, HttpContext ctx) => WriteAsync(ctx, operation, id));
    }

    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);

    private static async Task<IResult> WriteAsync(HttpContext ctx, string op, Guid? id)
    {
        var request = ctx.Request;
        var ct = ctx.RequestAborted;
        var owner = Guid.Parse(ctx.User.FindFirstValue("management_account")!);
        var key = Guid.Parse(ctx.User.FindFirstValue("management_key")!);
        var actor = $"key:{key:N}";
        var match = request.Headers.IfMatch.ToString();
        if (id != null && match.Length == 0) return Error(428, "if_match_required");
        if (!Guid.TryParseExact(request.Headers["Idempotency-Key"].ToString(), "D", out var nonce) || nonce == Guid.Empty)
            return Error(400, "idempotency_key_required");
        if (op is ("knowledge" or "approval") && !ctx.RequestServices.GetRequiredService<KnowledgeOptions>().Allows(owner))
            return Error(404, "not_found");
        var settings = op is "create" or "draft" or "knowledge" or "approval" or "bindings";
        if (settings && !request.HasJsonContentType()) return Error(415, "json_required");
        const int max = 256 * 1024;
        if (request.ContentLength > max) return Error(413, "body_too_large");
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + count > max) return Error(413, "body_too_large");
            body.Write(buffer, 0, count);
        }
        if (!settings && body.Length != 0) return Error(400, "unexpected_body");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{op}\n{id}\n{match}\n"));
        hash.AppendData(body.GetBuffer(), 0, (int)body.Length);
        var digest = hash.GetHashAndReset();
        var db = ctx.RequestServices.GetRequiredService<BlabboDbContext>();
        var agents = ctx.RequestServices.GetRequiredService<IAgentService>();
        var drafts = ctx.RequestServices.GetRequiredService<AgentDraftService>();
        var reads = ctx.RequestServices.GetRequiredService<ManagementAgents>();

        // Serialize retries on the credential and editor changes on the root row.
        // A successful mutation and its receipt must both commit or both roll back.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.ManagementKey WITH (UPDLOCK) WHERE Id={key} AND AccountId={owner}", ct);
        var previous = await db.ManagementEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.AccountId == owner && e.ActorId == actor && e.RequestId == nonce, ct);
        if (previous != null)
        {
            if (!digest.SequenceEqual(previous.RequestHash!)) return Error(409, "idempotency_conflict");
            return Receipt(ctx, previous, true);
        }

        Agent? root = null;
        Agent? working = null;
        if (id is Guid target)
        {
            if (db.Database.IsSqlServer())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Agent WITH (UPDLOCK) WHERE Id={target} AND AccountId={owner}", ct);
            root = await agents.GetAsync(owner, target, ct);
            if (root == null) return Error(404, "not_found");
            working = await drafts.FindAsync(owner, target, ct) ?? root;
            var tag = AgentDetail.VersionTag(working, root);
            if (match != tag) return Error(412, "stale_revision");
        }

        var resource = id.GetValueOrDefault();
        AgentResult? result = null;
        switch (op)
        {
            case "create":
            case "draft":
                AgentInput input;
                try
                {
                    using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length),
                        new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
                    var current = working == null ? new AgentInput() : AgentService.ToInput(working);
                    input = AgentSettingsPatch.Apply(current, doc.RootElement);
                    if (input.Limits.ManagedDailyMonitorOnly && !current.Limits.ManagedDailyMonitorOnly &&
                        (working == null || doc.RootElement.EnumerateObject().Count() != 1 ||
                         doc.RootElement.GetProperty("limits").EnumerateObject().Count() != 1))
                        return Error(400, "review_managed_overage_separately");
                }
                catch (JsonException) { return Error(400, "invalid_settings"); }
                result = working == null ? await drafts.CreateAsync(owner, input, ct)
                    : await drafts.SaveAsync(owner, resource, input, ct);
                if (result.Success) resource = result.Agent!.Id;
                break;
            case "bindings":
                try
                {
                    var errors = await ManagementBindings.SaveAsync(ctx.RequestServices, owner, resource, working!.ConcurrencyStamp,
                        body.GetBuffer().AsMemory(0, (int)body.Length), ct);
                    if (errors.Count != 0)
                        return Results.Json(new { error = "invalid_bindings", details = errors }, statusCode: 422);
                }
                catch (JsonException) { return Error(400, "invalid_bindings"); }
                break;
            case "approval":
                try
                {
                    var change = ManagementJson.Parse<ManagementKnowledge.ApprovalChange>(
                        body.GetBuffer().AsSpan(0, (int)body.Length));
                    if (change.SourceId == Guid.Empty || change.SourceVersion < 0) return Error(400, "invalid_selection");
                    var assignments = ctx.RequestServices.GetRequiredService<KnowledgeAssignments>();
                    var current = await assignments.LoadAsync(working!, ct);
                    var errors = await assignments.SaveApprovalAsync(working!, resource, current,
                        new(change.SourceId, change.SourceVersion), change.Approved, ct);
                    if (errors.Count != 0)
                        return Results.Json(new { error = "invalid_approval", details = errors }, statusCode: 422);
                }
                catch (JsonException) { return Error(400, "invalid_selection"); }
                break;
            case "knowledge":
                try
                {
                    var selection = ManagementJson.Parse<ManagementKnowledge.Selection>(
                        body.GetBuffer().AsSpan(0, (int)body.Length));
                    if (selection.Libraries == null || selection.VisitorSources == null ||
                        selection.VisitorSources.Any(x => x == null || x.SourceId == Guid.Empty || x.SourceVersion < 0) ||
                        selection.VisitorSources.DistinctBy(x => x.SourceId).Count() != selection.VisitorSources.Length)
                        return Error(400, "invalid_selection");
                    var errors = await ctx.RequestServices.GetRequiredService<KnowledgeAssignments>()
                        .SaveAsync(owner, resource, working!.ConcurrencyStamp, selection.Libraries, selection.Required, ct,
                            selection.VisitorSources.Select(x => new KnowledgeSourceApproval(x.SourceId, x.SourceVersion)));
                    if (errors.Count != 0)
                        return Results.Json(new { error = "invalid_approval", details = errors }, statusCode: 422);
                }
                catch (JsonException) { return Error(400, "invalid_selection"); }
                break;
            case "publish":
                result = await drafts.PublishAsync(owner, resource, working!.ConcurrencyStamp, ct);
                break;
            case "discard":
                result = await drafts.DiscardAsync(owner, resource, working!.ConcurrencyStamp, ct);
                break;
            case "duplicate":
                var copy = await agents.DuplicateAsync(owner, resource, ct);
                if (copy == null) return Error(404, "not_found");
                resource = copy.Id;
                break;
            case "enable":
            case "disable":
                if (!await agents.SetEnabledAsync(owner, resource, op == "enable", ct))
                    return Error(409, "publish_first");
                break;
            case "delete":
                if (!await agents.DeleteAsync(owner, resource, ct)) return Error(404, "not_found");
                break;
            default: throw new InvalidOperationException();
        }
        if (result is { Success: false })
            return result.Conflict ? Error(412, "stale_revision")
                : Results.Json(new { error = "validation_failed", details = result.Errors }, statusCode: 422);

        var receipt = new ManagementEvent
        {
            ActorId = actor, AccountId = owner, RequestId = nonce, RequestHash = digest,
            ResourceId = resource, Operation = "agent." + op, CreatedUtc = DateTime.UtcNow,
            ResultTag = op == "delete" ? null : (await reads.GetAsync(owner, resource, ct))!.Tag
        };
        db.ManagementEvents.Add(receipt);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Receipt(ctx, receipt, false);
    }

    private static IResult Receipt(HttpContext ctx, ManagementEvent receipt, bool replay)
    {
        if (receipt.ResultTag != null) ctx.Response.Headers.ETag = receipt.ResultTag;
        if (replay) ctx.Response.Headers["Idempotency-Replayed"] = "true";
        if (receipt.Operation == "agent.delete") return Results.NoContent();
        var body = new { id = receipt.ResourceId };
        return receipt.Operation is "agent.create" or "agent.duplicate"
            ? Results.Created($"/api/v1/agents/{receipt.ResourceId}", body) : Results.Ok(body);
    }
}
