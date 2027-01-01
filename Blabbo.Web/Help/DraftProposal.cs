using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// The model can describe an edit. It cannot address an account, select an agent,
// decide a proposal, publish, or dispatch a management tool.
internal sealed record DraftProposal(Guid Owner, string Version, JsonElement Patch, DraftProposal.Review Card, KnowledgeProposal? Knowledge = null, CreateAgentProposal? Creation = null, BindingProposal? Binding = null, SharedProposal? Shared = null, HostedProposal? Hosted = null, LifecycleProposal? Lifecycle = null, Guid? NewPlanVersion = null, Guid? GuidedVersion = null, string? GuidedStep = null, string? GuidedStamp = null)
{
    internal sealed record Created(Guid AgentId, bool Saved = true);
    internal sealed record Change(string Field, string Before, string After);
    internal sealed record Review(Guid Id, Guid AgentId, string AgentName, DateTimeOffset Expires, Change[] Changes, string? Action = null, string? GuidedStep = null);

    private static readonly Dictionary<string, (string Label, string Type)> Fields = new()
    {
        ["name"] = ("Agent name", "string"),
        ["description"] = ("Description", "string"),
        ["systemPrompt"] = ("System instructions", "string"),
        ["pinnedModelId"] = ("Pinned model ID", "string"),
        ["allowedModelFamilies"] = ("Allowed model families", "array"),
        ["origins"] = ("Allowed origins", "array"),
        ["allowExternalSessionId"] = ("Allow external session ID", "boolean"),
        ["webSearchEnabled"] = ("Web search", "boolean"),
        ["webSearchMaxUses"] = ("Max searches per turn", "integer"),
        ["webSearchDomainMode"] = ("Search domain mode", "string"),
        ["webSearchDomains"] = ("Search domains", "array"),
        ["limits.attachments.enabled"] = ("Allow attachments", "boolean"),
        ["limits.attachments.allowedTypes"] = ("Allowed file types", "array"),
        ["limits.attachments.maxFileMiB"] = ("Max per file (MiB)", "integer"),
        ["limits.attachments.maxTotalMiB"] = ("Max total (MiB)", "integer"),
        ["limits.attachments.maxFiles"] = ("Max files", "integer"),
        ["limits.attachments.retentionDays"] = ("Retention (days)", "integer"),
        ["limits.attachments.allowPageOverrides"] = ("Allow attachment page overrides", "boolean"),
        ["maxOutputTokens"] = ("Max output tokens", "integer"),
        ["defaultModel"] = ("Default model family", "string"),
        ["showModelSelector"] = ("Let visitors choose a model", "boolean"),
        ["lockModelFamily"] = ("Use only the default model family", "boolean"),
        ["appearance.title"] = ("Widget title", "string"),
        ["appearance.welcomeMessage"] = ("Welcome message", "string"),
        ["appearance.placeholder"] = ("Message placeholder", "string"),
        ["appearance.primaryColor"] = ("Primary color", "string"),
        ["appearance.textOnPrimary"] = ("Text on primary", "string"),
        ["appearance.panelBackground"] = ("Panel background", "string"),
        ["appearance.position"] = ("Launcher position", "string"),
        ["appearance.iconPreset"] = ("Launcher icon", "string"),
        ["appearance.panelWidth"] = ("Panel width (px)", "integer"),
        ["appearance.panelHeight"] = ("Panel height (px)", "integer"),
        ["limits.turnsPerSessionPerHour"] = ("Turns per session per hour", "integer"),
        ["limits.turnsPerIpPerHour"] = ("Turns per IP per hour", "integer"),
        ["limits.warnAt"] = ("Usage warning (%)", "integer"),
        ["limits.tokenWarningBudget"] = ("Daily token warning (0 disables)", "integer"),
        ["limits.hostedDailyMonitorOnly"] = ("Host stores history · allow extra daily turns", "boolean"),
        ["limits.managedDailyMonitorOnly"] = ("Blabbo stores history · allow extra daily turns, increasing costs and consuming the shared widget allowance", "boolean"),
        ["limits.turnsPerDay"] = ("Turns per day", "integer"),
        ["limits.maxMessageChars"] = ("Max characters per message", "integer")
    };

