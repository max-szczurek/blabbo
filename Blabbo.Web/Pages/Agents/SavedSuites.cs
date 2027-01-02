using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

public record SuiteItem(Guid Id, int Turns, string Status = "Waiting", int Started = 0);
public record SuiteReview(string[] Names, int Turns, int Remaining, int Searches, int Available,
    ComparisonPrice Price, string? Problem, string Ticket, string Scope);
public record SuiteStatus(Guid Id, string State, bool Active, bool Stale, SuiteItem[] Items)
{
    public string Summary => $"{State} · {Items.Count(i => i.Status is "Passed" or "Review" or "Failed")}/{Items.Length} complete · " +
        $"{Items.Count(i => i.Status == "Passed")} passed · {Items.Count(i => i.Status == "Review")} review · " +
        $"{Items.Count(i => i.Status == "Failed")} failed" + (Stale ? " · Stale" : "");
}

public sealed class SavedSuites(BlabboDbContext db, SavedReplay replay, IAgentService agents,
    AgentDraftService drafts, KnowledgeOptions options, DiagnosticWriter writer, IConfiguration config,
    IDataProtectionProvider protection, ILogger<SavedSuites> logger)
{
    private record Ticket(Guid Id, Guid Account, Guid Agent, Guid[] Tests, string Snapshot, string Scope);
    internal record Client(string Origin, string? Ip, string? Model, string Pricing);
    private record Approval(Guid Id, string Scope);
    private readonly ITimeLimitedDataProtector single = protection.CreateProtector("Blabbo.Comparison.v1").ToTimeLimitedDataProtector();
    internal string Issue(string scope) => single.Protect(JsonSerializer.Serialize(new Approval(Guid.NewGuid(), scope)), TimeSpan.FromMinutes(10));

    internal async Task<bool> ClaimAsync(string? token, string scope, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token)) return false;
        Approval? approval;
        try { approval = JsonSerializer.Deserialize<Approval>(single.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return false; }
        if (approval == null || approval.Scope != scope) return false;
        try
        {
            return await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT dbo.ComparisonReceipt(Id)
                SELECT {approval.Id} WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.ComparisonReceipt WITH (UPDLOCK, HOLDLOCK) WHERE Id = {approval.Id})
                """, ct) == 1;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return false; }
    }
    private readonly ITimeLimitedDataProtector tickets = protection.CreateProtector("Blabbo.Suite.review.v1").ToTimeLimitedDataProtector();
    private IDataProtector ClientKey(Guid id) => protection.CreateProtector("Blabbo.Suite.client.v1", id.ToString());
    internal Client ReadClient(SuiteRun run) =>
        JsonSerializer.Deserialize<Client>(ClientKey(run.Id).Unprotect(run.ProtectedClient!))!;

    public bool Enabled(Guid account, Guid agent) => config.GetValue("Blabbo:Suites:Enabled", true)
        && (config["Blabbo:Suites:AgentIds"] ?? "").Split(',').Any(x => Guid.TryParse(x, out var key) && key == agent)
        && writer.Enabled && options.Allows(account);

    private static IQueryable<KnowledgeLibrary> Libraries(BlabboDbContext db, Agent target) =>
        db.KnowledgeLibraries.AsNoTracking().Where(l => l.AccountId == target.AccountId &&
            db.AgentKnowledgeLibraries.Any(a => a.AgentId == target.Id && a.AccountId == l.AccountId && a.LibraryId == l.Id));

    public Task<string> FingerprintAsync(Agent target, CancellationToken ct) =>
        FingerprintAsync(db, target, options, ct);

    internal static async Task<string> FingerprintAsync(BlabboDbContext db, Agent target, KnowledgeOptions options, CancellationToken ct)
    {
        var versions = await Libraries(db, target).OrderBy(l => l.Id).Select(l => new
        {
            l.Id, l.SourceSetVersion, l.State, l.SyncRequestId, l.LastSuccessfulSyncUtc,
            Sources = l.Sources.OrderBy(s => s.Id).Select(s => new
            {
                s.Id, s.ApprovalVersion, s.CompletedSyncRequestId, s.LastSuccessfulSyncUtc,
                s.DocumentState, s.SyncQueued, s.DataSourceId
            }).ToArray()
        }).ToListAsync(ct);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { target.Id, target.ConcurrencyStamp, versions, options.ConversationMemory })));
    }

    internal async Task<Agent?> TargetAsync(Guid account, Guid agent, CancellationToken ct) =>
        await agents.GetAsync(account, agent, ct) is { } root ? await drafts.FindAsync(account, agent, ct) ?? root : null;

    public async Task<SuiteStatus?> LatestAsync(Guid account, Guid agent, string? snapshot, CancellationToken ct)
    {
        try
        {
            var row = await db.SuiteRuns.AsNoTracking().Where(r => r.AccountId == account && r.AgentId == agent)
                .OrderByDescending(r => r.Active).ThenByDescending(r => r.CreatedUtc).FirstOrDefaultAsync(ct);
            if (row == null) return null;
            if (snapshot == null && await TargetAsync(account, agent, ct) is { } target)
                snapshot = await FingerprintAsync(target, ct);
            return new(row.Id, row.CancelRequested && row.Active ? "Stopping" : row.State, row.Active,
                row.Snapshot != snapshot, JsonSerializer.Deserialize<SuiteItem[]>(row.Progress)!);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Test summary unavailable ({Reason})", ex.GetType().Name);
            return null;
        }
    }

    public async Task<SuiteReview?> ReviewAsync(Agent target, Guid agent, Guid[]? ids, CancellationToken ct)
    {
        var account = target.AccountId;
        if (!Enabled(account, agent)) return null;
        var rows = await db.RegressionCases.AsNoTracking().Where(x => x.AccountId == account && x.AgentId == agent)
            .OrderByDescending(x => x.CreatedUtc).ThenBy(x => x.Id).WithoutEvidence().ToListAsync(ct);
        if (ids != null) rows.RemoveAll(x => !ids.Contains(x.Id));
        if (rows.Count is 0 or > 100 || ids != null && rows.Count != ids.Length) return null;
        var tests = new List<ReplayDefinition>();
        foreach (var row in rows)
        {
            if (replay.Read<ReplayDefinition>(row, row.ProtectedDefinition) is not { } test) return null;
            tests.Add(test);
        }
        var steps = tests.SelectMany(x => x.Steps).ToArray();
        var limits = AgentLimits.FromJson(target.LimitsJson);
        var day = DateTime.UtcNow.Date;
        var date = DateOnly.FromDateTime(day);
        var turns = await db.UsageDailies.Where(x => x.AccountId == account && x.AgentId == target.Id && x.DateUtc == date)
            .Select(x => x.Turns).SingleOrDefaultAsync(ct);
        var remaining = Math.Max(0, limits.TurnsPerDay - turns);
        var libraries = await Libraries(db, target).Include(l => l.Sources).ToListAsync(ct);
        var keys = libraries.Select(x => x.Id).ToArray();
        var used = await db.KnowledgeLibraryUsage.Where(x => x.AccountId == account && keys.Contains(x.LibraryId)
            && x.DayUtc == day).MaxAsync(x => (int?)x.Requests, ct) ?? 0;
        var shared = await db.Database.SqlQuery<int>(
            $"SELECT Requests AS [Value] FROM dbo.KnowledgeRetrievalDaily WHERE DayUtc = {date}").SingleOrDefaultAsync(ct);
        var searches = steps.Length * keys.Length;
        var available = Math.Max(0, Math.Min(options.MaxDailyRetrievals - shared,
            (KnowledgeLibraries.SearchesPerLibraryPerDay - used) * keys.Length));
        string? problem = null;
        if (libraries.Count == 0 || libraries.Any(l => l.State != "Ready" || l.Sources.Count == 0) ||
            tests.SelectMany(x => x.Required).Except(libraries.SelectMany(l => l.Sources).Select(s => s.Id)).Any())
            problem = "Check that the assigned libraries are ready and all required sources are present.";
        else if (!options.ConversationMemory && tests.Any(t => t.Steps.Length > 1))
            problem = "Multi-turn replay requires conversation memory.";
        else if (steps.Length > remaining || searches > available || steps.Length > limits.TurnsPerIpPerHour ||
            tests.Any(t => t.Steps.Length > limits.TurnsPerSessionPerHour) || steps.Any(s => s.Question.Length > limits.MaxMessageChars))
            problem = "These tests exceed the available budget or message limits. Select fewer or shorter tests.";
        var snapshot = await FingerprintAsync(target, ct);
        var price = await ComparisonPrice.ReviewAsync(db, target, rows.Select((row,i) =>
            (tests[i], replay.Read<ReplayResult>(row, row.ProtectedResult))), snapshot, writer.Days, ct);
        var scope = ComparisonPrice.Hash(new { price.Binding, Definitions = rows.Select(r => r.ProtectedDefinition) });
        var ticket = new Ticket(Guid.CreateVersion7(), account, agent, rows.Select(x => x.Id).ToArray(), snapshot, scope);
        return new(tests.Select(t => t.Name).ToArray(), steps.Length, remaining, searches, available,
            price, problem, tickets.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(10)), scope);
    }

    public async Task<bool> StartAsync(Agent target, Guid agent, string token, HttpContext http, CancellationToken ct)
    {
        Ticket ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(tickets.Unprotect(token))!; }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) { return false; }
        if (ticket.Account != target.AccountId || ticket.Agent != agent ||
            ticket.Snapshot != await FingerprintAsync(target, ct) ||
            await ReviewAsync(target, agent, ticket.Tests, ct) is not { Problem: null } review || review.Scope != ticket.Scope) return false;

        var rows = await db.RegressionCases.AsNoTracking().Where(x => x.AccountId == ticket.Account && x.AgentId == agent)
            .WithoutEvidence().ToDictionaryAsync(x => x.Id, ct);
        var items = new List<SuiteItem>();
        foreach (var key in ticket.Tests)
        {
            if (!rows.TryGetValue(key, out var row) || replay.Read<ReplayDefinition>(row, row.ProtectedDefinition) is not { } test)
                return false;
            items.Add(new(key, test.Steps.Length));
        }
        var client = new Client($"{http.Request.Scheme}://{http.Request.Host}", http.Connection.RemoteIpAddress?.ToString(), review.Price.Model, ComparisonPrice.Version);
        db.SuiteRuns.Add(new() { Id = ticket.Id, AgentId = agent, AccountId = ticket.Account, Snapshot = ticket.Snapshot,
            Progress = JsonSerializer.Serialize(items), ProtectedClient = ClientKey(ticket.Id).Protect(JsonSerializer.Serialize(client)) });
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 }) { return false; }
    }
}
