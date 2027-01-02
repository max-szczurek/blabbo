using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Web.Pages.Agents;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

internal static partial class HelpPlans
{
    internal sealed record TestReview(Guid Id, Guid Owner, Guid Agent, Guid Version, string Kind,
        Guid TestId, ReplayDefinition Definition, string Stamp, DateTime Expires, string? PriceBinding);

    // Only one synthetic turn. Conversation-derived tests and batches stay in the full test editor.
    private static async Task<IResult> TestAsync(HttpContext ctx, BlabboDbContext db, HelpSessions.Entry entry,
        Agent root, Agent? draft, HelpWorkflow plan, PlanRequest body, KnowledgeAssignments assignments,
        DateTime now, CancellationToken ct)
    {
        var services = ctx.RequestServices;
        var options = services.GetRequiredService<KnowledgeOptions>();
        var replay = services.GetRequiredService<SavedReplay>();
        var owner = root.AccountId;
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == owner && a.Status == "Active", ct);
        if (account == null) return Results.Conflict();
        var target = draft ?? root;
        var cases = db.RegressionCases.AsNoTracking().Where(t => t.AccountId == owner && t.AgentId == root.Id);
        var current = (await StepsAsync(db, root, draft, plan, assignments, true, ct))
            .FirstOrDefault(s => s.State is "blocked" or "pending")?.Kind;
        if (current is not ("sample" or "compare") || !ImprovementsEnabled(ctx) ||
            !options.Allows(owner) || !services.GetRequiredService<DiagnosticWriter>().Enabled)
            return Results.Conflict();

        async Task<bool> Ready()
        {
            var libraries = await db.KnowledgeLibraries.AsNoTracking().Where(l => l.AccountId == owner &&
                db.AgentKnowledgeLibraries.Any(a => a.AgentId == target.Id && a.AccountId == owner && a.LibraryId == l.Id))
                .Include(l => l.Sources).ToListAsync(ct);
            return libraries.Count > 0 && libraries.All(l => l.State == "Ready" && l.Sources.Count > 0 &&
                l.Sources.All(s => s.AccountId == owner && KnowledgeVisitorAccess.CanApprove(l, s)));
        }
        ReplayDefinition? Read(RegressionCase row) =>
            replay.Read<ReplayDefinition>(row, row.ProtectedDefinition) is
                { Steps.Length: 1, Required.Length: 0, Phrase: null } test && test.Conversation == Guid.Empty ? test : null;

        if (body.Action == "samples" && current == "compare")
        {
            var rows = await cases.OrderByDescending(t => t.CreatedUtc).Take(100).WithoutEvidence().ToListAsync(ct);
            return Results.Ok(new { tests = rows.Select(t => new { t.Id, name = Read(t)?.Name }).Where(t => t.name != null) });
        }

        async Task<ComparisonPrice?> Quote(ReplayDefinition definition, Guid key)
        {
            var row = await cases.Where(t => t.Id == key).WithoutEvidence().SingleOrDefaultAsync(ct);
            if (row == null) return null;
            var previous = replay.Read<ReplayResult>(row, row.ProtectedResult);
            var stamp = await SavedSuites.FingerprintAsync(db, target, options, ct);
            return await ComparisonPrice.ReviewAsync(db, target, [(definition, previous)], stamp,
                services.GetRequiredService<DiagnosticWriter>().Days, ct);
        }

        if (body.Action == "testReview" && body.Approve == null)
        {
            ReplayDefinition definition;
            var id = Guid.CreateVersion7();
            if (current == "sample" && body.Test is { } input && body.ReviewId == null &&
                ValidGoal(input.Name) && input.Name.Length <= 100 && ValidGoal(input.Question) &&
                input.Expect is "cited" or "abstain")
                definition = new(input.Name.Trim(), Guid.Empty, [new(Guid.NewGuid(), input.Question.Trim(), null)], input.Expect, null, []);
            else if (current == "compare" && body.Test == null &&
                await cases.SingleOrDefaultAsync(t => t.Id == body.ReviewId, ct) is { } row && Read(row) is { } saved)
            {
                if (!await Ready()) return Results.UnprocessableEntity();
                id = row.Id;
                definition = saved;
            }
            else return Results.BadRequest();
            var estimate = current == "compare" ? await Quote(definition, id) : null;
            if (current == "compare" && estimate == null) return Results.Conflict();
            var review = new TestReview(Guid.NewGuid(), owner, root.Id, plan.Version, current, id, definition,
                await StampAsync(db, root, draft, options, ct), now.AddMinutes(10), estimate?.Binding);
            Interlocked.Exchange(ref entry.Test, review);
            return Results.Ok(new { review.Id, review.Expires, definition.Name, definition.Expect, cost = estimate?.Summary, basis = estimate?.Detail,
                question = definition.Steps[0].Question, paid = current == "compare", model = target.DefaultModelFamily,
                configuration = draft == null ? "published configuration" : "private draft" });
        }

