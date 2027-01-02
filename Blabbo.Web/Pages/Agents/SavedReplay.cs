using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

public sealed record ReplayOutcome(ReplayResult? Result, List<KnowledgeReply> Answers, string? Error);

public sealed partial class SavedReplay(BlabboDbContext db, IDataProtectionProvider protection,
    IConversationService conversations, IVisitorSessionService sessions, IChatTurnService turns,
    KnowledgeRetrieval retrieval, IConfiguration config)
{
    private IDataProtector Protector(RegressionCase row, string part) =>
        protection.CreateProtector("Blabbo.Regression.v1", $"{row.AccountId}/{row.AgentId}/{row.Id}/{part}");

    public T? Read<T>(RegressionCase row, string? value) where T : class
    {
        if (value == null) return null;
        try { return JsonSerializer.Deserialize<T>(Protector(row, typeof(T).Name).Unprotect(value)); }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException) { return null; }
    }

    public string Protect<T>(RegressionCase row, T value) =>
        Protector(row, typeof(T).Name).Protect(JsonSerializer.Serialize(value));

    private static ReplayOutcome Error(string message) => new(null, [], message);

    public async Task<ReplayOutcome> RunAsync(ReplayDefinition test, Blabbo.Core.Data.Account account,
        Agent target, string origin, string? ip, CancellationToken ct, Func<int, Task>? checkpoint = null, string? reviewedModel = null)
    {
        var session = (await sessions.CreateAsync(target, "Preview", origin, ip, ct: ct)).Session;
        var chat = await conversations.CreateAsync(session, ct);
        var replay = new KnowledgeReplay(chat.Id) { ReviewedModel = reviewedModel };
        var reports = new List<TraceReport>();
        var answers = new List<KnowledgeReply>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(165));
        try
        {
            foreach (var step in test.Steps)
            {
                if (checkpoint != null) await checkpoint(reports.Count);
                var prepared = await turns.PrepareAsync(new(target, session, chat, step.Question, null, ip,
                    PreviewOwnerUserId: account.OwnerUserId, KnowledgeTest: true, Replay: replay), deadline.Token);
                if (prepared.Rejection is { } rejection) return Error(rejection.Message);
                var handle = prepared.Handle!;
                using var stop = deadline.Token.Register(handle.Cancel);
                await handle.Completion;
                deadline.Token.ThrowIfCancellationRequested();
                if (replay.Report == null || replay.Answer == null ||
                    replay.Report.Outcome is not ("grounded" or "no_evidence" or "uncited" or "clarify" or "output_limit"))
                    return Error($"Turn {reports.Count+1} stopped. {TracePanel.Explain(replay.Report?.Outcome ?? "interrupted").Title}. Check settings and retry.");
                reports.Add(replay.Report);
                answers.Add(replay.Answer);
            }


            if (!await retrieval.IsCurrentAsync(new(target, "", session, chat, account.OwnerUserId), replay.Reads, ct))
                return Error("The draft or its sources changed. Run again with the latest settings.");
            // Scope labels to this private comparison. Public replies keep their existing titles.
            var ids = answers.SelectMany(a => a.Sources).Select(s => s.KnowledgeSourceId).OfType<Guid>().Distinct().ToArray();
            if (ids.Length > 0)
            {
                var labels = await (from s in db.KnowledgeSources
                    join l in db.KnowledgeLibraries on s.LibraryId equals l.Id
                    where s.AccountId == account.Id && l.AccountId == account.Id && ids.Contains(s.Id)
                    select new { s.Id, l.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
                if (labels.Count != ids.Length) return Error("A cited source is no longer available.");
                answers = answers.Select(a => a with { Sources = a.Sources.Select(s =>
                    s.KnowledgeSourceId is Guid id ? s with { Title = $"{labels[id]} / {s.Title}" } : s).ToArray() }).ToList();
            }
            var last = answers[^1];
            var result = ReplayResult.Evaluate(test, reports.ToArray(), last.Text,
                last.Sources.Select(x => x.KnowledgeSourceId).OfType<Guid>().ToArray());
            return new(result, answers, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error("The replay timed out. Try a shorter sequence.");
        }
        finally
        {
            // No messages or traces were written. Remove only this run's empty session.
            await db.Conversations.Where(c => c.Id == chat.Id && c.AccountId == account.Id &&
                c.VisitorSessionId == session.Id && c.MessageCount == 0).ExecuteDeleteAsync(CancellationToken.None);
            await db.VisitorSessions.Where(s => s.Id == session.Id && s.AccountId == account.Id &&
                s.Mode == "Preview").ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}
