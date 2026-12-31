using Blabbo.Web.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Widget;

/// <summary>Accepts authenticated backend-to-backend calls from a configured host.</summary>
internal sealed record HostedCaller(Agent Agent, Guid User, Guid Workspace, Uri? LegacyMcpUrl = null,
    HostedIntegration? Integration = null, Guid? KeyId = null)
{
    // Only attribute validation failures after host authentication. Never store the submitted body.
    public IResult InvalidTurn(HttpContext context, string surface, IResult result)
    {
        TurnSample.Start(context.RequestServices.GetService<ITurnMetrics>(), TimeProvider.System,
            Agent, surface, "visitor")?.Finish("invalid_request");
        return result;
    }

    public HostedKnowledgeAccess KnowledgeAccess(string historyMode) => new(User, Workspace, Integration?.Id, KeyId, historyMode, Integration?.UpdatedUtc);
}

public static class HostedChatEndpoints
{
    public static void MapHostedChat(this WebApplication app)
    {
        var group = app.MapGroup("/api/hosted-chat/v1/conversations").AllowAnonymous();
        group.AddEndpointFilter(LegacyModeAsync);
        group.AddEndpointFilter(AuthorizeHostAsync);
        group.AddEndpointFilter(LoadSessionAsync);
        MapConversationRoutes(group);
        group.MapGet("/export", ExportAsync);
    }

    internal static void MapManagedHistory(RouteGroupBuilder integration)
    {
        var group = integration.MapGroup("/conversations");
        group.AddEndpointFilter((invocation, next) => HostedIntegrationEndpoints.RequireMode(invocation, next, HostedIntegration.ManagedHistory));
        group.AddEndpointFilter(LoadSessionAsync);
        MapConversationRoutes(group);
        ManagedAttachmentEndpoints.Map(group, "/{id:guid}");
    }

