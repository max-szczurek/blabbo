using System.Text.Json;
using Blabbo.Core.Mcp;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Blabbo.Web.Widget;

public static class HostedExecutionEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapHostedExecution(this WebApplication app) =>
        app.MapPost("/api/hosted-execution/v1/turns", ExecuteAsync)
            .WithMetadata(new RequestSizeLimitAttribute(262_144))
            .AllowAnonymous()
            .AddEndpointFilter(HostedChatEndpoints.AuthorizeHostAsync);

    public sealed record ExecuteBody(ExecutionMessage[] Messages, JsonElement? PageContext = null, bool ReadOnly = false,
        string[]? AllowedMcpTools = null, Guid? ThreadId = null, string? Continuation = null, bool IncludeUsage = false);

    internal static Task<IResult> ExecuteAsync(ExecuteBody body, HttpContext ctx, HostedExecutionService execution, CancellationToken ct) =>
        ExecuteTurn(body, ctx, execution, null, ct);

    internal static async Task<IResult> ExecuteTurn(ExecuteBody body, HttpContext ctx, HostedExecutionService execution,
        AttachmentContext? attachments, CancellationToken ct)
    {
        var hosted = ctx.Hosted();
        var messages = body.Messages;
        if (body.ThreadId == Guid.Empty || body.Continuation != null &&
            (body.ThreadId == null || body.Continuation.Length > 16384)) return hosted.InvalidTurn(ctx, "host", Results.BadRequest());
        if (messages is not { Length: > 0 and <= HostedExecutionService.MaxMessages } ||
            messages.Any(m => m is null || m.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(m.Text)
                || m.Text.Length > HostedExecutionService.MaxContextLength) ||
            messages.Sum(m => m.Text.Length) > HostedExecutionService.MaxContextLength ||
            messages[^1].Role != "user" ||
            messages[^1].Text.Length > AgentLimits.FromJson(hosted.Agent.LimitsJson).MaxMessageChars)
            return hosted.InvalidTurn(ctx, "host", Results.BadRequest());

        if (!HostedPageContext.TryRead(body.PageContext, hosted.Integration?.PageContextEnabled == true, out var pageContext))
            return hosted.InvalidTurn(ctx, "host", Results.BadRequest(new { error = "Invalid page context." }));

        var (tools, error) = await HostedIntegrationEndpoints.ResolveToolsAsync(ctx, ct, body.AllowedMcpTools);
        if (error is not null) return hosted.InvalidTurn(ctx, "host", error);
        var traceId = Guid.CreateVersion7();
        ctx.Response.Headers["X-Blabbo-Trace-Id"] = traceId.ToString();
        return await StreamAsync(ctx, (emit, cancellation) =>
            execution.RunAsync(hosted.Agent, hosted.User, hosted.Workspace, body.ReadOnly ? tools!.AsReadOnly() : tools!,
                messages, emit, cancellation, pageContext, attachments, hosted.KnowledgeAccess("Host"), body.ThreadId, body.Continuation,
                includeUsage: body.IncludeUsage && hosted.Integration is not null, traceId: traceId), ct);
    }

    internal static async Task<IResult> StreamAsync(HttpContext ctx,
        Func<Func<ExecutionEvent, CancellationToken, Task>, CancellationToken, Task> execute, CancellationToken ct)
    {
        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        ctx.Response.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        await ctx.Response.StartAsync(ct);

        using var stream = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var writing = new SemaphoreSlim(1);

        async Task WriteFrame(string frame, CancellationToken cancellation)
        {
            await writing.WaitAsync(cancellation);
            try
            {
                await ctx.Response.WriteAsync(frame, cancellation);
                await ctx.Response.Body.FlushAsync(cancellation);
            }
            finally { writing.Release(); }
        }

        async Task KeepAlive()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
            try
            {
                while (await timer.WaitForNextTickAsync(stream.Token))
                    await WriteFrame(": keepalive\n\n", stream.Token);
            }
            catch (OperationCanceledException) when (stream.IsCancellationRequested) { }
            catch (IOException)
            {
                await stream.CancelAsync();
            }
        }

        await WriteFrame(": connected\n\n", stream.Token);
        var keepAlive = KeepAlive();
        try
        {
            await execute(
                async (message, cancellation) =>
                {
                    if (message.Type == "done" && ctx.Hosted().Integration?.HistoryMode == "Host")
                        message = message with { FeedbackId = await ctx.RequestServices.GetRequiredService<VisitorFeedback>()
                            .OfferAsync(ctx, null) };
                    await WriteFrame($"data: {JsonSerializer.Serialize(message, Json)}\n\n", cancellation);
                },
                stream.Token);
        }
        finally
        {
            await stream.CancelAsync();
            await keepAlive;
        }
        return Results.Empty;
    }
}
