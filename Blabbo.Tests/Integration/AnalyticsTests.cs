using System.Net;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Pages.Agents;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Integration;

[TestClass]
public class AnalyticsTests
{
    [TestMethod]
    public void BoundsExcludeMissingTextAndBlockedRequests()
    {
        var empty = new AnalyticsSummary([]);
        Assert.AreEqual("—", empty.Rate);
        Assert.AreEqual("—", empty.Latency(true, 50));
        var summary = new AnalyticsSummary([
            new() { Accepted=10, Requests=10, FirstBucket=250, TotalBucket=1000, Outcome="grounded" },
            new() { Accepted=8, Requests=8, FirstBucket=500, TotalBucket=2000, Outcome="uncited" },
            new() { Accepted=2, Requests=2, FirstBucket=0, TotalBucket=0, Outcome="no_evidence" },
            new() { Accepted=3, Requests=3, FirstBucket=-1, TotalBucket=500, Outcome="clarify" },
            new() { Requests=100, Rejections=100, FirstBucket=-1, TotalBucket=100, Outcome="daily_limit" }
        ]);
        Assert.AreEqual("50%", summary.Rate);
        Assert.AreEqual("≤250 ms", summary.Latency(true,50));
        Assert.AreEqual(">120 s", summary.Latency(true,95));
        Assert.AreEqual("≤1 s", summary.Latency(false,50));
        Assert.AreEqual(100L, summary.Outcomes(true).Single().Count);
    }

    [TestMethod]
    public void SampleDoesNotExtrapolateMixedPricingOrCountExternalHistory()
    {
        var sample = new DiagnosticSample();
        var conversation = Guid.NewGuid();
        foreach (var model in new[]{"claude-haiku-5-5","other"})
            sample.Add(Guid.NewGuid(), conversation, new TraceReport
            {
                Calls = [new("answer", model, 100, 20, 0, 0, 0, true, null, null)]
            });
        sample.Add(Guid.NewGuid(), Guid.NewGuid(), new TraceReport { Mode="Host-managed" });
        Assert.AreEqual(1, sample.Conversations);
        Assert.AreEqual(3, sample.Count);
        Assert.AreEqual(1, sample.Priced);
        Assert.AreEqual(.00002m, sample.Cost);
    }