    private static void MapConversationRoutes(RouteGroupBuilder group)
    {
        group.MapGet("", (HttpContext context, IConversationService conversations, CancellationToken ct) =>
            conversations.ListAsync(context.Session(), ct));
        group.MapPost("", async (HttpContext context, IConversationService conversations, CancellationToken ct) =>
        {
            var conversation = await conversations.CreateAsync(context.Session(), ct);
            return Results.Json(new { conversation.Id, messages = Array.Empty<MessageView>() }, statusCode: 201);
        });
        group.MapGet("/{id:guid}", async (Guid id, HttpContext context, IConversationService conversations, CancellationToken ct) =>
        {
            var conversation = await conversations.GetOwnedAsync(context.Session(), id, ct);
            return conversation is null ? Results.NotFound() :
                Results.Ok(new { conversation.Id, messages = await conversations.MessagesAsync(conversation, ct) });
        });
        group.MapPost("/{id:guid}/turns", TurnAsync)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(262_144));
    }

    private static ValueTask<object?> LegacyModeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var ctx = invocation.HttpContext;
        var mode = ctx.RequestServices.GetRequiredService<IConfiguration>().BlabboValue("Blabbo:HostedChat:HistoryMode");
        if (string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, "ReadOnly", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsGet(ctx.Request.Method))
            return ValueTask.FromResult<object?>(Results.NotFound());
        return next(invocation);
    }

    private static async Task<IResult> ExportAsync(int offset, HttpContext ctx, BlabboDbContext db, CancellationToken ct)
    {
        if (offset < 0) return Results.BadRequest();
        var session = ctx.Session();
        const int pageSize = 10;
        var rows = await db.Conversations.AsNoTracking()
            .Where(c => c.AgentId == session.AgentId && c.AccountId == session.AccountId &&
                c.ExternalUserId == session.ExternalUserId && c.ExternalSessionId == session.ExternalSessionId &&
                c.HostedIntegrationId == null &&
                c.DeletedUtc == null && c.MessageCount > 0)
            .OrderBy(c => c.Id).Skip(offset).Take(pageSize + 1)
            .Select(c => new ConversationView(c.Id, c.Title, c.UpdatedUtc)).ToListAsync(ct);
        return Results.Ok(new
        {
            conversations = rows.Take(pageSize),
            nextOffset = rows.Count > pageSize ? (int?)checked(offset + pageSize) : null
        });
    }

    internal static bool IsHostedAgent(IConfiguration config, Guid agentId) =>
        Guid.TryParse(config.BlabboValue("Blabbo:HostedChat:AgentId"), out var configured) && configured == agentId;

    internal static async ValueTask<object?> AuthorizeHostAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var services = context.RequestServices;
        var config = services.GetRequiredService<IConfiguration>();
        context.Response.Headers.CacheControl = "no-store";
        if (config.BlabboValue("Blabbo:HostedChat:HostKey") is not { Length: >= 32 } key ||
            !Guid.TryParse(config.BlabboValue("Blabbo:HostedChat:AgentId"), out var agentId) ||
            !Uri.TryCreate(config.BlabboValue("Blabbo:HostedChat:McpUrl"), UriKind.Absolute, out var mcpUrl) ||
            mcpUrl.Scheme != Uri.UriSchemeHttps || mcpUrl.UserInfo.Length > 0)
            return Results.NotFound();

        var authorization = context.Request.Headers.Authorization.ToString();
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + key));
        if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.UTF8.GetBytes(authorization))))
            return Results.Unauthorized();

        if (!HostedIntegrationEndpoints.TryReadScope(context, out var user, out var workspace))
            return Results.BadRequest();

        var db = services.GetRequiredService<BlabboDbContext>();
        var ct = context.RequestAborted;
        var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agentId && a.DeletedUtc == null && a.Status == "Enabled", ct);
        if (agent is null) return Results.StatusCode(503);

        context.Items[typeof(HostedCaller)] = new HostedCaller(agent, user, workspace, mcpUrl);
        return await next(invocation);
    }

    private static async ValueTask<object?> LoadSessionAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var services = context.RequestServices;
        var hosted = context.Hosted();
        var (agent, user, workspace, legacyUrl, integration, _) = hosted;
        var agentId = agent.Id;
        var integrationId = integration?.Id;
        var db = services.GetRequiredService<BlabboDbContext>();
        var ct = context.RequestAborted;
        var identity = integrationId is null ? $"inventory:{user:N}:{workspace:N}" : user.ToString("N");
        var scoped = db.VisitorSessions.AsNoTracking().Where(s => s.AgentId == agentId && s.Mode == "Signed" &&
            s.ExternalUserId == identity && s.ExternalSessionId == workspace && s.HostedIntegrationId == integrationId);
        var session = await scoped.SingleOrDefaultAsync(ct);
        if (session is null)
        {
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var candidate = new VisitorSession
            {
                AccountId = agent.AccountId, AgentId = agent.Id, Mode = "Signed",
                ExternalUserId = identity, ExternalSessionId = workspace,
                HostedIntegrationId = integrationId, HostOrigin = legacyUrl?.GetLeftPart(UriPartial.Authority) ?? "",
                TokenHash = RandomNumberGenerator.GetBytes(32), IpHash = VisitorSessionService.Hash(user.ToString()),
                CreatedUtc = now, LastSeenUtc = now, ExpiresUtc = now
            };
            db.VisitorSessions.Add(candidate);
            try
            {
                await db.SaveChangesAsync(ct);
                session = candidate;
            }
            catch (DbUpdateException)
            {
                // A simultaneous request may have created the stable history identity first.
                db.Entry(candidate).State = EntityState.Detached;
                session = await scoped.SingleOrDefaultAsync(ct);
                if (session is null) throw;
            }
        }

        context.Items[VisitorAuth.ItemKey] = session;
        return await next(invocation);
    }

    private sealed record HostedTurnBody(string? Text, JsonElement? PageContext, Guid[]? AttachmentIds = null,
        AttachmentOverride? AttachmentPolicy = null, string[]? AllowedMcpTools = null, bool IncludeUsage = false);

    private static async Task<IResult> TurnAsync(Guid id, HostedTurnBody body, HttpContext context,
        IConversationService conversations, IChatTurnService turns, CancellationToken ct)
    {
        var session = context.Session();
        var conversation = await conversations.GetOwnedAsync(session, id, ct);
        if (conversation is null) return Results.NotFound();

        var hosted = context.Hosted();
        if (hosted.Integration is null && body.AttachmentIds is { Length: > 0 })
            return hosted.InvalidTurn(context, "managed", Results.BadRequest());
        if (!HostedPageContext.TryRead(body.PageContext, hosted.Integration?.PageContextEnabled == true, out var pageContext))
            return hosted.InvalidTurn(context, "managed", Results.BadRequest(new { error = "Invalid page context." }));
        var (toolContext, error) = await HostedIntegrationEndpoints.ResolveToolsAsync(context, ct, body.AllowedMcpTools);
        if (error is not null) return hosted.InvalidTurn(context, "managed", error);
        var prepared = await turns.PrepareAsync(new TurnRequest(hosted.Agent, session, conversation, body.Text ?? "",
            null, session.ExternalUserId, toolContext, pageContext, body.AttachmentIds, body.AttachmentPolicy,
            HostedKnowledge: hosted.KnowledgeAccess(HostedIntegration.ManagedHistory),
            IncludeUsage: body.IncludeUsage && hosted.Integration != null), ct);
        if (prepared.Rejection is { } rejected)
            return Results.Json(new { error = rejected.Message }, statusCode: rejected.Status);

        var handle = prepared.Handle!;
        context.Response.Headers["X-Blabbo-Trace-Id"] = handle.TraceId.ToString();
        using var cancellation = ct.Register(handle.Cancel);
        if (hosted.Integration is not null)
        {
            try
            {
                return await HostedExecutionEndpoints.StreamAsync(context, async (emit, token) =>
                {
                    using var stop = token.Register(handle.Cancel);
                    var ended = false;
                    await foreach (var message in handle.Events.ReadAllAsync(token))
                    {
                        var item = message.Name switch
                        {
                            "usage" when body.IncludeUsage && message.HostedUsage != null =>
                                new ExecutionEvent("usage", Usage: message.HostedUsage),
                            "turn.started" => new ExecutionEvent("status", "Preparing the assistant…"),
                            "tool.started" => new ExecutionEvent("status", "Looking up information…"),
                            "text.delta" => new ExecutionEvent("delta",
                                (message.Data["plainText"] ?? message.Data["text"])?.GetValue<string>()),
                            "citation" when message.Data["kind"]?.GetValue<string>() is "knowledge" or "knowledge-file" => new ExecutionEvent("citation",
                                Citation: new CitationSource(message.Data["index"]!.GetValue<int>(), message.Data["url"]!.GetValue<string>(),
                                    message.Data["title"]!.GetValue<string>(), message.Data["citedText"]!.GetValue<string>(), message.Data["kind"]!.GetValue<string>())),
                            "error" => new ExecutionEvent("error", message.Data["message"]?.GetValue<string>()),
                            "message.completed" when message.Data["incomplete"]?.GetValue<bool>() != true => new ExecutionEvent("done"),
                            _ => null
                        };
                        if (item is null || ended) continue;
                        if (item.Type == "done" && VisitorFeedback.Completed(message.Data))
                            item = item with { FeedbackId = await context.RequestServices.GetRequiredService<VisitorFeedback>()
                                .OfferAsync(context, conversation.Id) };
                        await emit(item, token);
                        ended = item.Type is "done" or "error";
                    }
                    if (!ended) await emit(new("error", "The assistant’s reply was interrupted."), token);
                }, ct);
            }
            finally
            {
                handle.Cancel();
                await handle.Completion;
            }
        }

        var failed = false;
        await foreach (var message in handle.Events.ReadAllAsync(ct))
            failed |= message.Name == "error";
        await handle.Completion;
        if (failed) return Results.StatusCode(503);
        return Results.Ok(new { conversation.Id, messages = await conversations.MessagesAsync(conversation, ct) });
    }
}
