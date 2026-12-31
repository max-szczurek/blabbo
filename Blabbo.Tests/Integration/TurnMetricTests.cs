using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Integration;

[TestClass]
public class TurnMetricTests
{
    [TestMethod]
    public async Task PilotOnlyWriterDrainsDuringShutdownAndRestarts()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        var pilot = new Agent { AccountId = a.AccountId, Name = "Site Help" };
        var sibling = new Agent { AccountId = a.AccountId, Name = "Other" };
        a.Db.Agents.AddRange(pilot, sibling);
        await a.Db.SaveChangesAsync();
        var config = new ConfigurationManager();
        await using var services = new ServiceCollection().AddScoped(_ => new BlabboDbContext(AccountHarness.Options()))
            .BuildServiceProvider();
        TurnMetricWriter Writer() => new(services.GetRequiredService<IServiceScopeFactory>(), config,
            NullLogger<TurnMetricWriter>.Instance);
        using var off = Writer();
        Assert.IsFalse(off.Collect(pilot.Id));
        config["Blabbo:Metrics:AgentIds"] = pilot.Id.ToString();
        config["Blabbo:Help:AgentId"] = pilot.Id.ToString();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int i = 0; i < 2; i++)
        {
            using var writer = Writer();
            await writer.StartAsync(timeout.Token);
            Assert.IsNull(TurnSample.Start(writer, TimeProvider.System, sibling, "widget", "visitor"));
            var sample = TurnSample.Start(writer, TimeProvider.System, pilot, "widget", "visitor")!;
            sample.Accepted();
            sample.Finish("answered");
            await writer.StopAsync(timeout.Token);
        }
        Assert.AreEqual(2L, await a.Db.Database.SqlQuery<long>($"""
            SELECT SUM(Accepted) AS [Value] FROM dbo.TurnMetricDaily
            WHERE RootId={pilot.Id} AND AccountId={a.AccountId} AND Traffic='help'
            """).SingleAsync());
    }

    [TestMethod]
    public async Task ConcurrentRedeliveryReconcilesAndDeletionCannotResurrectMeasurements()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        await using var b = await AccountHarness.StartAsync();
        var agent = new Agent { AccountId = a.AccountId, Name = "Measured" };
        var sibling = new Agent { AccountId = a.AccountId, Name = "Sibling" };
        a.Db.Agents.AddRange(agent, sibling);
        await a.Db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        var usage = new UsageService(a.Db, TimeProvider.System);
        Assert.IsTrue(await usage.TryReserveTurnAsync(a.AccountId, agent.Id, 1));
        await usage.AddTokensAsync(agent.Id, 21, 8, 0, 0);
        await usage.RecordRejectedAsync(a.AccountId, agent.Id);
        var row = new TurnMeasurement(Guid.NewGuid(), a.AccountId, agent.Id, agent.Id,
            Convert.ToHexString(agent.ConcurrencyStamp), now, now.Date, "widget", "visitor",
            "answered", 1, 0, 2, 1, 21, 8, 250, 2000);
        var blocked = row with { RequestId = Guid.NewGuid(), Accepted = 0, Outcome = "daily_limit",
            QuotaRejected = 1, Calls = 0, Retries = 0, InputTokens = 0, OutputTokens = 0, FirstBucket = -1 };
        async Task<long> Gap() => await a.Db.Database.SqlQuery<long>($"""
            SELECT ABS(TurnGap)+ABS(InputGap)+ABS(OutputGap)+ABS(RejectionGap) AS [Value]
            FROM dbo.TurnMetricCoverage WHERE AccountId={a.AccountId} AND RootId={agent.Id} AND DateUtc={now.Date}
            """).SingleAsync();
        Assert.AreEqual(31L, await Gap());
        async Task Deliver()
        {
            await using var db = new BlabboDbContext(AccountHarness.Options());
            await TurnMetricWriter.WriteAsync(db, [row, row, blocked,
                row with { RequestId = Guid.NewGuid(), AccountId = b.AccountId },
                row with { RequestId = Guid.NewGuid(), RootId = sibling.Id },
                row with { RequestId = Guid.NewGuid(), StartedUtc = now.AddDays(-3) }], default);
        }
        await Task.WhenAll(Deliver(), Deliver());
        await Deliver();
        Assert.AreEqual(0L, await Gap());
        var batch = Enumerable.Range(0, 128).Select(_ => row with { RequestId = Guid.NewGuid(),
            AgentId = sibling.Id, RootId = sibling.Id }).ToArray();
        await TurnMetricWriter.WriteAsync(a.Db, batch, default);
        await TurnMetricWriter.WriteAsync(a.Db, [row with { RequestId = Guid.NewGuid(), AgentId = sibling.Id,
            RootId = sibling.Id }], default);
        async Task<long> Count(Guid root) => await a.Db.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(Requests),0) AS [Value] FROM dbo.TurnMetricDaily
            WHERE AccountId={a.AccountId} AND RootId={root}
            """).SingleAsync();
        Assert.AreEqual(2L, await Count(agent.Id));
        Assert.AreEqual(129L, await Count(sibling.Id));
        Assert.IsTrue(await new AgentService(a.Db, TimeProvider.System).DeleteAsync(a.AccountId, agent.Id));
        await Deliver();
        Assert.AreEqual(0L, await Count(agent.Id));
        Assert.AreEqual(129L, await Count(sibling.Id));
    }
}
