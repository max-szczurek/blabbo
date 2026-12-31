using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace Blabbo.Web.Widget;

public static class HostedIntegrationEndpoints
{
    public static void MapHostedIntegrations(this WebApplication app)
    {
        var group = app.MapGroup("/api/hosted-integrations/v1/{integrationId:guid}").AllowAnonymous();
        group.AddEndpointFilter(AuthorizeAsync);
        group.MapPost("/turns", HostedExecutionEndpoints.ExecuteAsync)
            .WithMetadata(new RequestSizeLimitAttribute(262_144))
            .AddEndpointFilter((invocation, next) => RequireMode(invocation, next, "Host"));
        group.MapPost("/attachment-turns", HostedAttachmentEndpoints.Run)
            .WithMetadata(new RequestSizeLimitAttribute(Blabbo.Core.Runtime.AttachmentPolicy.RequestBytes))
            .AddEndpointFilter((invocation, next) => RequireMode(invocation, next, "Host"));
        group.MapGet("/attachment-policy", (HttpContext ctx) =>
            Results.Ok((AgentLimits.FromJson(ctx.Hosted().Agent.LimitsJson).Attachments ?? new()).Narrow(null)));
        VisitorFeedback.Map(group);
        HostedChatEndpoints.MapManagedHistory(group);
    }

    internal static ValueTask<object?> RequireMode(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next, string mode) =>
        invocation.HttpContext.Hosted().Integration?.HistoryMode == mode
            ? next(invocation)
            : ValueTask.FromResult<object?>(Results.NotFound());

    private static async ValueTask<object?> AuthorizeAsync(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        context.Response.Headers.CacheControl = "no-store";
        var authorization = context.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(context.Request.RouteValues["integrationId"]?.ToString(), out var id) || id == Guid.Empty)
            return Results.Unauthorized();

        var integrations = context.RequestServices.GetRequiredService<HostedIntegrationService>();
        var access = await integrations.AuthenticateAsync(id, authorization[7..], context.RequestAborted);
        if (access is null) return Results.Unauthorized();
        if (!TryReadScope(context, out var user, out var workspace)) return Results.BadRequest();

        context.Items[typeof(HostedCaller)] = new HostedCaller(access.Agent, user, workspace, Integration: access.Integration, KeyId: access.KeyId);
        return await next(invocation);
    }

    internal static bool TryReadScope(HttpContext context, out Guid user, out Guid workspace)
    {
        var headers = context.Request.Headers;
        var hasUser = Guid.TryParse(ReadHeader(headers, "User"), out user) && user != Guid.Empty;
        var hasWorkspace = Guid.TryParse(ReadHeader(headers, "Workspace"), out workspace) && workspace != Guid.Empty;
        return hasUser && hasWorkspace;
    }

    // During the rename, accept either header. Ambiguous values must fail closed.
    private static string? ReadHeader(IHeaderDictionary headers, string name)
    {
        var current = headers["X-Blabbo-" + name];
        var former = headers["X-AgentDock-" + name];
        if (current.Count > 1 || former.Count > 1) return null;
        if (current.Count == 0) return former.ToString();
        return former.Count == 0 || string.Equals(current[0], former[0], StringComparison.Ordinal) ? current[0] : null;
    }

    internal static HostedCaller Hosted(this HttpContext context) => (HostedCaller)context.Items[typeof(HostedCaller)]!;

    internal static async Task<(HostedMcpTurn? Tools, IResult? Error)> ResolveToolsAsync(HttpContext context, CancellationToken ct,
        string[]? allowedMcpTools)
    {
        var caller = context.Hosted();
        var token = ReadHeader(context.Request.Headers, "Mcp-Token");
        if (token is null) return (null, Results.BadRequest(new { error = "Conflicting MCP token headers." }));
        if ((caller.Integration is null || caller.Integration.CredentialMode == "PerTurn") &&
            (token.Length is < 1 or > 4096 || token.Any(char.IsWhiteSpace) ||
                caller.Integration is null && token.Length < 32))
            return (null, Results.BadRequest(new { error = "Supply a valid per-turn MCP bearer token." }));

        (HostedMcpTurn?, IResult?) Narrow(HostedMcpTurn tools) =>
            tools.Narrow(allowedMcpTools) is { } narrowed
                ? (narrowed, null)
                : (null, Results.BadRequest(new { error = "Invalid turn MCP tool allowlist." }));

        if (caller.LegacyMcpUrl is { } legacyUrl)
            return Narrow(new HostedMcpTurn(legacyUrl, token, caller.Workspace));

        var integrations = context.RequestServices.GetRequiredService<HostedIntegrationService>();
        try
        {
            var tools = await integrations.ResolveToolsAsync(caller.Integration!, caller.Workspace, token, ct);
            return tools is null ? (null, Results.StatusCode(503)) : Narrow(tools);
        }
        catch (SecretUnprotectException) { return (null, Results.StatusCode(503)); }
    }
}
