using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Pages.Agents;

// Same historical benchmark as the response inspector. Never fetch a catalog or decrypt a provider key here.
public sealed record ComparisonPrice(string? Model, int Turns, int Searches, decimal? Low, decimal? High,
    int Priced, int Observed, string Basis)
{
    public const string Version = "haiku-5.5-benchmark-v1";
    public static string Usd(decimal value) => value is > 0 and < .000001m ? "< USD 0.000001" :
        "USD " + value.ToString("F6", CultureInfo.InvariantCulture);
    public string? History { get; init; }
    public string? Family { get; init; }
    public static string Usage(ReplayMetrics[] metrics, ComparisonPrice? reviewed = null)
    {
        var model = metrics.All(m => m.ModelCost != null) ? metrics.Sum(m => m.ModelCost) : null;
        var searches = metrics.Sum(m => m.Searches ?? 0);
        var compared = "";
        if (model is decimal amount && reviewed?.Low is decimal low && reviewed.High is decimal high)
            compared = amount < low ? $" ({Usd(low-amount)} below estimate)" :
                amount > high ? $" ({Usd(amount-high)} above estimate)" : " (within estimate)";
        var retrieval = metrics.All(m => m.Searches != null)
            ? $"{Usd(searches * TracePanel.SearchRate)} ({searches} {(searches == 1 ? "search" : "searches")}" +
              (reviewed == null ? ")" : $" of up to {reviewed.Searches})") : "unknown";
        return $"Recorded usage at benchmark rates · model {(model.HasValue ? Usd(model.Value) : "unknown")}{compared} · retrieval {retrieval}.";
    }

    public string Summary => $"Model · {Model ?? $"{Family ?? "unknown"} (model ID unconfirmed)"} · " +
        (Low is decimal low && High is decimal high ? low == high ? Usd(low) : $"{Usd(low)} – {Usd(high)}" :
            "unknown (no comparable priced usage)") +
        $" for {Turns} {(Turns == 1 ? "turn" : "turns")}. " +
        $"Knowledge retrieval · up to {Searches} {(Searches == 1 ? "search" : "searches")} ({Usd(Searches * TracePanel.SearchRate)} at full use).";
    public string Detail => $"Historical benchmark · {Priced} of {Observed} {Basis} priced. " +
        (Priced > 1 ? "Observed per-turn range scaled to this run. " :
         Priced == 1 ? "One observation scaled to this run. " : "") +
        $"USD {TracePanel.SearchRate.ToString(CultureInfo.InvariantCulture)} per search attempt. Excludes storage and infrastructure. Actual charges may differ." + History;

    public static ComparisonPrice Estimate(string? model, int turns, int libraries, IEnumerable<ReplayMetrics?> sample, string basis)
    {
        var rows = sample.ToArray();
        var values = rows.Where(m => model == "claude-haiku-5-5" && m?.Model == model &&
            m.Pricing == Version && m.ModelCost is >= 0).Select(m => m!.ModelCost).ToArray();
        return new(model, turns, turns * libraries, values.Min() * turns, values.Max() * turns, values.Length, rows.Length, basis);
    }

    internal static string Hash(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static async Task<string?> ModelAsync(BlabboDbContext db, Agent target, CancellationToken ct)
    {
        var json = await (from c in db.ProviderCredentials
            join s in db.ModelCatalogSnapshots on c.Id equals s.ProviderCredentialId
            where c.AccountId == target.AccountId && c.Provider == "Anthropic" && c.Status == "Valid" && c.ReplacedUtc == null
            select s.ModelsJson).FirstOrDefaultAsync(ct);
        if (json == null) return null;
        try
        {
            var models = JsonSerializer.Deserialize<ModelInfoDto[]>(json, JsonSerializerOptions.Web);
            if (models == null || models.Any(m => m?.Id == null)) return null;
            var families = ModelResolver.ResolveFamilies(models, DateTimeOffset.UtcNow);
            return ChatTurnService.ResolveModel(target, null, new CatalogView(true, null, true, null, families, models))?.ModelId;
        }
        catch (JsonException) { return null; }
    }

    internal static async Task<ComparisonPrice> ReviewAsync(BlabboDbContext db, Agent target,
        IEnumerable<(ReplayDefinition Test, ReplayResult? Last)> cases, string snapshot, int days, CancellationToken ct)
    {
        var model = await ModelAsync(db, target, ct);
        var libraries = await db.AgentKnowledgeLibraries.CountAsync(x => x.AccountId == target.AccountId && x.AgentId == target.Id, ct);
        var selected = cases.ToArray();
        var last = selected.Length == 1 ? selected[0].Last : null;
        var historical = last is { Metrics.Length: > 0 } && last.Metrics.All(m => m.Cost.HasValue)
            ? $" Last run · {Usd(last.Metrics.Sum(m => m.Cost!.Value))} estimated including searches." : null;
        var steps = selected.SelectMany(pair => pair.Test.Steps.Select((step, i) =>
            pair.Last?.Snapshot == snapshot ? pair.Last.Metrics.ElementAtOrDefault(i) ?? step.Baseline : step.Baseline)).ToArray();
        var estimate = Estimate(model, steps.Length, libraries, steps, "test turns") with { History = historical, Family = target.DefaultModelFamily };
        if (estimate.Priced > 0 || model != "claude-haiku-5-5") return estimate;

        var root = target.DraftOfId ?? target.Id;
        var since = DateTime.UtcNow.AddDays(-days);
        var revision = Convert.ToHexString(target.ConcurrencyStamp);
        var rows = await db.TurnDiagnostics.AsNoTracking().Where(t => t.AccountId == target.AccountId &&
            t.AgentId == root && t.CreatedUtc >= since && (t.ConversationId == null ||
            db.Conversations.Any(c => c.Id == t.ConversationId && c.AccountId == target.AccountId &&
                c.AgentId == target.Id && c.DeletedUtc == null)))
            .OrderByDescending(t => t.CreatedUtc).Take(50).Select(t => t.Payload).ToListAsync(ct);
        var similar = rows.Select(TraceReport.Read).OfType<TraceReport>()
            .Where(d => d.Revision == revision && d.Tools == 0 && d.Searches > 0 && d.Outcome is "grounded" or "no_evidence" or "uncited")
            .Select(ReplayMetrics.From).ToArray();
        return similar.Length == 0 ? estimate : Estimate(model, steps.Length, libraries, similar, "recent knowledge turns on this revision") with { History = historical };
    }

    public string Binding => Hash(new { Version, Model, Turns, Searches, Low, High, TracePanel.SearchRate });
}
