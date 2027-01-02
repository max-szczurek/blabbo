using Blabbo.Web.Help;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Widget;

public sealed record SessionRequest(string? HostOrigin, string? SessionId = null, string? HelpView = null, string? Reference = null);
public sealed record ApprovalBody(bool Approve);
public sealed record TurnBody(string? Text, string? Model, Guid[]? AttachmentIds = null, bool StreamKnowledgeSections = false);

public static class WidgetEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string BuildCsp(IEnumerable<string> origins, bool preview)
    {
        var ancestors = "'self'" + (preview ? "" : string.Concat(origins.OrderBy(o => o, StringComparer.Ordinal).Select(o => " " + o)));
        return "default-src 'self'; script-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; " +
               $"base-uri 'none'; form-action 'none'; frame-ancestors {ancestors}";
    }

    public static void MapWidget(this WebApplication app)
    {
        app.MapGet("/api/widget/v1/help/view", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return ctx.Request.Headers["Sec-Fetch-Site"] == "same-origin" &&
                HelpSessions.Viewer(ctx) is string viewer && viewer == ctx.Request.Headers["X-Help-View"].ToString()
                ? Results.NoContent() : Results.StatusCode(403);
        }).AllowAnonymous();
        app.MapGet("/embed/{agentId:guid}", EmbedAsync).AllowAnonymous();
        app.MapGet("/widget/test/{agentId:guid}", TestPublishedAsync).AllowAnonymous();
        app.MapMethods("/api/widget/v1/agents/{agentId:guid}/config", ["GET", "OPTIONS"], ConfigAsync).AllowAnonymous();
        app.MapPost("/api/widget/v1/agents/{agentId:guid}/sessions", CreateSessionAsync).AllowAnonymous();

        var api = app.MapGroup("/api/widget/v1").RequireAuthorization(VisitorAuth.Policy);
        VisitorFeedback.Map(api);
        AccountHelp.Map(api);
        api.MapGet("/conversations", ListConversationsAsync);
        api.MapPost("/conversations", CreateConversationAsync);
        api.MapGet("/conversations/{id:guid}/messages", MessagesAsync);
        api.MapPost("/conversations/{id:guid}/turns", TurnAsync);
        ManagedAttachmentEndpoints.Map(api, "/conversations/{id:guid}");
        api.MapPost("/conversations/{id:guid}/cancel", CancelAsync);
        api.MapPost("/conversations/{id:guid}/approvals/{toolExecutionId:guid}", ApprovalAsync);
    }

    private static IResult ErrorJson(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);

    private static async Task<Agent?> LoadAgentAsync(BlabboDbContext db, Guid agentId, CancellationToken ct) =>
        await db.Agents.AsNoTracking().Include(a => a.Origins).FirstOrDefaultAsync(a => a.Id == agentId && a.DeletedUtc == null, ct);

    private static async Task<IResult> EmbedAsync(Guid agentId, bool? preview, bool? pageSession, HttpContext ctx, BlabboDbContext db, CancellationToken ct)
    {
        var agent = await LoadAgentAsync(db, agentId, ct);
        var isPreview = preview == true;
        if (agent == null || (agent.Status != "Enabled" && !isPreview)) return Results.NotFound();

        var headers = ctx.Response.Headers;
        headers["Content-Security-Policy"] = BuildCsp(agent.Origins.Select(o => o.Origin), isPreview);
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Cache-Control"] = "no-store";
        var html = $$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Chat</title><link rel="stylesheet" href="/widget/v1/embed.css"><link rel="stylesheet" href="/widget/v1/comparison.css"></head>
            <body><div id="app" data-agent-id="{{agentId}}" data-preview="{{(isPreview ? "1" : "0")}}" data-page-session="{{(pageSession == true && !isPreview ? "1" : "0")}}"></div>
            <script src="/widget/v1/vendor/marked.min.js"></script>
            <script src="/widget/v1/vendor/purify.min.js"></script>
            <script src="/widget/v1/comparison.js"></script>
            <script src="/widget/v1/embed.js"></script></body></html>
            """;
        return Results.Content(html, "text/html", Encoding.UTF8);
    }

    private static async Task<IResult> TestPublishedAsync(Guid agentId, HttpContext ctx, BlabboDbContext db,
        IConfiguration config, CancellationToken ct)
    {
        var agent = await LoadAgentAsync(db, agentId, ct);
        if (agent is not { Status: "Enabled", HasPublished: true, DraftOfId: null, IdentityMode: "Public" }
            || HostedChatEndpoints.IsHostedAgent(config, agentId)
            || !OriginNormalizer.TryNormalize($"{ctx.Request.Scheme}://{ctx.Request.Host}", out var origin, out _)
            || !agent.Origins.Any(allowed => allowed.Origin == origin)) return Results.NotFound();

        ctx.Response.Headers["Content-Security-Policy"] = BuildCsp([], preview: true);
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        return Results.Content($$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Test published chat</title></head>
            <body><script src="/widget/v1/blabbo.js" data-agent-id="{{agentId:D}}" data-mode="fullscreen" async></script></body></html>
            """, "text/html", Encoding.UTF8);
    }

    private static async Task<IResult> ConfigAsync(Guid agentId, HttpContext ctx, BlabboDbContext db, IVisitorSessionService sessions, CancellationToken ct)
    {
        ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
        ctx.Response.Headers["Access-Control-Allow-Headers"] = "authorization, content-type";
        if (HttpMethods.IsOptions(ctx.Request.Method)) return Results.NoContent();

        var agent = await LoadAgentAsync(db, agentId, ct);
        if (agent == null) return Results.NotFound();
        if (agent.Status != "Enabled" || agent.DraftOfId != null || !agent.HasPublished)
        {
            var bearer = ctx.Request.Headers.Authorization.ToString();
            var s = bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? await sessions.AuthenticateAsync(bearer[7..].Trim(), ct) : null;
            if (s == null || s.AgentId != agent.Id || s.AccountId != agent.AccountId || s.Mode != "Preview"
                || !await VisitorAuth.VerifyPreviewOwnerAsync(ctx, s, db)) return Results.NotFound();
        }

        var a = AppearanceSettings.FromJson(agent.AppearanceJson);
        var allowed = agent.AllowedModelFamilies.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(f => f.ToLowerInvariant()).ToArray();
        ctx.Response.Headers["Cache-Control"] = "no-store";
        return Results.Json(new
        {
            agentId = agent.Id, name = agent.Name, appearance = a,
            identityMode = agent.IdentityMode,
            modelSelector = agent.ShowModelSelector && !agent.LockModelFamily ? new { families = allowed, defaultFamily = agent.DefaultModelFamily.ToLowerInvariant() } : null,
            maxMessageChars = AgentLimits.FromJson(agent.LimitsJson).MaxMessageChars,
            attachmentPolicy = ctx.RequestServices.GetRequiredService<AttachmentBlobs>().Enabled
                ? (AgentLimits.FromJson(agent.LimitsJson).Attachments ?? new()).Narrow(null) : new AttachmentPolicy(),
        }, Json);
    }

    private static async Task<IResult> CreateSessionAsync(
        Guid agentId, SessionRequest body, HttpContext ctx, BlabboDbContext db,
        IVisitorSessionService sessions, SlidingWindowLimiter limiter, CancellationToken ct)
    {
        if (ctx.Request.Headers["Sec-Fetch-Site"].ToString() != "same-origin")
            return ErrorJson(403, "forbidden", "Sessions can only be created from the chat frame.");
        var selfOrigin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, selfOrigin, StringComparison.OrdinalIgnoreCase))
            return ErrorJson(403, "forbidden", "Sessions can only be created from the chat frame.");

        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        bool CanMint() => limiter.TryAcquire($"sess:{ip}", 10, TimeSpan.FromMinutes(1));
        var help = body?.HelpView == null ? null : ctx.RequestServices.GetRequiredService<HelpSessions>();
        var existing = help?.Resolve(ctx, body?.Reference);
        var resume = existing?.Agent == agentId && existing.Viewer == body?.HelpView;
        if (!resume && !CanMint())
            return ErrorJson(429, "rate_limited", "Too many sessions. Please try again shortly.");

        var agent = await LoadAgentAsync(db, agentId, ct);
        if (agent == null || agent.Status != "Enabled") return ErrorJson(404, "agent_unavailable", "This assistant is not available.");
        if (agent.IdentityMode != "Public" || HostedChatEndpoints.IsHostedAgent(ctx.RequestServices.GetRequiredService<IConfiguration>(), agentId)) return ErrorJson(403, "identity_required", "This assistant requires a signed-in visitor.");

        if (!OriginNormalizer.TryNormalize(body?.HostOrigin, out var host, out _)
            || !agent.Origins.Any(o => o.Origin == host))
            return ErrorJson(403, "origin_not_allowed", "This site is not allowed to embed the assistant.");

        Guid? externalSessionId = null;
        if (!string.IsNullOrWhiteSpace(body?.SessionId))
        {
            if (!Guid.TryParseExact(body.SessionId.Trim(), "D", out var sid) || sid == Guid.Empty)
                return ErrorJson(400, "invalid_session_id", "The session id must be a GUID.");
            if (!agent.AllowExternalSessionId)
                return ErrorJson(400, "session_id_not_allowed", "This assistant does not accept session ids.");
            externalSessionId = sid;
        }

        if (help != null && body?.HelpView is string viewer)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (externalSessionId != null || !selfOrigin.Equals(host, StringComparison.OrdinalIgnoreCase)
                || !help.Allowed(ctx, agentId, viewer))
                return ErrorJson(403, "stale_help", "Reload this page to open Help.");

            var key = body.Reference;
            var entry = resume ? existing : null;
            if (entry == null || await sessions.AuthenticateAsync(entry.Token, ct) == null)
            {
                if (resume && !CanMint())
                    return ErrorJson(429, "rate_limited", "Too many sessions. Please try again shortly.");
                var visitor = await sessions.CreateAsync(agent, "Public", host, ip, null, ct);
                entry = new HelpSessions.Entry(agentId, viewer, visitor.Token);
                key = help.Add(entry);
            }
            return Results.Json(new { reference = key, entry.ConversationId, accountHelp = ctx.User.Identity?.IsAuthenticated == true }, Json);
        }

        var issued = await sessions.CreateAsync(agent, "Public", host, ip, externalSessionId, ct);
        return Results.Json(new { token = issued.Token, expiresUtc = issued.Session.ExpiresUtc }, Json);
    }

    private static async Task<IResult> ListConversationsAsync(HttpContext ctx, IConversationService conversations, CancellationToken ct) =>
        Results.Json(await conversations.ListAsync(ctx.Session(), ct), Json);

    private static async Task<IResult> CreateConversationAsync(HttpContext ctx, IConversationService conversations, CancellationToken ct)
    {
        var c = await conversations.CreateAsync(ctx.Session(), ct);
        if (ctx.Items[typeof(HelpSessions.Entry)] is HelpSessions.Entry entry)
            entry.ConversationId = c.Id.ToString();
        return Results.Json(new { id = c.Id }, Json, statusCode: 201);
    }

    private static async Task<IResult> MessagesAsync(Guid id, HttpContext ctx, IConversationService conversations, Blabbo.Core.Mcp.IApprovalService approvals, CancellationToken ct)
    {
        var c = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        if (c == null) return Results.NotFound();
        var messages = await conversations.MessagesAsync(c, ct);
        var pendingApprovals = await approvals.PendingAsync(c, ct);
        var feedback = await ctx.RequestServices.GetRequiredService<VisitorFeedback>().RestoreAsync(ctx, id, ct);
        if (feedback.Count == 0) return Results.Json(new { messages, pendingApprovals }, Json);
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { messages, pendingApprovals, feedback }, Json);
    }

    private static async Task<IResult> CancelAsync(Guid id, HttpContext ctx, IConversationService conversations, ActiveTurnRegistry registry, CancellationToken ct)
    {
        var c = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        if (c == null) return Results.NotFound();
        return Results.Json(new { cancelled = registry.Cancel(c.Id) }, Json);
    }

    private static async Task<IResult> TurnAsync(
        Guid id, TurnBody body, HttpContext ctx, IConversationService conversations, IChatTurnService turns,
        BlabboDbContext db, CancellationToken ct)
    {
        var session = ctx.Session();
        var conversation = await conversations.GetOwnedAsync(session, id, ct);
        if (conversation == null) return Results.NotFound();
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == session.AgentId && a.AccountId == session.AccountId && a.DeletedUtc == null, ct);
        if (agent == null) return Results.NotFound();

        var ip = ctx.Connection.RemoteIpAddress?.ToString();
        var prepared = await turns.PrepareAsync(new TurnRequest(agent, session, conversation, body?.Text ?? "", body?.Model, ip, AttachmentIds: body?.AttachmentIds,
            PreviewOwnerUserId: ctx.PreviewOwner(), StreamKnowledgeSections: body?.StreamKnowledgeSections == true), ct);
        if (prepared.Rejection is { } rej) return ErrorJson(rej.Status, rej.Code, rej.Message);

        return await StreamAsync(prepared.Handle!, ctx, conversation.Id);
    }

    private static async Task<IResult> ApprovalAsync(
        Guid id, Guid toolExecutionId, ApprovalBody body, HttpContext ctx, IConversationService conversations, IChatTurnService turns,
        BlabboDbContext db, CancellationToken ct)
    {
        var session = ctx.Session();
        var conversation = await conversations.GetOwnedAsync(session, id, ct);
        if (conversation == null) return Results.NotFound();
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == session.AgentId && a.AccountId == session.AccountId && a.DeletedUtc == null, ct);
        if (agent == null) return Results.NotFound();

        var prepared = await turns.PrepareApprovalAsync(new TurnRequest(agent, session, conversation, "", null, ctx.Connection.RemoteIpAddress?.ToString()), toolExecutionId, body?.Approve ?? false, ct);
        if (prepared.Rejection is { } rej)
            return rej.Code == "already_decided" ? Results.Json(new { status = rej.Message, code = rej.Code }, Json) : ErrorJson(rej.Status, rej.Code, rej.Message);
        return await StreamAsync(prepared.Handle!, ctx, conversation.Id);
    }

    private static async Task<IResult> StreamAsync(TurnHandle handle, HttpContext ctx, Guid conversationId)
    {
        ctx.Response.Headers["X-Blabbo-Trace-Id"] = handle.TraceId.ToString();
        ctx.RequestAborted.Register(handle.Cancel);
        var res = ctx.Response;
        res.StatusCode = 200;
        res.Headers.ContentType = "text/event-stream";
        res.Headers.CacheControl = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no";
        await res.Body.FlushAsync(CancellationToken.None);

        var alive = true;
        async Task WriteAsync(string text)
        {
            if (!alive) return;
            try { await res.WriteAsync(text, CancellationToken.None); await res.Body.FlushAsync(CancellationToken.None); }
            catch { alive = false; handle.Cancel(); }
        }

        var reader = handle.Events;
        while (true)
        {
            using var tick = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                if (!await reader.WaitToReadAsync(tick.Token)) break;
            }
            catch (OperationCanceledException)
            {
                await WriteAsync(": ping\n\n");
                continue;
            }
            while (reader.TryRead(out var ev))
            {
                if (alive && ev.Name == "message.completed" && VisitorFeedback.Completed(ev.Data)
                    && ev.Data["messageId"] is JsonValue value && value.TryGetValue<Guid>(out var messageId)
                    && await ctx.RequestServices.GetRequiredService<VisitorFeedback>().OfferAsync(ctx, conversationId, messageId) is Guid id)
                    ev.Data["feedbackId"] = id;
                await WriteAsync($"event: {ev.Name}\ndata: {ev.Data.ToJsonString()}\n\n");
            }
        }
        await handle.Completion;
        return Results.Empty;
    }
}