    [TestMethod]
    public async Task DashboardScopesFiltersRetentionAndAccess()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        await using var b = await AccountHarness.StartAsync();
        var agent = new Agent { AccountId=a.AccountId, Name="Dashboard" };
        var sibling = new Agent { AccountId=a.AccountId, Name="Empty" };
        a.Db.Agents.AddRange(agent,sibling);
        var trace = new TurnDiagnostic { Id=Guid.NewGuid(), AccountId=a.AccountId, AgentId=agent.Id,
            Payload="{}", CreatedUtc=DateTime.UtcNow.AddMinutes(-1), ProtectedKnowledge="PRIVATE_SOURCE" };
        a.Db.TurnDiagnostics.Add(trace);
        await a.Db.SaveChangesAsync();
        var secret = WebHelpers.NewSecret();
        await using var factory = WebHelpers.Factory(secret,a.Email,b.Email);
        var client = factory.NewClient();
        var path = $"/Agents/Analytics/{agent.Id}";
        Assert.AreEqual(HttpStatusCode.Redirect, (await client.GetAsync(path)).StatusCode);
        await WebHelpers.LoginAsync(client,a.Email,secret);
        StringAssert.Contains(await client.GetStringAsync("/"),path);
        foreach (var (surface, traffic, outcome, days, turns) in new[]{
            ("widget","visitor","grounded",0,3), ("managed","visitor","answered",0,5),
            ("host","visitor","uncited",0,2), ("widget","preview","clarify",0,11),
            ("widget","visitor","cancelled",8,17), ("widget","visitor","timeout",91,33) })
        {
            await a.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.TurnMetricDaily (AccountId,RootId,AgentId,DateUtc,Revision,Surface,Traffic,Outcome,
                    FirstBucket,TotalBucket,FirstSeenUtc,Requests,Accepted,QuotaRejected,Calls,Retries,InputTokens,OutputTokens)
                VALUES ({a.AccountId},{agent.Id},{agent.Id},DATEADD(day,{-days},SYSUTCDATETIME()),'r',
                    {surface},{traffic},{outcome},500,1000,SYSUTCDATETIME(),{turns},{turns},0,{turns},0,0,0)
                """);
        }
        var response = await client.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore);
        var html = await response.Content.ReadAsStringAsync();
        var trend = await factory.AskAsync(a.AccountId, agent.Id, "How is my traffic trending?");
        StringAssert.Contains(trend.Text, "60% (3/5)");
        StringAssert.Contains(trend.Text, "Previous 7 days · 17");
        StringAssert.Contains(trend.Text, "Partial coverage");
        Assert.AreEqual(path + "?Days=7&Traffic=visitor&Mode=all", trend.Path);
        var host = await factory.AskAsync(a.AccountId, agent.Id, "Show host-managed analytics");
        StringAssert.Contains(host.Text, "0% (0/2)");
        StringAssert.Contains(host.Path!, "Mode=host");
        Assert.IsNull((await factory.AskAsync(b.AccountId, agent.Id, "Show analytics")).Path);
        StringAssert.Contains((await factory.AskAsync(a.AccountId, sibling.Id, "Show analytics")).Text, "No measured requests");
        StringAssert.Contains(html, "60% (3/5)");
        StringAssert.Contains(html, "Previous · 17");
        StringAssert.Contains(html, "Partial coverage");
        StringAssert.Contains(html, $"?trace={trace.Id}");
        Assert.IsFalse(html.Contains("PRIVATE_SOURCE") || html.Contains("clarify"));
        StringAssert.Contains(await client.GetStringAsync(path+"?Mode=host"), "0% (0/2)");
        StringAssert.Contains(await client.GetStringAsync(path+"?Mode=managed"), "<strong>5</strong>");
        StringAssert.Contains(await client.GetStringAsync(path+"?Traffic=preview&Days=30"), "clarify");
        var expired = await client.GetStringAsync(path+"?Days=90");
        StringAssert.Contains(expired,"previous period has expired");
        Assert.IsFalse(expired.Contains("timeout"));
        StringAssert.Contains(await client.GetStringAsync($"/Agents/Analytics/{sibling.Id}"),"No measured requests");
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.GetAsync(path+"?Days=91")).StatusCode);
        await WebHelpers.LoginAsync(client,b.Email,secret);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync(path)).StatusCode);
    }

    [TestMethod]
    public async Task LiveCapacityShapeShowsGapWithoutReducingAuthoritativeUsage()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        var agent = new Agent { AccountId=a.AccountId, Name="Synthetic capacity" };
        var now = DateTime.UtcNow;
        a.Db.Agents.Add(agent);
        a.Db.UsageDailies.Add(new() { AccountId=a.AccountId, AgentId=agent.Id, DateUtc=DateOnly.FromDateTime(now),
            Turns=4, RejectedRequests=5, InputTokens=916, OutputTokens=20 });
        a.Db.Set<AgentIncident>().Add(new() { AccountId=a.AccountId, AgentId=agent.Id, Resource="daily-turns",
            Level=100, Peak=3, Capacity=3, Occurrences=1, FirstUtc=now, LastUtc=now });
        await a.Db.SaveChangesAsync();
        foreach (var (mode,accepted,blocked) in new[]{("widget",2,3),("managed",1,2)})
        {
            await a.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.TurnMetricDaily (AccountId,RootId,AgentId,DateUtc,Revision,Surface,Traffic,Outcome,
                    FirstBucket,TotalBucket,FirstSeenUtc,Requests,Accepted,QuotaRejected,Calls,Retries,InputTokens,OutputTokens)
                VALUES ({a.AccountId},{agent.Id},{agent.Id},{now},'v',{mode},'visitor','answered',500,2000,
                    {now},{accepted},{accepted},0,{accepted},0,{accepted*229},{accepted*5}),
                    ({a.AccountId},{agent.Id},{agent.Id},{now},'v',{mode},'visitor','daily_limit',-1,100,
                    {now},{blocked},0,{blocked},0,0,0,0)
                """);
        }
        var secret = WebHelpers.NewSecret();
        await using var factory = WebHelpers.Factory(secret,a.Email);
        var client = factory.NewClient();
        await WebHelpers.LoginAsync(client,a.Email,secret);
        var path = $"/Agents/Analytics/{agent.Id}";
        var html = await client.GetStringAsync(path);
        StringAssert.Contains(html, "Partial coverage");
        var capacityReport = await factory.AskAsync(a.AccountId, agent.Id, "Why were requests blocked?");
        StringAssert.Contains(capacityReport.Text, "5 quota rejections");
        StringAssert.Contains(capacityReport.Text, "daily limit · 5");
        StringAssert.Contains(capacityReport.Text, "4/500");
        StringAssert.Contains(html, "4 / 500 turns");
        StringAssert.Contains(html, "daily turns · 100%");
        StringAssert.Contains(html, "daily limit</span><b>5</b>");
        StringAssert.Contains(html, "<strong>3</strong>");
        await using var off = new AppFactory("Staging",new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"]=secret, ["BLABBO_DEV_LOGIN_EMAILS"]=a.Email,
            ["BLABBO_KEYVAULT_KEY_ID"]="https://unused.invalid/keys/x", ["Blabbo:Analytics:Enabled"]="false"
        });
        var hidden = off.NewClient();
        await WebHelpers.LoginAsync(hidden,a.Email,secret);
        Assert.AreEqual(HttpStatusCode.NotFound,(await hidden.GetAsync(path)).StatusCode);
        Assert.IsFalse((await hidden.GetStringAsync("/")).Contains(path));
    }
}
