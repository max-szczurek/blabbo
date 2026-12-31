using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Blabbo.Web.Widget;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Blabbo.Web.Pages.Agents;

[RequestSizeLimit(12 * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 12 * 1024 * 1024)]
public partial class EditModel(ManagementAgents management, IAgentService agents, AgentDraftService drafts, IAnthropicCredentialService credentials, ICurrentAccountAccessor accounts, IWebSearchProbe searchProbe, ISkillService skillService,
    KnowledgeOptions knowledgeOptions, KnowledgeLibraries libraries, KnowledgeAssignments knowledge, IConfiguration config) : PageModel
{
    public class Form
    {
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public bool Enabled { get; set; }
        public string SystemPrompt { get; set; } = "";
        public string DefaultFamily { get; set; } = "Sonnet";
        public string? PinnedModelId { get; set; }
        public bool LockModelFamily { get; set; }
        public bool ShowModelSelector { get; set; }
        public bool AllowHaiku { get; set; } = true;
        public bool AllowSonnet { get; set; } = true;
        public bool AllowOpus { get; set; } = true;
        public int MaxOutputTokens { get; set; } = 4096;
        public string Title { get; set; } = "Ask us";
        public string PrimaryColor { get; set; } = "#4F46E5";
        public string TextOnPrimary { get; set; } = "#FFFFFF";
        public string PanelBackground { get; set; } = "#FFFFFF";
        public string IconPreset { get; set; } = "chat";
        public string Position { get; set; } = "bottom-right";
        public int PanelWidth { get; set; } = 380;
        public int PanelHeight { get; set; } = 600;
        public string? WelcomeMessage { get; set; }
        public string? Placeholder { get; set; }
        public string? OriginsText { get; set; }
        public int TurnsPerSessionPerHour { get; set; } = 30;
        public int TurnsPerIpPerHour { get; set; } = 60;
        public int WarnAt { get; set; } = 80;
        public int TokenWarningBudget { get; set; }
        public bool HostedDailyMonitorOnly { get; set; }
        public bool ManagedDailyMonitorOnly { get; set; }
        public bool ConfirmManagedOverage { get; set; }
        public int TurnsPerDay { get; set; } = 500;
        public int MaxMessageChars { get; set; } = 4000;
        public bool AttachmentsEnabled { get; set; }
        public string AttachmentTypes { get; set; } = string.Join(", ", Blabbo.Core.Runtime.AttachmentPolicy.Supported);
        public int AttachmentFileMiB { get; set; } = 10;
        public int AttachmentTotalMiB { get; set; } = 20;
        public int AttachmentCount { get; set; } = 5;
        public int AttachmentRetentionDays { get; set; } = 30;
        public bool AttachmentPageOverrides { get; set; } = true;
        public bool AllowExternalSessionId { get; set; } = true;
        public bool WebSearchEnabled { get; set; }
        public int WebSearchMaxUses { get; set; } = 5;
        public string WebSearchDomainMode { get; set; } = "None";
        public string? WebSearchDomainsText { get; set; }
        public string? ConcurrencyStamp { get; set; }
    }

    public class SkillPick
    {
        public Guid Id { get; set; }
        public bool Selected { get; set; }
        public int Order { get; set; }
    }

    public bool ReviewManagedOverage { get; private set; }
    [BindProperty] public Form Input { get; set; } = new();
    [BindProperty] public List<SkillPick> SkillPicks { get; set; } = [];
    public IReadOnlyList<SkillSummary> AllSkills { get; private set; } = [];
    public IReadOnlyList<Guid> AssignedSkillIds { get; private set; } = [];
    public string AssembledPrompt { get; private set; } = "";
    public int PromptChars { get; private set; }
    public int SkillChars { get; private set; }
    public IReadOnlyList<string> SkillErrors { get; private set; } = [];
    public bool KnowledgeEnabled { get; private set; }
    public bool CanDiscard { get; private set; }
    public IReadOnlyList<KnowledgeLibrary> AvailableLibraries { get; private set; } = [];
    public KnowledgeSelection SelectedKnowledge { get; private set; } = new([], false);
    public KnowledgeSelection PublishedKnowledge { get; private set; } = new([], false);
    public bool UsesPublicWidget { get; private set; }
    public bool CanTestWidgetHere { get; private set; }
    public bool HasDraft { get; private set; }
    public bool IsLive { get; private set; }
    public bool HasKey { get; private set; }
    public Guid? AgentId { get; private set; }
    public IReadOnlyList<string> Errors { get; private set; } = [];
    public CatalogView? Catalog { get; private set; }
    [TempData] public string? Message { get; set; }
    [TempData] public string? SearchTestMessage { get; set; }
    [TempData] public bool SearchTestOk { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid? id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        AgentId = id;
        if (id != null)
        {
            var agent = await agents.GetAsync(account.Id, id.Value, ct);
            if (agent == null || agent.DraftOfId != null) return NotFound();
            await LoadDraftAsync(agent, ct);
        }
        else
        {
            Input = FromInput(new AgentInput { Appearance = new AppearanceSettings(), Enabled = false }, null);
        }
        await LoadCatalogAsync(account.Id, ct);
        await LoadSkillsAsync(account.Id, id, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveSkillsAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        var agent = await agents.GetAsync(account.Id, id, ct);
        if (agent == null || agent.DraftOfId != null) return NotFound();
        var ordered = SkillPicks.Where(p => p.Selected).OrderBy(p => p.Order).Select(p => p.Id).ToList();
        var errors = await drafts.SaveAssignmentsAsync(account.Id, id, ToInput(Input).ConcurrencyStamp,
            draftId => skillService.SetForAgentAsync(account.Id, draftId, ordered, ct), ct);
        if (errors.Count == 0) { Message = "Skills saved to draft."; return RedirectToPage(new { id, section = "skills" }); }
        AgentId = id;
        await LoadDraftAsync(agent, ct);
        await LoadCatalogAsync(account.Id, ct);
        await LoadSkillsAsync(account.Id, id, ct);
        SkillErrors = errors;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid? id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        AgentId = id;

        var rootAgent = id.HasValue ? await agents.GetAsync(account.Id, id.Value, ct) : null;
        if (id.HasValue && rootAgent == null) return NotFound();
        var input = ToInput(Input);
        if (input.Limits.ManagedDailyMonitorOnly && !Input.ConfirmManagedOverage)
        {
            var current = rootAgent == null ? null : await drafts.FindAsync(account.Id, rootAgent.Id, ct) ?? rootAgent;
            ReviewManagedOverage = current == null || !AgentLimits.FromJson(current.LimitsJson).ManagedDailyMonitorOnly;
        }
        AgentResult result;
        if (ModelState.Values.Any(v => v.Errors.Any(e => e.Exception != null)))
            result = AgentResult.Fail("Check the settings and correct any invalid values.");
        else if (ReviewManagedOverage)
            result = AgentResult.Fail("Review the shared daily allowance in Embed and limits and confirm extra Blabbo-managed turns.");
        else if (id == null)
            result = await drafts.CreateAsync(account.Id, input, ct);
        else
            result = await management.SaveAsync(account, id.Value, input, ct);

        if (result.Success)
        {
            Message = "Draft saved.";
            return RedirectToPage(new { id = result.Agent!.Id, preview = id == null ? "open" : Request.Form["preview"].ToString(), section = Request.Form["section"].ToString() });
        }

        if (id != null && await agents.GetAsync(account.Id, id.Value, ct) is { DraftOfId: null } root)
        {
            HasDraft = !root.HasPublished || await drafts.FindAsync(account.Id, root.Id, ct) != null;
            IsLive = root.Status == "Enabled";
        }
        Errors = result.Errors;
        await LoadCatalogAsync(account.Id, ct);
        await LoadSkillsAsync(account.Id, id, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveKnowledgeAsync(Guid id, Guid[] libraryIds, string[] visitorSourceApprovals, bool requireSources, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null || !knowledgeOptions.Allows(account.Id)) return NotFound();
        if (await agents.GetAsync(account.Id, id, ct) is not { DraftOfId: null }) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        var approvals = visitorSourceApprovals.Select(KnowledgeSourceApproval.Parse).ToArray();
        if (approvals.Any(a => a is null)) return BadRequest();
        var errors = await knowledge.SaveAsync(account.Id, id, ToInput(Input).ConcurrencyStamp, libraryIds,
            requireSources, ct, approvals.OfType<KnowledgeSourceApproval>());
        Message = errors.Count == 0 ? "Knowledge settings saved to draft." : string.Join(" ", errors);
        return RedirectToPage(new { id, section = "knowledge",
            preview = errors.Count == 0 && Request.Form["preview"] == "open" ? "open" : null });
    }

    public async Task<IActionResult> OnPostDiscardAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        if (await agents.GetAsync(account.Id, id, ct) is not { DraftOfId: null }) return NotFound();
        var result = await drafts.DiscardAsync(account.Id, id, ToInput(Input).ConcurrencyStamp, ct);
        Message = result.Success ? "Draft discarded." : string.Join(" ", result.Errors);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPublishAsync(Guid id, string? section, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        var result = await drafts.PublishAsync(account.Id, id, ToInput(Input).ConcurrencyStamp, ct);
        Message = result.Success ? "Changes published." : string.Join(" ", result.Errors);
        return RedirectToPage(new { id, section = section == "knowledge" ? section : null });
    }

    private async Task LoadDraftAsync(Agent root, CancellationToken ct)
    {
        var draft = await drafts.FindAsync(root.AccountId, root.Id, ct);
        var working = draft ?? root;
        HasDraft = draft != null || !root.HasPublished;
        CanDiscard = draft != null;
        IsLive = root.Status == "Enabled";
        Input = FromInput(AgentService.ToInput(working), working.ConcurrencyStamp);
    }

    public async Task<IActionResult> OnPostTestSearchAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account == null) return Forbid();
        if (await agents.GetAsync(account.Id, id, ct) == null) return NotFound();
        var result = await searchProbe.RunAsync(account.Id, ct);
        SearchTestMessage = result.Message;
        SearchTestOk = result.Ok;
        return RedirectToPage(new { id });
    }

    private async Task LoadSkillsAsync(Guid accountId, Guid? agentId, CancellationToken ct)
    {
        AllSkills = await skillService.ListAsync(accountId, ct);
        if (agentId == null) return;
        var root = await agents.GetAsync(accountId, agentId.Value, ct);
        var agent = await drafts.FindAsync(accountId, agentId.Value, ct) ?? root;
        if (root is not null && agent is not null && knowledgeOptions.Allows(accountId))
            await LoadKnowledgeAsync(root, agent, ct);
        var assigned = await skillService.ForAgentAsync(accountId, agent?.Id ?? agentId.Value, ct);
        AssignedSkillIds = assigned.Select(a => a.Id).ToList();
        var prompt = agent?.SystemPrompt ?? "";
        PromptChars = prompt.Length;
        SkillChars = assigned.Sum(a => a.Content.Length);
        var blocks = InstructionAssembler.Assemble(prompt, assigned.Select(a => new SkillText(a.DisplayName, a.FileName, a.Version, a.Content)).ToList(), DateTimeOffset.UtcNow);
        AssembledPrompt = string.Join("\n\n---\n\n", blocks.Select(b => b["text"]!.GetValue<string>()));
    }

    public bool VisitorApprovalNeedsReview(Guid sourceId) =>
        SelectedKnowledge.VisitorSourcesNeedingReview?.Contains(sourceId) == true
        || PublishedKnowledge.VisitorSourcesNeedingReview?.Contains(sourceId) == true;



    private async Task LoadCatalogAsync(Guid accountId, CancellationToken ct)
    {
        HasKey = await credentials.HasActiveKeyAsync(accountId, ct);
        try { Catalog = await credentials.GetCatalogAsync(accountId, false, ct); }
        catch { Catalog = null; }
    }

    private static Form FromInput(AgentInput i, byte[]? stamp) => new()
    {
        Name = i.Name, Description = i.Description, Enabled = i.Enabled, SystemPrompt = i.SystemPrompt,
        DefaultFamily = i.DefaultModelFamily.ToString(), PinnedModelId = i.PinnedModelId, LockModelFamily = i.LockModelFamily, ShowModelSelector = i.ShowModelSelector,
        AllowHaiku = i.AllowedModelFamilies.Contains(ModelFamily.Haiku), AllowSonnet = i.AllowedModelFamilies.Contains(ModelFamily.Sonnet),
        AllowOpus = i.AllowedModelFamilies.Contains(ModelFamily.Opus), MaxOutputTokens = i.MaxOutputTokens,
        Title = i.Appearance.Title, PrimaryColor = i.Appearance.PrimaryColor, TextOnPrimary = i.Appearance.TextOnPrimary,
        PanelBackground = i.Appearance.PanelBackground, IconPreset = i.Appearance.IconPreset, Position = i.Appearance.Position,
        PanelWidth = i.Appearance.PanelWidth, PanelHeight = i.Appearance.PanelHeight,
        WelcomeMessage = i.Appearance.WelcomeMessage, Placeholder = i.Appearance.Placeholder,
        OriginsText = string.Join("\n", i.Origins),
        AllowExternalSessionId = i.AllowExternalSessionId, WebSearchEnabled = i.WebSearchEnabled, WebSearchMaxUses = i.WebSearchMaxUses,
        WebSearchDomainMode = i.WebSearchDomainMode, WebSearchDomainsText = string.Join("\n", i.WebSearchDomains),
        TurnsPerSessionPerHour = i.Limits.TurnsPerSessionPerHour, TurnsPerIpPerHour = i.Limits.TurnsPerIpPerHour,
        WarnAt=i.Limits.WarnAt, TokenWarningBudget=i.Limits.TokenWarningBudget, HostedDailyMonitorOnly=i.Limits.HostedDailyMonitorOnly,
        ManagedDailyMonitorOnly = i.Limits.ManagedDailyMonitorOnly,
        TurnsPerDay = i.Limits.TurnsPerDay, MaxMessageChars = i.Limits.MaxMessageChars,
        AttachmentsEnabled = i.Limits.Attachments.Enabled,
        AttachmentTypes = string.Join(", ", i.Limits.Attachments.AllowedTypes),
        AttachmentFileMiB = i.Limits.Attachments.MaxFileMiB,
        AttachmentTotalMiB = i.Limits.Attachments.MaxTotalMiB,
        AttachmentCount = i.Limits.Attachments.MaxFiles,
        AttachmentRetentionDays = i.Limits.Attachments.RetentionDays,
        AttachmentPageOverrides = i.Limits.Attachments.AllowPageOverrides,
        ConcurrencyStamp = stamp == null ? null : Convert.ToBase64String(stamp),
    };

    private static AgentInput ToInput(Form f)
    {
        var allowed = new List<ModelFamily>();
        if (f.AllowHaiku) allowed.Add(ModelFamily.Haiku);
        if (f.AllowSonnet) allowed.Add(ModelFamily.Sonnet);
        if (f.AllowOpus) allowed.Add(ModelFamily.Opus);
        var familyOk = Enum.TryParse<ModelFamily>(f.DefaultFamily, true, out var family);
        byte[]? stamp = null;
        if (!string.IsNullOrEmpty(f.ConcurrencyStamp))
            try { stamp = Convert.FromBase64String(f.ConcurrencyStamp); } catch (FormatException) { }

        return new AgentInput
        {
            Name = f.Name ?? "", Description = f.Description, SystemPrompt = f.SystemPrompt ?? "",
            DefaultModelFamily = familyOk && Enum.IsDefined(family) ? family : (ModelFamily)(-1),
            PinnedModelId = f.PinnedModelId, LockModelFamily = f.LockModelFamily, ShowModelSelector = f.ShowModelSelector, AllowedModelFamilies = allowed,
            MaxOutputTokens = f.MaxOutputTokens, Enabled = f.Enabled, ConcurrencyStamp = stamp,
            AllowExternalSessionId = f.AllowExternalSessionId, WebSearchEnabled = f.WebSearchEnabled, WebSearchMaxUses = f.WebSearchMaxUses,
            WebSearchDomainMode = f.WebSearchDomainMode ?? "None",
            WebSearchDomains = (f.WebSearchDomainsText ?? "").Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            Appearance = new AppearanceSettings
            {
                Title = f.Title ?? "", PrimaryColor = f.PrimaryColor ?? "", TextOnPrimary = f.TextOnPrimary ?? "",
                PanelBackground = f.PanelBackground ?? "", IconPreset = f.IconPreset ?? "", Position = f.Position ?? "",
                PanelWidth = f.PanelWidth, PanelHeight = f.PanelHeight,
                WelcomeMessage = f.WelcomeMessage ?? "", Placeholder = f.Placeholder ?? "",
            },
            Limits = new AgentLimits
            {
                TurnsPerSessionPerHour = f.TurnsPerSessionPerHour, TurnsPerIpPerHour = f.TurnsPerIpPerHour,
                WarnAt=f.WarnAt, TokenWarningBudget=f.TokenWarningBudget, HostedDailyMonitorOnly=f.HostedDailyMonitorOnly,
                ManagedDailyMonitorOnly = f.ManagedDailyMonitorOnly,
                TurnsPerDay = f.TurnsPerDay, MaxMessageChars = f.MaxMessageChars,
                Attachments = new()
                {
                    Enabled = f.AttachmentsEnabled,
                    AllowedTypes = (f.AttachmentTypes ?? "").ToLowerInvariant()
                        .Split([',', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(type => type.TrimStart('.')).Distinct().ToArray(),
                    MaxFileMiB = f.AttachmentFileMiB, MaxTotalMiB = f.AttachmentTotalMiB,
                    MaxFiles = f.AttachmentCount, RetentionDays = f.AttachmentRetentionDays,
                    AllowPageOverrides = f.AttachmentPageOverrides
                },
            },
            Origins = (f.OriginsText ?? "").Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
    }
}
