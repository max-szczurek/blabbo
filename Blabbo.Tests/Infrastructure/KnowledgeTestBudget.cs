using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Infrastructure;

// Simulated searches use the real SQL ledger. Give each fixture its own unused
// date so repeated test runs neither spend nor depend on today's visitor quota.
internal sealed class KnowledgeTestBudget : TimeProvider, IAsyncDisposable
{
    private readonly BlabboDbContext db;
    private readonly DateTime day;

    private KnowledgeTestBudget(BlabboDbContext db, DateTime day) => (this.db, this.day) = (db, day);

    public static async Task<KnowledgeTestBudget> ReserveAsync(BlabboDbContext db)
    {
        var day = new DateTime(3000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(Random.Shared.Next(1000000));
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT dbo.KnowledgeRetrievalDaily (DayUtc, Requests) VALUES ({day}, 0)");
        return new(db, day);
    }

    public override DateTimeOffset GetUtcNow() => new(day);

    public void Configure(IServiceCollection services) =>
        services.AddScoped(sp => ActivatorUtilities.CreateInstance<KnowledgeLibraries>(sp, this));

    public async ValueTask DisposeAsync() =>
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.KnowledgeRetrievalDaily WHERE DayUtc = {day}");
}