    internal static JsonObject Tool(bool includeText)
    {
        var props = new JsonObject();
        foreach (var (key, field) in Fields)
        {
            if (!includeText && IsText(key)) continue;
            var spec = new JsonObject { ["type"] = field.Type, ["description"] = field.Label };
            if (field.Type == "array") spec["items"] = new JsonObject { ["type"] = "string" };
            props[key] = spec;
        }
        return new JsonObject
        {
            ["name"] = "propose_draft",
            ["description"] = "Prepare one private draft review for an explicitly requested edit. Only include changed keys. Propose enabling limits.managedDailyMonitorOnly alone, with explicit consent. Both hosted modes share the widget allowance and can incur extra costs. Hourly caps stay in force. Use literal dotted property names. Colors #RRGGBB, position bottom-left or bottom-right, icon chat/sparkle/help, defaultModel and allowedModelFamilies use haiku/sonnet/opus. Lock requires selector off and no pin. Clear pin with empty string. Arrays replace the whole list, preserve existing entries unless asked to remove. Origins include scheme. webSearchDomainMode None (clears domains), Allow or Block, domains without scheme. Attachment types lowercase without dot. Max 10 MiB/file, 20 total, 5 files, 1-90 days. For instructions return full updated text preserving unrelated content. Never executes a change.",
            ["input_schema"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["additionalProperties"] = false }
        };
    }

    private static JsonObject Values(AgentInput input) => new()
    {
        ["description"] = input.Description, ["systemPrompt"] = input.SystemPrompt,
        ["pinnedModelId"] = input.PinnedModelId,
        ["allowedModelFamilies"] = JsonSerializer.SerializeToNode(input.AllowedModelFamilies.Select(f => f.ToString().ToLowerInvariant())),
        ["origins"] = JsonSerializer.SerializeToNode(input.Origins), ["allowExternalSessionId"] = input.AllowExternalSessionId,
        ["webSearchEnabled"] = input.WebSearchEnabled, ["webSearchMaxUses"] = input.WebSearchMaxUses,
        ["webSearchDomainMode"] = input.WebSearchDomainMode,
        ["webSearchDomains"] = JsonSerializer.SerializeToNode(input.WebSearchDomains),
        ["name"] = input.Name, ["defaultModel"] = input.DefaultModelFamily.ToString().ToLowerInvariant(),
        ["maxOutputTokens"] = input.MaxOutputTokens, ["showModelSelector"] = input.ShowModelSelector,
        ["lockModelFamily"] = input.LockModelFamily,
        ["appearance"] = JsonSerializer.SerializeToNode(input.Appearance, JsonSerializerOptions.Web),
        ["limits"] = JsonSerializer.SerializeToNode(input.Limits, JsonSerializerOptions.Web)
    };

    private static bool IsText(string path) => path is "systemPrompt" or "description";

