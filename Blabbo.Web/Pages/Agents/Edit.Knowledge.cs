using Blabbo.Core.Knowledge;
using Blabbo.Core.Data;
using Blabbo.Web.Widget;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

public partial class EditModel
{
    public bool CanAddDocuments => knowledgeOptions.DocumentsConfigured;
    public string FileTypes => Path.IsPathFullyQualified(knowledgeOptions.DocumentScannerPath)
        ? ".md,.txt,.pdf,.docx,.html" : ".md,.txt";

    private async Task LoadKnowledgeAsync(Agent root, Agent agent, CancellationToken ct)
    {
        KnowledgeEnabled = true;
        AvailableLibraries = await libraries.ListAsync(root.AccountId, ct);
        SelectedKnowledge = await knowledge.LoadAsync(agent, ct);
        if (root.HasPublished)
            PublishedKnowledge = agent.Id == root.Id ? SelectedKnowledge : await knowledge.LoadAsync(root, ct);
        UsesPublicWidget = agent.IdentityMode == "Public" && !HostedChatEndpoints.IsHostedAgent(config, root.Id);
        CanTestWidgetHere = UsesPublicWidget
            && OriginNormalizer.TryNormalize($"{Request.Scheme}://{Request.Host}", out var origin, out _)
            && agent.Origins.Any(allowed => allowed.Origin == origin);
    }

    public async Task<IActionResult> OnGetKnowledgePanelAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !knowledgeOptions.Allows(account.Id)) return NotFound();
        var root = await agents.GetAsync(account.Id, id, ct);
        if (root == null || root.DraftOfId != null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        AgentId = id;
        var working = await drafts.FindAsync(account.Id, id, ct) ?? root;
        HasDraft = working.Id != root.Id || !root.HasPublished;
        IsLive = root.Status == "Enabled";
        HasKey = await credentials.HasActiveKeyAsync(account.Id, ct);
        await LoadKnowledgeAsync(root, working, ct);
        return Partial("_KnowledgeChoices", this);
    }

    // These actions only create workspace resources. Assignment, approval and
    // publication still go through the existing versioned draft handlers.
    public async Task<IActionResult> OnPostAddKnowledgeAsync(Guid id, string kind, Guid libraryId,
        string? title, string? text, string? url, string? scope, bool permission, IFormFile? file,
        Guid? sourceId, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !knowledgeOptions.Allows(account.Id)
            || await agents.GetAsync(account.Id, id, ct) is not { DraftOfId: null }) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        var owner = account.Id;
        try
        {
            switch (kind)
            {
                case "create":
                    libraryId = await libraries.CreateDocumentLibraryAsync(owner, title, ct);
                    break;
                case "upload":
                    if (file is null || file.Length is 0 or > 10 * 1024 * 1024)
                        throw new KnowledgeInputException("Choose a nonempty file up to 10 MB.");
                    await using (var content = file.OpenReadStream())
                        await libraries.UploadDocumentAsync(owner, libraryId, null, file.FileName, content, permission, ct, fromEditor: true);
                    break;
                case "text":
                    await libraries.SavePastedTextAsync(owner, libraryId, null, title, text, permission, ct, fromEditor: true);
                    break;
                case "link":
                    await libraries.ImportPublicDocumentAsync(owner, libraryId, null, url, permission, ct, fromEditor: true);
                    break;
                case "website":
                    if (scope is not ("page" or "section" or "host")) return BadRequest();
                    await libraries.AddWebsiteAsync(owner, libraryId, url, scope == "page" ? 0 : 2,
                        permission, ct, crawlHost: scope == "host", fromEditor: true);
                    break;
                case "retry" when sourceId.HasValue:
                    await libraries.AdvanceAsync(owner, libraryId, true, false, ct, sourceId);
                    break;
                default: return BadRequest();
            }
            return new JsonResult(new { libraryId });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (KnowledgeInputException ex) { return new JsonResult(new { error = ex.Message }) { StatusCode = 422 }; }
        catch (DbUpdateConcurrencyException) { return new JsonResult(new { error = "The library changed. Review its sources before retrying." }) { StatusCode = 409 }; }
    }
}