        if (body.Action != "testDecision" || body.Approve == null || body.Test != null ||
            entry.Test is not { } ticket || ticket.Id != body.ReviewId || ticket.Agent != root.Id ||
            ticket.Owner != owner || ticket.Version != plan.Version || ticket.Kind != current ||
            ticket.Expires <= now || !ReferenceEquals(Interlocked.CompareExchange(ref entry.Test, null, ticket), ticket))
            return Results.Conflict();
        if (body.Approve == false) return Results.Ok(new { declined = true });
        if (ticket.Stamp != await StampAsync(db, root, draft, options, ct)) return Results.Conflict();
        if (current == "sample")
        {
            if (await cases.CountAsync(ct) >= 100) return Results.UnprocessableEntity();
            var row = new RegressionCase { Id = ticket.TestId, AccountId = owner, AgentId = root.Id };
            row.ProtectedDefinition = replay.Protect(row, ticket.Definition);
            db.RegressionCases.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { saved = true, row.Id });
        }

        async Task<bool> Current()
        {
            var live = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.AccountId == owner &&
                a.Id == root.Id && a.DeletedUtc == null && a.DraftOfId == null, ct);
            if (live == null || !ImprovementsEnabled(ctx) || !options.Allows(owner) ||
                !await db.Accounts.AnyAsync(a => a.Id == owner && a.Status == "Active" && a.OwnerUserId == account.OwnerUserId, ct) ||
                !await db.HelpWorkflows.AnyAsync(p => p.AgentId == root.Id && p.AccountId == owner && p.Version == ticket.Version, ct) ||
                !await cases.AnyAsync(t => t.Id == ticket.TestId, ct)) return false;
            var revision = live.HasPublished ? await db.Agents.AsNoTracking().SingleOrDefaultAsync(a =>
                a.AccountId == owner && a.DraftOfId == root.Id && a.DeletedUtc == null, ct) : live;
            return ticket.Stamp == await StampAsync(db, live, revision, options, ct) && await Ready();
        }
        var price = await Quote(ticket.Definition, ticket.TestId);
        if (price == null || price.Binding != ticket.PriceBinding) return Results.Conflict();
        var snapshot = await SavedSuites.FingerprintAsync(db, target, options, ct);
        if (!await Current()) return Results.Conflict();
        ReplayOutcome outcome;
        try
        {
            outcome = await replay.RunAsync(ticket.Definition, account, target, $"{ctx.Request.Scheme}://{ctx.Request.Host}",
                ctx.Connection.RemoteIpAddress?.ToString(), ct, async _ =>
                {
                    if (!await Current()) throw new StaleTestException();
                }, price.Model);
        }
        catch (StaleTestException) { return Results.Conflict(); }
        if (outcome.Result == null) return Results.UnprocessableEntity();
        if (!await Current() || snapshot != await SavedSuites.FingerprintAsync(db, target, options, ct))
            return Results.Conflict();
        var result = outcome.Result with { Snapshot = snapshot, UsageSummary = ComparisonPrice.Usage(outcome.Result.Metrics, price) };
        var stored = new RegressionCase { Id = ticket.TestId, AccountId = owner, AgentId = root.Id };
        if (!await replay.SaveResultAsync(stored, result, outcome.Answers, ct)) return Results.Conflict();
        var answer = outcome.Answers.LastOrDefault();
        return Results.Ok(new { result.Status, result.Failures, result.Changes, result.UsageSummary, stored.Id,
            answer = answer?.DisplayText, citations = answer?.Sources.Select(ReplayCitation.Public) });
    }

    private sealed class StaleTestException : Exception;
}
