using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class HelpHistoryTests
{
    [TestMethod]
    public async Task SqlHistoryFollowsAgentAndConsentLifetimes()
    {
        TestDb.RequireSql();
        await using var account = await AccountHarness.StartAsync();
        var db = account.Db;
        var consent = new HelpHistoryConsent
        {
            AccountId = account.AccountId,
            UserId = await db.Accounts.Where(x => x.Id == account.AccountId).Select(x => x.OwnerUserId).SingleAsync()
        };
        var first = new Agent { Name = "First", AccountId = account.AccountId };
        var sibling = new Agent { Name = "Second", AccountId = account.AccountId };
        var now = DateTime.UtcNow;
        HelpThread Thread(Agent agent) => new()
        {
            AgentId = agent.Id, ConsentId = consent.Id, UpdatedUtc = now,
            ExpiresUtc = now.AddDays(30), ProtectedTurns = new string('x', 8000)
        };
        var kept = Thread(sibling);
        db.AddRange(first, sibling, consent, Thread(first), kept);
        await db.SaveChangesAsync();

        var service = new AgentService(db, TimeProvider.System);
        Assert.IsTrue(await service.DeleteAsync(account.AccountId, first.Id));
        var chats = db.HelpThreads.AsNoTracking().Where(t => t.ConsentId == consent.Id);
        Assert.AreEqual(kept.Id, (await chats.SingleAsync()).Id);
        await db.HelpHistoryConsents.Where(c => c.Id == consent.Id).ExecuteDeleteAsync();
        Assert.IsFalse(await chats.AnyAsync());
        Assert.IsTrue(await db.Agents.AnyAsync(a => a.Id == sibling.Id && a.DeletedUtc == null));
    }
}
