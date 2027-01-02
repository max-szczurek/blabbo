using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class TestsModel(BlabboDbContext db, ICurrentAccountAccessor accounts, IAgentService agents,
    AgentDraftService drafts, KnowledgeOptions options, DiagnosticWriter writer,
    SavedReplay replay, IConversationService conversations, SavedSuites suites) : PageModel
{
    public ComparisonPrice? Price { get; private set; }
    public string? Approval { get; private set; }
    private string? scope;
    public string Snapshot { get; private set; } = "";
    public SuiteStatus? Latest { get; private set; }
    public SuiteReview? Review { get; private set; }
    public bool CanRun => suites.Enabled(account.Id, Root.Id) && Latest?.Active != true;

    public async Task<IActionResult> OnPostReviewAsync(Guid id, Guid[]? selected, string selection, CancellationToken ct)
    {
        if (!await LoadAsync(id, null, null, null, 0, ct)) return NotFound();
        if (ModelState["selected"]?.Errors.Count > 0 || selection is not ("all" or "selected") || !CanRun) return BadRequest();
        Review = await suites.ReviewAsync(Target, id, selection == "all" ? null : selected ?? [], ct);
        if (Review == null) Problem = "Select at least one readable test.";
        return Page();
    }

    public async Task<IActionResult> OnPostStartAsync(Guid id, string? ticket, CancellationToken ct)
    {
        if (!await AuthorizeAsync(id, ct)) return NotFound();
        Target = await drafts.FindAsync(account.Id, id, ct) ?? Root;
        if (string.IsNullOrWhiteSpace(ticket) || !await suites.StartAsync(Target, id, ticket, HttpContext, ct))
            TempData["SuiteError"] = "Run unavailable. Check current progress, settings and limits, then review again.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, Guid runId, CancellationToken ct)
    {
        if (!await AuthorizeAsync(id, ct)) return NotFound();
        var active = db.SuiteRuns.Where(r => r.Id == runId && r.AccountId == account.Id && r.AgentId == id && r.Active);
        if (await active.Where(r => r.State == "Queued").ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, false)
            .SetProperty(r => r.State, "Cancelled").SetProperty(r => r.ProtectedClient, (string?)null), ct) == 0)
            await active.ExecuteUpdateAsync(s => s.SetProperty(r => r.CancelRequested, true), ct);
        return RedirectToPage(new { id });
    }

    public Agent Root { get; private set; } = null!;
    public Agent Target { get; private set; } = null!;
    private Blabbo.Core.Data.Account account = null!;
    public RegressionCase? Saved { get; private set; }
    public ReplayDefinition? Test { get; private set; }
    public ReplayResult? Result { get; private set; }
    public List<(Guid Id, string Name, ReplayResult? Last)> Cases { get; } = [];
    public Dictionary<Guid, string> Sources { get; private set; } = [];
    public Dictionary<Guid, MessageView> Originals { get; } = [];
    public bool Fresh { get; private set; }
    public string? EvidenceNotice { get; private set; }
    public List<KnowledgeReply> Replies { get; } = [];
    public string? Problem { get; private set; }
    public int Available { get; private set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string Expect { get; set; } = "cited";
    [BindProperty] public string? Phrase { get; set; }
    [BindProperty] public Guid[] Required { get; set; } = [];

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
        Target = await drafts.FindAsync(account.Id, id, ct) ?? Root;
        Snapshot = await suites.FingerprintAsync(Target, ct);
        if (testId is Guid key)
        {
            Saved = await Owned.SingleOrDefaultAsync(x => x.Id == key, ct);
            if (Saved == null) return false;
            Test = replay.Read<ReplayDefinition>(Saved, Saved.ProtectedDefinition);
            if (Test == null) return false;
            Result = replay.Read<ReplayResult>(Saved, Saved.ProtectedResult);
            chat = Test.Conversation;
            if (HttpMethods.IsGet(Request.Method) && Result != null && writer.Enabled && options.Allows(account.Id))
            {
                var evidence = await replay.RestoreAsync(Saved, Result, Target, Snapshot, ct);
                EvidenceNotice = evidence.Notice;
                Replies.AddRange(evidence.Answers);
            }
        }
        if (chat == null)
        {
            Latest = await suites.LatestAsync(account.Id, id, Snapshot, ct);
            foreach (var row in await Owned.OrderByDescending(x => x.CreatedUtc).WithoutEvidence().ToListAsync(ct))
                Cases.Add((row.Id, replay.Read<ReplayDefinition>(row, row.ProtectedDefinition)?.Name ?? "Unreadable test",
                    replay.Read<ReplayResult>(row, row.ProtectedResult)));
            return true;
        }
        if (!writer.Enabled || !options.Allows(account.Id)) return false;

        var sourceRows = await (from s in db.KnowledgeSources.AsNoTracking()
            join l in db.KnowledgeLibraries on s.LibraryId equals l.Id
            where s.AccountId == account.Id && l.AccountId == account.Id &&
                db.AgentKnowledgeLibraries.Any(x => x.AccountId == account.Id && x.AgentId == Target.Id && x.LibraryId == l.Id)
            select new { s.Id, l.Name, s.DocumentName, s.SeedUrl }).ToListAsync(ct);
        Sources = sourceRows.ToDictionary(s => s.Id, s => s.Name + " / " + (s.DocumentName ??
            (Uri.TryCreate(s.SeedUrl, UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath : "Website")));
        if (!await LoadOriginalAsync(chat.Value, through, count, ct) || Test == null) return false;
        Price = await ComparisonPrice.ReviewAsync(db, Target, [(Test, Result)], Snapshot, writer.Days, ct);
        scope = ComparisonPrice.Hash(new { account.Id, Agent = id, testId, chat, Snapshot, Price.Binding,
            Questions = Test.Steps.Select(s => new { s.Turn, s.Question }), Definition = Saved?.ProtectedDefinition });
        Approval = suites.Issue(scope);
        return true;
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
        int count, string action, string? approval, CancellationToken ct)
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
                row.ProtectedDefinition = replay.Protect(row, Test);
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
        if (!await suites.ClaimAsync(approval, scope!, ct))
            return Error("This review expired, changed or was already used. Check the latest estimate before running again.");
        return await RunAsync(ct);
    }

    private async Task<IActionResult> RunAsync(CancellationToken ct)
    {
        var outcome = await replay.RunAsync(Test!, account, Target, $"{Request.Scheme}://{Request.Host}",
            HttpContext.Connection.RemoteIpAddress?.ToString(), ct, reviewedModel: Price?.Model);
        if (outcome.Result == null) return Error(outcome.Error!);
        await LoadOriginalAsync(Test!.Conversation, null, 0, ct);
        Result = outcome.Result with { Snapshot = Snapshot, UsageSummary = ComparisonPrice.Usage(outcome.Result.Metrics, Price) };
        if (Saved != null)
        {
            if (Snapshot != await suites.FingerprintAsync(Target, ct) ||
                !await replay.SaveResultAsync(Saved, Result, outcome.Answers, ct)) return NotFound();
        }
        // A new GET obtains a new approval. Refreshing this POST must never run twice.
        Approval = null;
        Fresh = true;
        Replies.AddRange(outcome.Answers);
        return Page();
    }
}
