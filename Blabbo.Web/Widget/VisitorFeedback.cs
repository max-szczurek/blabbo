using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Widget;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FeedbackBody(string Rating, string? Comment = null);

public sealed class VisitorFeedback(IConfiguration config, IServiceScopeFactory scopes, IDataProtectionProvider protection,
    SlidingWindowLimiter limiter, TimeProvider clock, ILogger<VisitorFeedback> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
                var feedbackCutoff = Cutoff;
                while (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE TOP (500) r FROM dbo.FeedbackResponse r WHERE r.CreatedUtc <= {feedbackCutoff}
                      OR (r.ConversationId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Conversation c
                        WHERE c.Id=r.ConversationId AND c.AccountId=r.AccountId AND c.AgentId=r.AgentId AND c.DeletedUtc IS NULL))
                    """, ct) == 500) await Task.Delay(100, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Feedback cleanup failed ({Kind})", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private readonly HashSet<Guid> pilot = (config["Blabbo:Feedback:AgentIds"] ?? "").Split(',')
        .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();

    public bool Pilot(Guid id) => pilot.Contains(id) && config.GetValue("Blabbo:Analytics:Enabled", true);
    public bool Collect => config.GetValue("Blabbo:Feedback:Collect", true);
    public bool Render => config.GetValue("Blabbo:Feedback:RenderWidget", true);
    public const int Days = 30;
    public DateTime Cutoff => clock.GetUtcNow().UtcDateTime.AddDays(-Days);

    private sealed record Caller(Guid Account, Guid Agent, string Surface, byte[] Audience);

    private static Caller? Resolve(HttpContext ctx)
    {
        static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
        if (ctx.Items[typeof(HostedCaller)] is HostedCaller h && h.Integration is { } integration)
            return new(h.Agent.AccountId, h.Agent.Id, integration.HistoryMode == HostedIntegration.ManagedHistory ? "managed" : "host",
                Hash($"hosted/{integration.Id}/{integration.HistoryMode}/{h.Workspace}/{h.User}"));
        if (ctx.Items[typeof(HostedCaller)] == null && ctx.Items[VisitorAuth.ItemKey] is VisitorSession { Mode: "Public" } s)
            return new(s.AccountId, s.AgentId, "widget", Hash($"widget/{s.Id}"));
        return null;
    }

    internal static bool Completed(System.Text.Json.Nodes.JsonObject data) =>
        data["messageId"] != null && data["incomplete"]?.GetValue<bool>() != true &&
        data["stopReason"]?.GetValue<string>() is "end_turn" or "stop_sequence";

    public static void Map(RouteGroupBuilder group) =>
        group.MapPost("/feedback/{id:guid}", (Guid id, FeedbackBody body, HttpContext ctx, VisitorFeedback feedback,
            BlabboDbContext db, CancellationToken ct) => feedback.SaveAsync(db, ctx, id, body, ct))
            .WithMetadata(new RequestSizeLimitAttribute(4096));

    // The reference is issued only from a successful final event, never from client history or a trace header.
    internal async Task<Guid?> OfferAsync(HttpContext ctx, Guid? chat, Guid? messageId = null)
    {
        if (pilot.Count == 0 || !Collect || Resolve(ctx) is not { } caller || !Pilot(caller.Agent)
            || caller.Surface == "widget" && !Render) return null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
            var id = messageId ?? Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;
            var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.FeedbackResponse(Id,AccountId,AgentId,ConversationId,Surface,Audience,CreatedUtc)
                SELECT {id},a.AccountId,a.Id,{chat},{caller.Surface},{caller.Audience},{now}
                FROM dbo.Agent a JOIN dbo.FeedbackSetting s ON a.Id=s.AgentId AND a.AccountId=s.AccountId
                WHERE a.Id={caller.Agent} AND a.AccountId={caller.Account} AND a.Status='Enabled'
                    AND a.HasPublished=1 AND a.DeletedUtc IS NULL AND a.DraftOfId IS NULL AND s.Enabled=1
                """, deadline.Token);
            return count == 1 ? id : null;
        }
        catch (Exception ex)
        {
            log.LogWarning("Skipped feedback offer ({Kind})", ex.GetType().Name);
            return null;
        }
    }

    public sealed record Saved(Guid Id, short? Rating, bool HasComment);

    internal async Task<List<Saved>> RestoreAsync(HttpContext ctx, Guid chat, CancellationToken ct)
    {
        if (!Render || !Collect || !Pilot(ctx.Session().AgentId) || Resolve(ctx) is not { Surface: "widget" } caller)
            return [];
        var db = ctx.RequestServices.GetRequiredService<BlabboDbContext>();
        try
        {
            return await db.Database.SqlQuery<Saved>($"""
                SELECT r.Id,r.Rating,CAST(CASE WHEN m.ResponseId IS NULL THEN 0 ELSE 1 END AS bit) AS HasComment
                FROM dbo.FeedbackResponse r JOIN dbo.FeedbackSetting s ON r.AgentId=s.AgentId AND r.AccountId=s.AccountId
                JOIN dbo.Agent a ON a.Id=r.AgentId AND a.AccountId=r.AccountId
                LEFT JOIN dbo.FeedbackComment m ON m.ResponseId=r.Id
                WHERE r.AccountId={caller.Account} AND r.AgentId={caller.Agent} AND r.ConversationId={chat}
                  AND r.Audience={caller.Audience} AND r.Surface='widget' AND r.CreatedUtc>{Cutoff}
                  AND a.Status='Enabled' AND a.DeletedUtc IS NULL AND s.Enabled=1
                """).ToListAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Skipped feedback history ({Kind})", ex.GetType().Name);
            return [];
        }
    }

    private IDataProtector Protector(Guid id) => protection.CreateProtector("Blabbo.Feedback.v1", id.ToString());
    public string ReadComment(Guid id, string ciphertext)
    {
        try { return Protector(id).Unprotect(ciphertext); }
        catch (CryptographicException) { return "Comment unavailable"; }
    }

    private async Task<IResult> SaveAsync(BlabboDbContext db, HttpContext ctx, Guid id, FeedbackBody body, CancellationToken ct)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (Resolve(ctx) is not { } caller || !Pilot(caller.Agent)) return Results.NotFound();
        if (!limiter.TryAcquire("feedback:" + Convert.ToHexString(caller.Audience), 20, TimeSpan.FromMinutes(1)))
            return Results.StatusCode(429);
        var remove = body.Rating == "remove";
        if (body.Rating is not ("up" or "down" or "remove") || body.Comment?.Length > 500 ||
            remove && !string.IsNullOrWhiteSpace(body.Comment)) return Results.BadRequest();
        if (!remove && !Collect) return Results.NotFound();
        short? vote = remove ? null : body.Rating == "up" ? (short)1 : (short)-1;
        var cutoff = Cutoff;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE r SET Rating={vote} FROM dbo.FeedbackResponse r
            JOIN dbo.FeedbackSetting s ON s.AgentId=r.AgentId AND s.AccountId=r.AccountId
            JOIN dbo.Agent a ON a.Id=r.AgentId AND a.AccountId=r.AccountId
            WHERE r.Id={id} AND r.AccountId={caller.Account} AND r.AgentId={caller.Agent}
              AND r.Surface={caller.Surface} AND r.Audience={caller.Audience} AND r.CreatedUtc>{cutoff}
              AND a.Status='Enabled' AND a.DeletedUtc IS NULL AND (s.Enabled=1 OR {remove}=1)
              AND (r.ConversationId IS NULL OR EXISTS (SELECT 1 FROM dbo.Conversation c
                WHERE c.Id=r.ConversationId AND c.AccountId=r.AccountId AND c.AgentId=r.AgentId AND c.DeletedUtc IS NULL))
            """, ct);
        if (changed != 1) return Results.NotFound();
        if (remove || body.Comment != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.FeedbackComment WHERE ResponseId={id}", ct);
        if (body.Comment?.Trim() is { Length: > 0 } comment)
        {
            var encrypted = Protector(id).Protect(comment);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT dbo.FeedbackComment(ResponseId,ProtectedText) VALUES({id},{encrypted})", ct);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
