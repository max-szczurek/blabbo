using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Knowledge;

[Authorize]
[RequestSizeLimit(12 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 12 * 1024 * 1024)]
public sealed class IndexModel(ICurrentAccountAccessor accounts, KnowledgeOptions options,
    KnowledgeLibraries libraries, BlabboDbContext db) : PageModel
{
    public IReadOnlyList<KnowledgeLibrary> Libraries { get; private set; } = [];
    public IReadOnlyList<Agent> Agents { get; private set; } = [];
    public IReadOnlyList<AgentKnowledgeLibrary> Assignments { get; private set; } = [];
    public Dictionary<Guid, string[]> AffectedAgents { get; } = [];
    public Dictionary<Guid, string[]> ApprovedAgents { get; } = [];
    public IReadOnlyList<KnowledgeHit>? Results { get; private set; }
    public string? TestedAgent { get; private set; }
    public bool CanUpload => options.DocumentsConfigured;
    public bool RichFilesEnabled => Path.IsPathFullyQualified(options.DocumentScannerPath);
    public string AcceptedFiles => RichFilesEnabled ? ".pdf,.docx,.md,.txt,.html" : ".md,.txt";
    public string AcceptedFileDescription => RichFilesEnabled ? "PDF, Word, Markdown, text, or HTML up to 10 MB." : "UTF-8 text or Markdown up to 10 MB.";
    public bool AllowPublicWebsites => options.AllowPublicWebsites;
    public string[] AllowedHosts => options.AllowedHosts;
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null || !options.Allows(account.Id)) return NotFound();
        await LoadAsync(account.Id, ct);
        return Page();
    }

    public Task<IActionResult> OnPostCreateAsync(string? name, string? seedUrl, int depth, bool permission,
        string? scope, CancellationToken ct) =>
        ChangeAsync(async (account, token) =>
        {
            var crawl = CrawlScope(scope, depth);
            await libraries.CreateAsync(account, name, seedUrl, crawl.Depth, permission, token, crawl.Host);
        }, ct);

    public Task<IActionResult> OnPostAddWebsiteAsync(Guid libraryId, string? seedUrl, int depth, bool permission,
        string? scope, CancellationToken ct) =>
        ChangeAsync((account, token) =>
        {
            var crawl = CrawlScope(scope, depth);
            return libraries.AddWebsiteAsync(account, libraryId, seedUrl, crawl.Depth, permission, token, crawl.Host);
        }, ct);

    private static (int Depth, bool Host) CrawlScope(string? scope, int depth) => scope switch
    {
        null => (depth, false),
        "page" => (0, false),
        "section" => (2, false),
        "host" => (2, true),
        _ => throw new KnowledgeInputException("Choose a website crawl scope.")
    };

    public Task<IActionResult> OnPostCreateDocumentLibraryAsync(string? name, CancellationToken ct) =>
        ChangeAsync(async (account, token) => { await libraries.CreateDocumentLibraryAsync(account, name, token); }, ct);

    public Task<IActionResult> OnPostUploadDocumentAsync(Guid libraryId, Guid? sourceId,
        IFormFile? file, bool permission, CancellationToken ct) =>
        ChangeAsync(async (account, token) =>
        {
            if (file is null) throw new KnowledgeInputException("Choose a document to upload.");
            if (file.Length > 10 * 1024 * 1024) throw new KnowledgeInputException("Choose a document up to 10 MB.");
            await using var content = file.OpenReadStream();
            await libraries.UploadDocumentAsync(account, libraryId, sourceId, file.FileName, content, permission, token);
        }, ct);

    public Task<IActionResult> OnPostImportDocumentAsync(Guid libraryId, Guid? sourceId,
        string? documentUrl, bool permission, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.ImportPublicDocumentAsync(account, libraryId, sourceId,
            documentUrl, permission, token), ct);

    public Task<IActionResult> OnPostSavePastedTextAsync(Guid libraryId, Guid? sourceId,
        string? title, string? text, bool permission, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.SavePastedTextAsync(account, libraryId, sourceId,
            title, text, permission, token), ct);

    public Task<IActionResult> OnPostDeleteDocumentAsync(Guid libraryId, Guid sourceId, bool confirm, CancellationToken ct) =>
        ChangeAsync((account, token) => confirm
            ? libraries.DeleteDocumentAsync(account, libraryId, sourceId, token)
            : throw new KnowledgeInputException("Confirm removal of the document."), ct);

    public Task<IActionResult> OnPostDeleteWebsiteAsync(Guid libraryId, Guid sourceId, bool confirm, CancellationToken ct) =>
        ChangeAsync(async (account, token) =>
        {
            if (!confirm) throw new KnowledgeInputException("Confirm removal of the website.");
            if (!await db.KnowledgeSources.AnyAsync(s => s.AccountId == account && s.LibraryId == libraryId
                && s.Id == sourceId && s.Kind == KnowledgeSource.Website, token)) throw new KeyNotFoundException();
            await libraries.DeleteSourceAsync(account, libraryId, sourceId, token);
        }, ct);

    public Task<IActionResult> OnPostWithdrawAsync(Guid libraryId, Guid sourceId, int? version, bool confirm, CancellationToken ct) =>
        ChangeAsync((account, token) => confirm && version.HasValue && ModelState.IsValid
            ? libraries.SetSourceVisibilityAsync(account, libraryId, sourceId, false, token, version)
            : throw new KnowledgeInputException("Confirm withdrawal for all agents."), ct);

    // Compatibility for older pages.
    public Task<IActionResult> OnPostVisibilityAsync(Guid libraryId, Guid sourceId, bool visitorEligible, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.SetSourceVisibilityAsync(account, libraryId, sourceId, visitorEligible, token), ct);

    public Task<IActionResult> OnPostSyncAsync(Guid libraryId, Guid? sourceId, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.AdvanceAsync(account, libraryId, synchronize: true, delete: false, token, sourceId), ct);

    public Task<IActionResult> OnPostRefreshAsync(Guid libraryId, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.AdvanceAsync(account, libraryId, synchronize: false, delete: false, token), ct);

    public Task<IActionResult> OnPostDeleteAsync(Guid libraryId, bool confirm, CancellationToken ct) =>
        ChangeAsync((account, token) => confirm
            ? libraries.AdvanceAsync(account, libraryId, synchronize: false, delete: true, token)
            : throw new KnowledgeInputException("Confirm deletion of the library and its indexed content."), ct);

    public Task<IActionResult> OnPostAssignmentAsync(Guid libraryId, Guid agentId, bool attach, CancellationToken ct) =>
        ChangeAsync((account, token) => libraries.SetAssignmentAsync(account, libraryId, agentId, attach, token), ct);

    public async Task<IActionResult> OnPostSearchAsync(Guid libraryId, Guid agentId, string? query, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null || !options.Allows(account.Id)) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            Results = await libraries.SearchAsync(account.Id, libraryId, agentId, query, ct);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (KnowledgeInputException ex) { Error = ex.Message; }
        await LoadAsync(account.Id, ct);
        TestedAgent = Agents.FirstOrDefault(x => x.Id == agentId)?.Name;
        return Page();
    }

    private async Task<IActionResult> ChangeAsync(Func<Guid, CancellationToken, Task> action, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null || !options.Allows(account.Id)) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            await action(account.Id, ct);
            return RedirectToPage();
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (KnowledgeInputException ex)
        {
            Error = ex.Message;
            await LoadAsync(account.Id, ct);
            return Page();
        }
    }

    private async Task LoadAsync(Guid accountId, CancellationToken ct)
    {
        Libraries = await libraries.ListAsync(accountId, ct);
        Agents = await db.Agents.AsNoTracking().Where(x => x.AccountId == accountId
            && x.DraftOfId == null && x.DeletedUtc == null).OrderBy(x => x.Name).ToListAsync(ct);
        var draftsByRoot = await db.Agents.AsNoTracking().Where(a => a.AccountId == accountId && a.DraftOfId != null
                && a.DeletedUtc == null).ToDictionaryAsync(a => a.DraftOfId!.Value, a => a.Id, ct);
        var bindings = await db.AgentKnowledgeLibraries.AsNoTracking().Where(x => x.AccountId == accountId).ToListAsync(ct);
        // A draft may have detached a library that is still in use by the published agent.
        foreach (var library in Libraries)
            AffectedAgents[library.Id] = Agents.Where(a => bindings.Any(b => b.LibraryId == library.Id &&
                (b.AgentId == a.Id || b.AgentId == draftsByRoot.GetValueOrDefault(a.Id))))
                .Select(a => a.Name).ToArray();
        foreach (var source in Libraries.SelectMany(l => l.Sources))
            ApprovedAgents[source.Id] = Agents.Where(a => bindings.Any(b =>
                (b.AgentId == a.Id || b.AgentId == draftsByRoot.GetValueOrDefault(a.Id))
                && KnowledgeVisitorAccess.HasApproval(b, source))).Select(a => a.Name).ToArray();
        Assignments = Agents.SelectMany(agent => bindings
            .Where(x => x.AgentId == draftsByRoot.GetValueOrDefault(agent.Id, agent.Id))
            .Select(x => new AgentKnowledgeLibrary { AccountId = accountId, AgentId = agent.Id, LibraryId = x.LibraryId })).ToList();
    }
}