    private static bool Valid(string path, string type, JsonNode? node)
    {
        if (type == "array")
            return node is JsonArray items && items.Count <= 50 && items.All(x =>
                Valid(path, "string", x) && !string.IsNullOrWhiteSpace(x!.ToString()));
        if (node is not JsonValue value) return false;
        if (type == "integer") return value.TryGetValue<int>(out _);
        if (type == "boolean") return value.TryGetValue<bool>(out _);
        if (!value.TryGetValue<string>(out var text) || text.Length > AgentService.MaxSystemPromptChars ||
            text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t') ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
        return path is not ("allowedModelFamilies" or "defaultModel") || text is "haiku" or "sonnet" or "opus";
    }

    internal static DraftProposal? Create(Agent root, Agent working, JsonObject block, DateTimeOffset now, bool includeText)
    {
        if (block["name"]?.ToString() != "propose_draft" || block["input"] is not JsonObject args ||
            args.Count < 1 || args.Count > Fields.Count) return null;
        var patch = new JsonObject();
        foreach (var (path, value) in args)
        {
            if (!Fields.TryGetValue(path, out var field) || !includeText && IsText(path) ||
                !Valid(path, field.Type, value)) return null;
            var parts = path.Split('.');
            var parent = patch;
            foreach (var key in parts[..^1]) parent = (parent[key] ??= new JsonObject()).AsObject();
            parent[parts[^1]] = value!.DeepClone();
        }
        var json = JsonSerializer.SerializeToElement(patch);
        var after = Apply(working, json);
        if (after == null) return null;
        if (after.Limits.ManagedDailyMonitorOnly && !AgentLimits.FromJson(working.LimitsJson).ManagedDailyMonitorOnly && args.Count != 1)
            return null;
        var changes = Compare(AgentService.ToInput(working), after, false);
        return changes.Length == 0 ? null : new(root.AccountId, AgentDetail.VersionTag(working, root), json,
            new(Guid.NewGuid(), root.Id, root.Name, now.AddMinutes(10), changes));
    }

    internal static Change[] Compare(AgentInput? before, AgentInput after, bool all)
    {
        var oldValues = before == null ? null : Values(before);
        var newValues = Values(after);
        var changes = new List<Change>();
        foreach (var (path, field) in Fields)
        {
            string Get(JsonObject? source)
            {
                var node = path.Split('.').Aggregate((JsonNode?)source, (n, key) => n?[key]);
                return node is JsonArray list ? string.Join("\n", list.Select(item => item!.ToString())) : node?.ToString() ?? "";
            }
            string old = Get(oldValues), next = Get(newValues);
            if (all || old != next) changes.Add(new(field.Label, old, next));
        }
        return changes.ToArray();
    }

    private static AgentInput? Apply(Agent working, JsonElement patch)
    {
        var input = AgentSettingsPatch.Apply(AgentService.ToInput(working), patch);
        input.Name = input.Name.Trim();
        input.Description = input.Description?.Trim();
        input.PinnedModelId = input.PinnedModelId?.Trim();
        if (AgentService.Validate(input, out var origins, out var allowed).Count != 0) return null;
        input.Origins = origins.Order().ToList();
        input.AllowedModelFamilies = allowed;
        input.WebSearchDomains = input.WebSearchDomainMode == "None" ? [] :
            AgentService.NormalizeDomains(input.WebSearchDomains, out _);
        return input;
    }

    internal async Task<IResult> SaveAsync(BlabboDbContext db, AgentDraftService drafts, string user,
        TimeProvider clock, IServiceProvider services, CancellationToken ct, Guid help)
    {
        var id = Card.AgentId;
        if (Shared?.Probe is { } probe)
        {
            if (!await db.Accounts.AnyAsync(a => a.Id == Owner && a.OwnerUserId == user && a.Status == "Active", ct))
                return Results.StatusCode(403);
            return await probe.RunAsync(this, db, services.GetRequiredService<Blabbo.Core.Mcp.IConnectionService>(), user, clock, ct);
        }
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (Creation == null && Shared == null && (Hosted == null || GuidedStep != null) && db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Agent WITH (UPDLOCK) WHERE Id={id} AND AccountId={Owner}", ct);
        if (!await db.Accounts.AnyAsync(a => a.Id == Owner && a.OwnerUserId == user && a.Status == "Active", ct))
            return Results.StatusCode(403);
        HelpWorkflow? guided = null;
        if (GuidedStep != null)
        {
            guided = await db.HelpWorkflows.Include(x => x.Steps).SingleOrDefaultAsync(x =>
                x.AccountId == Owner && x.AgentId == id && x.Version == GuidedVersion, ct);
            if (guided == null || !HelpPlans.Matches(GuidedStep, this)) return Results.StatusCode(412);
            if (Creation == null)
            {
                // Automatic checkpoints can change independently of the checklist version.
                var selected = await db.Agents.AsNoTracking().Include(a => a.Origins).SingleOrDefaultAsync(a =>
                    a.Id == id && a.AccountId == Owner && a.DeletedUtc == null && a.DraftOfId == null, ct);
                if (selected == null) return Results.StatusCode(412);
                var current = selected.HasPublished ? await drafts.FindAsync(Owner, id, ct) : selected;
                if (GuidedStamp != null && GuidedStamp != await HelpPlans.StampAsync(db, selected, current,
                    services.GetRequiredService<KnowledgeOptions>(), ct)) return Results.StatusCode(412);
                var steps = await HelpPlans.StepsAsync(db, selected, current, guided,
                    services.GetRequiredService<KnowledgeAssignments>(),
                    services.GetRequiredService<KnowledgeOptions>().Allows(Owner) && id != help, ct);
                var next = steps.FirstOrDefault(s => s.State is "blocked" or "pending");
                if (next == null || next.Kind != GuidedStep || next.Automatic && next.State == "blocked")
                    return Results.StatusCode(412);
            }
        }
        if (Hosted != null)
        {
            var result = await Hosted.ApplyAsync(this, db, services.GetRequiredService<HostedIntegrationService>(), help, user, clock, ct);
            if (result == null) return Results.StatusCode(412);
            await tx.CommitAsync(ct);
            return result;
        }
        if (Shared != null)
        {
            if (Card.Expires <= clock.GetUtcNow()) return Results.StatusCode(412);
            try
            {
                var saved = await Shared.ApplyAsync(Owner, help, services, ct);
                if (saved == null) return Results.StatusCode(412);
                db.ManagementEvents.Add(new ManagementEvent { AccountId = Owner, ActorId = user, ResourceId = saved.Value.Id,
                    CreatedUtc = clock.GetUtcNow().UtcDateTime, Operation = saved.Value.Operation, RequestId = Card.Id });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { saved = true, resourceId = saved.Value.Id, page = saved.Value.Page });
            }
            catch (DbUpdateConcurrencyException) { return Results.StatusCode(412); }
        }
        if (Creation != null)
        {
            if (Card.Expires <= clock.GetUtcNow()) return Results.StatusCode(412);
            var plan = await db.HelpWorkflows.SingleOrDefaultAsync(x => x.AccountId == Owner && x.AgentId == Guid.Empty, ct);
            if (plan?.Version != NewPlanVersion) return Results.StatusCode(412);
            var created = await Creation.ApplyAsync(db, Owner, drafts, services, ct);
            if (created == null) return Results.StatusCode(412);
            if (plan != null)
            {
                plan.AgentId = created.Value;
                plan.Version = Guid.NewGuid();
                plan.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
                db.HelpWorkflowEvents.Add(new() { WorkflowId = plan.Id, CreatedUtc = plan.UpdatedUtc, Action = "bind" });
            }
            db.ManagementEvents.Add(new ManagementEvent { AccountId = Owner, ActorId = user, ResourceId = created.Value,
                CreatedUtc = clock.GetUtcNow().UtcDateTime, Operation = "help.agent.create", RequestId = Card.Id });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new Created(created.Value));
        }
        var root = await db.Agents.AsNoTracking().Include(a => a.Origins).SingleOrDefaultAsync(a =>
            a.Id == id && a.AccountId == Owner && a.DeletedUtc == null && a.DraftOfId == null, ct);
        if (root == null) return Results.NotFound();
        var working = await drafts.FindAsync(Owner, id, ct) ?? root;
        if (Card.Expires <= clock.GetUtcNow() || Version != AgentDetail.VersionTag(working, root))
            return Results.StatusCode(412);

        if (Lifecycle != null)
        {
            var error = await Lifecycle.ApplyAsync(this, root, working, help, db, drafts, services, clock, ct);
            if (error != null) return error;
        }
        else if (Binding != null)
        {
            var catalog = await BindingProposal.LoadAsync(db, working, ct);
            if (catalog.Stamp() != Binding.Stamp) return Results.StatusCode(412);
            var errors = await Blabbo.Web.Services.ManagementBindings.SaveSelectionAsync(services, Owner, id,
                working.ConcurrencyStamp, Binding.Next, ct, Binding.Kind);
            if (errors.Count != 0) return Results.UnprocessableEntity(new { message = errors[0] });
        }
        else if (Knowledge != null)
        {
            try { await Knowledge.ApplyAsync(db, working, id, services, ct); }
            catch (DbUpdateConcurrencyException) { return Results.StatusCode(412); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (KnowledgeInputException ex) { return Results.UnprocessableEntity(new { message = ex.Message }); }
        }
        else
        {
            var input = Apply(working, Patch);
            if (input == null || !Compare(AgentService.ToInput(working), input, false).SequenceEqual(Card.Changes))
                return Results.StatusCode(412);
            var result = await drafts.SaveAsync(Owner, id, input, ct, user);
            if (!result.Success) return Results.StatusCode(result.Conflict ? 412 : 422);
        }
        // A successful reviewed edit and its manual checkpoint commit together.
        // Measured steps are always recomputed from saved state on the next read.
        if (guided != null && GuidedStep is "appearance" or "instructions" or "model" or "tools")
        {
            var step = guided.Steps.Single(s => s.Kind == GuidedStep);
            step.State = "done";
            guided.Version = Guid.NewGuid();
            guided.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            db.HelpWorkflowEvents.Add(new() { WorkflowId = guided.Id, Kind = step.Kind, Action = "done", CreatedUtc = guided.UpdatedUtc });
        }
        db.ManagementEvents.Add(new ManagementEvent { AccountId = Owner, ActorId = user, ResourceId = id,
            CreatedUtc = clock.GetUtcNow().UtcDateTime, Operation = Lifecycle != null ? $"help.agent.{Lifecycle.Action}" : Binding != null ? $"help.binding.{Binding.Kind}.{Binding.Action}" :
                Knowledge == null ? "help.draft.approved" : $"help.knowledge.{Knowledge.Action}", RequestId = Card.Id });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (Lifecycle != null)
            return Results.Ok(new { saved = true, name = Lifecycle.Action == "publish" ? working.Name : root.Name,
                enabled = Lifecycle.Action == "publish" ? root.Status == "Enabled" : Lifecycle.Action == "enable" });
        return Results.Ok(new { saved = true });
    }
}
