using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Blabbo.Web.Services.ManagementJson;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static class ManagementKnowledge
{
    internal sealed record Approval(Guid SourceId, int SourceVersion);
    internal sealed record ApprovalChange(Guid SourceId, int SourceVersion, bool Approved);
    internal sealed record Selection(Guid[] Libraries, bool Required, Approval[] VisitorSources);
    private sealed record Create(string Name, string? Url = null, int Depth = 0, bool CrawlHost = false, bool Permission = false);
    private sealed record Rename(string Name);
    private sealed record Visibility(bool VisitorEligible);
    private sealed record Search(Guid AgentId, string Query);
    private sealed record Source(string Kind, bool Permission, string? Title = null, string? Text = null,
        string? Url = null, int Depth = 0, bool CrawlHost = false);

    public static void MapKnowledge(this RouteGroupBuilder api)
    {
        void Route(string method, string path, string op) =>
            api.MapMethods(path, [method], (Delegate)((HttpContext ctx) => HandleAsync(ctx, op)));

        const string library = "/libraries/{libraryId:guid}";
        const string source = library + "/sources/{sourceId:guid}";
        Route("GET", "/agents/{agentId:guid}/knowledge", "selection");
        Route("GET", "/libraries", "list");
        Route("POST", "/libraries", "create");
        Route("GET", library, "get");
        Route("PATCH", library, "rename");
        Route("DELETE", library, "delete");
        Route("POST", library + "/sources", "add");
        Route("GET", source, "source");
        Route("PUT", source, "replace");
        Route("DELETE", source, "remove");
        Route("PUT", source + "/visibility", "visibility");
        Route("POST", library + "/sync", "sync");
        Route("POST", source + "/sync", "sync");
        Route("POST", library + "/progress", "progress");
        Route("POST", library + "/search", "search");
    }

    private static object View(KnowledgeLibrary library, KnowledgeSource s) => new
    {
        s.Id, kind = s.Kind == KnowledgeSource.Website ? "website" : s.IsPastedText ? "text" :
            s.PublicDocumentUrl != null ? "link" : "file",
        name = s.DocumentName, url = s.PublicDocumentUrl ?? (s.Kind == KnowledgeSource.Website ? s.SeedUrl : null),
        s.CrawlDepth, s.CrawlHost, s.DocumentState, s.VisitorEligible, s.ApprovalVersion,
        processing = KnowledgeStatus.Processing(library, s), canApprove = KnowledgeVisitorAccess.CanApprove(library, s),
        indexed = KnowledgeVisitorAccess.IsIndexed(s), s.SyncQueued, s.LastSuccessfulSyncUtc, s.SyncFailure
    };

    private static string Tag(KnowledgeLibrary l) => $"\"{Convert.ToBase64String(l.Version)}\"";
    private static object View(KnowledgeLibrary l) => new
    {
        l.Id, l.Name, l.State, processing = KnowledgeStatus.Library(l), l.Failure, l.LastSuccessfulSyncUtc, l.NextSyncCheckUtc,
        jobId = l.SyncRequestId, l.SyncSourceId, etag = Tag(l), sources = l.Sources.OrderBy(s => s.Id).Select(s => View(l, s))
    };

    private static object View(KnowledgeSelection s) => new
    {
        s.Libraries, s.Required, s.VisitorApprovalNeedsReview, s.VisitorSourcesNeedingReview,
        visitorSources = s.VisitorSources?.Select(a => new Approval(a.SourceId, a.SourceVersion))
    };

    private static IResult Error(int code, string error) => Results.Json(new { error }, statusCode: code);

    private static async Task<IResult> HandleAsync(HttpContext ctx, string op)
    {
        // Structured field date for the v1.5 deprecation (2026-12-27 UTC).
        if (op == "visibility") ctx.Response.Headers["Deprecation"] = "@1798329600";
        var owner = Guid.Parse(ctx.User.FindFirstValue("management_account")!);
        var services = ctx.RequestServices;
        if (!services.GetRequiredService<KnowledgeOptions>().Allows(owner)) return Error(404, "not_found");
        var ct = ctx.RequestAborted;
        var db = services.GetRequiredService<BlabboDbContext>();
        var libraries = services.GetRequiredService<KnowledgeLibraries>();
        Guid? RouteId(string name) => Guid.TryParse(ctx.Request.RouteValues[name]?.ToString(), out var id) ? id : null;
        var library = RouteId("libraryId");
        var source = RouteId("sourceId");
        try
        {
            if (RouteId("agentId") is Guid agentId)
            {
                var root = await services.GetRequiredService<IAgentService>().GetAsync(owner, agentId, ct);
                if (root == null) return Error(404, "not_found");
                var draft = await services.GetRequiredService<AgentDraftService>().FindAsync(owner, agentId, ct);
                var assignments = services.GetRequiredService<KnowledgeAssignments>();
                ctx.Response.Headers.ETag = AgentDetail.VersionTag(draft ?? root, root);
                var effective = await assignments.LoadAsync(draft ?? root, ct);
                var published = !root.HasPublished ? new KnowledgeSelection([], false)
                    : draft == null ? effective : await assignments.LoadAsync(root, ct);
                var ids = effective.Libraries.Union(published.Libraries).ToArray();
                var selected = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                    .Where(l => l.AccountId == owner && ids.Contains(l.Id)).ToListAsync(ct);
                return Results.Ok(new
                {
                    effective = View(effective),
                    published = root.HasPublished ? View(published) : null,
                    sources = selected.OrderBy(l => l.Id).SelectMany(l => l.Sources.OrderBy(s => s.Id).Select(s => new
                    {
                        libraryId = l.Id, library = l.Name, sourceId = s.Id, sourceVersion = s.ApprovalVersion,
                        name = s.DocumentName ?? s.SeedUrl,
                        status = KnowledgeStatus.Describe(l, s, effective, published, root.Status == "Enabled")
                    })),
                    hasDraft = draft != null || !root.HasPublished
                });
            }
            if (op == "list") return Results.Ok((await libraries.ListAsync(owner, ct)).Select(View));
            if (op is "get" or "source")
            {
                var record = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                    .SingleOrDefaultAsync(l => l.AccountId == owner && l.Id == library, ct) ?? throw new KeyNotFoundException();
                ctx.Response.Headers.ETag = Tag(record);
                return Results.Ok(source == null ? View(record) :
                    View(record, record.Sources.SingleOrDefault(s => s.Id == source) ?? throw new KeyNotFoundException()));
            }
            return await ChangeAsync(ctx, owner, library, source, op, libraries, db, ct);
        }
        catch (KeyNotFoundException) { return Error(404, "not_found"); }
        catch (JsonException) { return Error(400, "invalid_body"); }
        catch (InvalidDataException) { return Error(400, "invalid_upload"); }
        catch (KnowledgeInputException ex) { return Results.Json(new { error = "knowledge_validation", message = ex.Message }, statusCode: 422); }
        catch (DbUpdateConcurrencyException) { return Error(412, "stale_revision"); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return Error(409, "conflict"); }
    }

    private static async Task<IResult> ChangeAsync(HttpContext ctx, Guid owner, Guid? library, Guid? source,
        string op, KnowledgeLibraries libraries, BlabboDbContext db, CancellationToken ct)
    {
        var req = ctx.Request;
        var actor = $"key:{Guid.Parse(ctx.User.FindFirstValue("management_key")!):N}";
        var match = req.Headers.IfMatch.ToString();
        bool upload = op is "add" or "replace" && req.HasFormContentType;
        int max = upload ? 11 * 1024 * 1024 : 768 * 1024;
        if (req.ContentLength > max) return Error(413, "body_too_large");
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await req.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + count > max) return Error(413, "body_too_large");
            body.Write(buffer, 0, count);
        }
        var bytes = body.ToArray();
        if (op is "sync" or "progress" or "remove" or "delete")
        {
            if (bytes.Length != 0) return Error(400, "unexpected_body");
        }
        else if (!upload && !req.HasJsonContentType()) return Error(415, "json_required");
        if (op == "search")
        {
            var search = Parse<Search>(bytes);
            var hits = await libraries.SearchAsync(owner, library!.Value, search.AgentId, search.Query, ct);
            return Results.Ok(hits.Select(h => new { h.Text, h.SourceUrl, h.DocumentName, sourceId = h.SourceId ?? h.DocumentId }));
        }

        if (library != null && match.Length == 0) return Error(428, "if_match_required");
        if (!Guid.TryParseExact(req.Headers["Idempotency-Key"].ToString(), "D", out var nonce) || nonce == Guid.Empty)
            return Error(400, "idempotency_key_required");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"library.{op}\n{library}\n{source}\n{match}\n"));
        hash.AppendData(bytes);
        var digest = hash.GetHashAndReset();
        var existing = await db.ManagementEvents.AsNoTracking().SingleOrDefaultAsync(e =>
            e.AccountId == owner && e.ActorId == actor && e.RequestId == nonce, ct);
        if (existing != null)
        {
            if (!digest.SequenceEqual(existing.RequestHash!)) return Error(409, "idempotency_conflict");
            ctx.Response.Headers["Idempotency-Replayed"] = "true";
            return Accepted(existing.ResourceId, op);
        }

        var id = library ?? Guid.CreateVersion7();
        if (library.HasValue)
        {
            // Track this version so the service's first SaveChanges checks the same SQL rowversion.
            var current = await db.KnowledgeLibraries.Include(l => l.Sources)
                .SingleOrDefaultAsync(l => l.AccountId == owner && l.Id == id, ct) ?? throw new KeyNotFoundException();
            if (match != Tag(current)) return Error(412, "stale_revision");
            if (source.HasValue && !current.Sources.Any(s => s.Id == source)) throw new KeyNotFoundException();
        }
        // Persist acceptance atomically with the first durable state change, before cloud I/O.
        // A replay refers to the same operation even when indexing or cleanup is still pending.
        db.ManagementEvents.Add(new ManagementEvent
        {
            AccountId = owner, ActorId = actor, Operation = "library." + op, ResourceId = id,
            CreatedUtc = DateTime.UtcNow, RequestId = nonce, RequestHash = digest
        });
        switch (op)
        {
            case "create":
                var create = Parse<Create>(bytes);
                if (create.Url == null) await libraries.CreateDocumentLibraryAsync(owner, create.Name, ct, id);
                else await libraries.CreateAsync(owner, create.Name, create.Url, create.Depth, create.Permission, ct, create.CrawlHost, id);
                break;
            case "rename":
                await libraries.RenameAsync(owner, id, Parse<Rename>(bytes).Name, ct);
                break;
            case "add":
            case "replace":
                if (upload)
                {
                    body.Position = 0;
                    req.Body = body;
                    var form = await req.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = 10 * 1024 * 1024 }, ct);
                    if (form.Files.Count != 1 || form.Files["file"] is not { } file || form["permission"] != "true")
                        return Error(400, "invalid_upload");
                    await using var stream = file.OpenReadStream();
                    await libraries.UploadDocumentAsync(owner, id, source, file.FileName, stream, true, ct);
                    break;
                }
                var item = Parse<Source>(bytes);
                switch (item.Kind)
                {
                    case "website" when source == null:
                        await libraries.AddWebsiteAsync(owner, id, item.Url, item.Depth, item.Permission, ct, item.CrawlHost);
                        break;
                    case "text":
                        await libraries.SavePastedTextAsync(owner, id, source, item.Title, item.Text, item.Permission, ct);
                        break;
                    case "link" when source == null || item.Url == null:
                        await libraries.ImportPublicDocumentAsync(owner, id, source, item.Url, item.Permission, ct);
                        break;
                    default: return Error(400, "invalid_source");
                }
                break;
            case "visibility":
                await libraries.SetSourceVisibilityAsync(owner, id, source!.Value, Parse<Visibility>(bytes).VisitorEligible, ct);
                break;
            case "remove":
                await libraries.DeleteSourceAsync(owner, id, source!.Value, ct);
                break;
            case "sync":
            case "delete":
            case "progress":
                await libraries.AdvanceAsync(owner, id, op == "sync", op == "delete", ct, source);
                break;
            default: throw new InvalidOperationException();
        }
        await db.SaveChangesAsync(ct);
        return Accepted(id, op);
    }

    private static IResult Accepted(Guid id, string op)
    {
        var status = $"/api/v1/libraries/{id}";
        var receipt = new { id, status };
        return op == "create" ? Results.Created(status, receipt) : Results.Accepted(status, receipt);
    }
}
