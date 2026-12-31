using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class CapacityTests
{
    [TestMethod]
    public async Task IncidentHistoryIsScopedAndSurvivesScannerRacesAndRestarts()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        await using var b = await AccountHarness.StartAsync();
        var pilot = new Agent { AccountId = a.AccountId, Name = "Pilot" };
        var other = new Agent { AccountId = b.AccountId, Name = "Control" };
        a.Db.AddRange(pilot, other);
        await a.Db.SaveChangesAsync();
        var config = new ConfigurationManager();
        config["AgentAlerts:ExpandedAgentIds"] = pilot.Id.ToString();
        await using var services = new ServiceCollection().AddScoped(_ => new BlabboDbContext(AccountHarness.Options()))
            .BuildServiceProvider();
        AgentAlerts Worker() => new(config, NullLogger<AgentAlerts>.Instance, TimeProvider.System,
            services.GetRequiredService<IServiceScopeFactory>());
        using var first = Worker();
        using var second = Worker();
        var start = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var daily = new AgentAlerts.Signal(pilot.Id, "daily-turns", 80, 100, 80, start);
        var race = await Task.WhenAll(first.Record([daily], default), second.Record([daily], default));
        Assert.AreEqual(1, race.Sum(r => r.Count));
        using var restart = Worker();
        Assert.IsEmpty(await restart.Record([daily, daily with { Utc = start.AddMinutes(1) }], default));
        var critical = daily with { Level = 100, Value = 100, Utc = start.AddMinutes(2) };
        var busy = new AgentAlerts.Signal(pilot.Id, "provider-busy", 1, 1, 100, start);
        await restart.Record([critical, critical, daily with { Agent = other.Id },
            daily with { Utc = start.AddDays(1) }, busy, busy with { Utc = start.AddMinutes(1) }], default);
        var recovered = busy with { Level = 0, Value = 0 };
        Assert.IsEmpty(await second.Record([recovered with { Utc = start.AddMinutes(5) }], default));
        Assert.HasCount(1, await second.Record([recovered with { Utc = start.AddMinutes(6) }], default));
        var all = a.Db.Set<AgentIncident>().AsNoTracking();
        var rows = await all.Where(i => i.AccountId == a.AccountId && i.AgentId == pilot.Id).ToListAsync();
        Assert.HasCount(4, rows);
        Assert.AreEqual(3L, rows.Where(i => i.Resource == "daily-turns").Sum(i => i.Occurrences));
        var incident = rows.Single(i => i.Resource == "provider-busy");
        Assert.AreEqual(2L, incident.Occurrences);
        Assert.AreEqual(start.UtcDateTime, incident.FirstUtc);
        Assert.AreEqual(start.AddMinutes(1).UtcDateTime, incident.LastUtc);
        Assert.AreEqual(start.AddMinutes(6).UtcDateTime, incident.RecoveredUtc);
        Assert.IsFalse(await all.AnyAsync(i => i.AccountId == b.AccountId));
        Assert.IsTrue(await new AgentService(a.Db, TimeProvider.System).DeleteAsync(a.AccountId, pilot.Id));
        Assert.IsFalse(await all.AnyAsync(i => i.AgentId == pilot.Id));
    }
}
