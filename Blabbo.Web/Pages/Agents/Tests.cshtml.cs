using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TestsModel(BlabboDbContext db, ICurrentAccountAccessor accounts, IAgentService agents,
    AgentDraftService drafts, KnowledgeOptions options, DiagnosticWriter writer,
    IDataProtectionProvider protection, IConversationService conversations, IVisitorSessionService sessions,
    IChatTurnService turns, KnowledgeRetrieval retrieval) : PageModel
{
    public Agent Root { get; private set; } = null!;
    public Agent Target { get; private set; } = null!;
    private Blabbo.Core.Data.Account account = null!;
    public RegressionCase? Saved { get; private set; }
    public ReplayDefinition? Test { get; private set; }
    public ReplayResult? Result { get; private set; }
    public List<(Guid Id, string Name, ReplayResult? Last)> Cases { get; } = [];
    public Dictionary<Guid, string> Sources { get; private set; } = [];
    public Dictionary<Guid, MessageView> Originals { get; } = [];
    public List<KnowledgeReply> Replies { get; } = [];
    public string? Problem { get; private set; }
    public int Available { get; private set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string Expect { get; set; } = "cited";
    [BindProperty] public string? Phrase { get; set; }
    [BindProperty] public Guid[] Required { get; set; } = [];

    private IDataProtector Protector(RegressionCase row, string part) =>
        protection.CreateProtector("Blabbo.Regression.v1", $"{row.AccountId}/{row.AgentId}/{row.Id}/{part}");

    private T? Read<T>(RegressionCase row, string? value) where T : class
    {
        if (value == null) return null;
        try { return JsonSerializer.Deserialize<T>(Protector(row, typeof(T).Name).Unprotect(value)); }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException) { return null; }
    }

    private string Protect<T>(RegressionCase row, T value) =>
        Protector(row, typeof(T).Name).Protect(JsonSerializer.Serialize(value));

    private IQueryable<RegressionCase> Owned => db.RegressionCases.AsNoTracking()
        .Where(t => t.AccountId == account.Id && t.AgentId == Root.Id);

    private async Task<bool> AuthorizeAsync(Guid id, CancellationToken ct)
    {
        if (await accounts.GetAsync(ct) is not { } owner ||
            await agents.GetAsync(owner.Id, id, ct) is not { } root) return false;
        account = owner;
        Root = root;
        return true;
    }

    private async Task<bool> LoadAsync(Guid id, Guid? testId, Guid? chat, Guid? through, int count, CancellationToken ct)
    {
        if (!await AuthorizeAsync(id, ct)) return false;
        if (testId is Guid key)
        {
            Saved = await Owned.SingleOrDefaultAsync(x => x.Id == key, ct);
            if (Saved == null) return false;
            Test = Read<ReplayDefinition>(Saved, Saved.ProtectedDefinition);
            if (Test == null) return false;
            Result = Read<ReplayResult>(Saved, Saved.ProtectedResult);
            chat = Test.Conversation;
        }
        if (chat == null)
        {
            foreach (var row in await Owned.OrderByDescending(x => x.CreatedUtc).ToListAsync(ct))
                Cases.Add((row.Id, Read<ReplayDefinition>(row, row.ProtectedDefinition)?.Name ?? "Unreadable test",
                    Read<ReplayResult>(row, row.ProtectedResult)));
            return true;
        }
        if (!writer.Enabled || !options.Allows(account.Id)) return false;
        Target = await drafts.FindAsync(account.Id, id, ct) ?? Root;
        var sourceRows = await (from s in db.KnowledgeSources.AsNoTracking()
            join l in db.KnowledgeLibraries on s.LibraryId equals l.Id
            where s.AccountId == account.Id && l.AccountId == account.Id &&
                db.AgentKnowledgeLibraries.Any(x => x.AccountId == account.Id && x.AgentId == Target.Id && x.LibraryId == l.Id)
            select new { s.Id, l.Name, s.DocumentName, s.SeedUrl }).ToListAsync(ct);
        Sources = sourceRows.ToDictionary(s => s.Id, s => s.Name + " / " + (s.DocumentName ??
            (Uri.TryCreate(s.SeedUrl, UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath : "Website")));
        return await LoadOriginalAsync(chat.Value, through, count, ct);
    }

    private async Task<bool> LoadOriginalAsync(Guid chat, Guid? through, int count, CancellationToken ct)
    {
        Originals.Clear();
        var c = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == chat &&
            x.AccountId == account.Id && x.DeletedUtc == null && (x.AgentId == Root.Id ||
                db.Agents.Any(a => a.Id == x.AgentId && a.DraftOfId == Root.Id && a.AccountId == account.Id)), ct);
        if (c == null) return Test != null;
        var visible = (await conversations.MessagesAsync(c, ct)).ToDictionary(x => x.Id);
        var rows = await db.ConversationMessages.AsNoTracking().Where(m => m.AccountId == account.Id &&
            m.ConversationId == chat).OrderBy(m => m.Sequence).Select(m => new { m.Id, m.Role, m.TurnId }).ToListAsync(ct);
        foreach (var row in rows.Where(x => x.Role == "assistant"))
            if (visible.TryGetValue(row.Id, out var answer)) Originals[row.TurnId] = answer;
        if (Test != null) return true;
        var questions = rows.Where(x => x.Role == "user" && visible.ContainsKey(x.Id)).DistinctBy(x => x.TurnId).ToList();
        var end = questions.FindIndex(q => q.TurnId == through);
        Available = Math.Min(5, end + 1);
        if (Available == 0 || count < 1 || count > 5) return false;
        var selected = questions.Take(end + 1).TakeLast(count).ToArray();
        var cutoff = DateTime.UtcNow.AddDays(-writer.Days);
        var reports = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == account.Id &&
            t.AgentId == Root.Id && t.ConversationId == chat && t.CreatedUtc >= cutoff).OrderBy(t => t.CreatedUtc).ToListAsync(ct);
        var steps = selected.Select(q => new ReplayStep(q.TurnId, visible[q.Id].Text,
            reports.LastOrDefault(t => t.TurnId == q.TurnId) is { } row && TraceReport.Read(row.Payload) is { } d
                ? ReplayMetrics.From(d) : null)).ToArray();
        Test = new("", chat, steps, "cited", null, []);
        return true;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? testId, Guid? chat, Guid? through,
        CancellationToken ct, int count = 5) =>
        await LoadAsync(id, testId, chat, through, count, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, Guid testId, CancellationToken ct)
    {
        if (!await AuthorizeAsync(id, ct) || await Owned.Where(t => t.Id == testId).ExecuteDeleteAsync(ct) != 1)
            return NotFound();
        return RedirectToPage(new { id });
    }

    private IActionResult Error(string reason) { Problem = reason; return Page(); }

    public async Task<IActionResult> OnPostAsync(Guid id, Guid? testId, Guid? chat, Guid? through,
        int count, string action, CancellationToken ct)
    {
        if (!ModelState.IsValid || action is not ("save" or "run") || (testId == null && chat == null))
            return BadRequest();
        if (!await LoadAsync(id, testId, chat, through, count, ct) || Test == null) return NotFound();
        if (Saved == null)
        {
            if (Test.Steps.Length != count || Test.Steps.Any(s => s.Question.Length is 0 or > 4000))
                return Error("Select up to five questions, each with 1–4,000 characters.");
            if (Name?.Length > 100 || Phrase?.Length > 200 || Required.Length > 10 ||
                Required.Any(x => !Sources.ContainsKey(x)) || Expect is not ("cited" or "abstain"))
                return Error("Review the name, expected answer and required sources. Choose at most ten sources.");
            if (Expect == "abstain" && (Required.Length != 0 || !string.IsNullOrWhiteSpace(Phrase)))
                return Error("For a fallback, clear the required phrase and sources.");
            Test = Test with { Name = Name?.Trim() ?? "", Expect = Expect, Phrase = Phrase?.Trim(), Required = Required.Distinct().ToArray() };
            if (action == "save")
            {
                if (Test.Name.Length == 0) return Error("Name the test before saving it.");
                if (await Owned.CountAsync(ct) >= 100) return Error("Delete a saved test before adding another. Each agent can keep 100 tests.");
                var row = new RegressionCase { AgentId = id, AccountId = account.Id };
                row.ProtectedDefinition = Protect(row, Test);
                db.RegressionCases.Add(row);
                await db.SaveChangesAsync(ct);
                return RedirectToPage(new { id, testId = row.Id });
            }
        }
        if (action != "run") return BadRequest();
        if (Test.Steps.Length > 1 && !options.ConversationMemory)
            return Error("Multi-turn replay requires conversation memory.");
        if (Sources.Count == 0) return Error("Assign a knowledge source before running this test.");
        if (Test.Required.Any(x => !Sources.ContainsKey(x)))
            return Error("A required source is no longer assigned. Review Knowledge before running.");
        return await RunAsync(ct);
    }

    private async Task<IActionResult> RunAsync(CancellationToken ct)
    {
        var test = Test!;
        Result = null;
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var session = (await sessions.CreateAsync(Target, "Preview", $"{Request.Scheme}://{Request.Host}", ip, ct: ct)).Session;
        var chat = await conversations.CreateAsync(session, ct);
        var replay = new KnowledgeReplay(chat.Id);
        var reports = new List<TraceReport>();
        var answers = new List<KnowledgeReply>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(165));
        try
        {
            foreach (var step in test.Steps)
            {
                var prepared = await turns.PrepareAsync(new(Target, session, chat, step.Question, null, ip,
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

            await LoadOriginalAsync(test.Conversation, null, 0, ct);
            if (!await retrieval.IsCurrentAsync(new(Target, "", session, chat, account.OwnerUserId), replay.Reads, ct))
                return Error("The draft or its sources changed. Run again with the latest settings.");
            var last = answers[^1];
            Result = ReplayResult.Evaluate(test, reports.ToArray(), last.Text,
                last.Sources.Select(x => x.KnowledgeSourceId).OfType<Guid>().ToArray());
            if (Saved != null)
            {
                var protectedResult = Protect(Saved, Result);
                if (await Owned.Where(t => t.Id == Saved.Id).ExecuteUpdateAsync(
                    updates => updates.SetProperty(x => x.ProtectedResult, protectedResult), ct) != 1) return NotFound();
            }
            Replies.AddRange(answers);
            return Page();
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
