using System.Net;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgePagesTests
{
    private const string Url = "https://github.com/max-szczurek/blabbo";

    private const string SecondUrl = "https://github.com/aws/aws-sdk-net";

    [TestMethod]
    public Task OwnerCanSyncAndInspectAssignedEvidenceAndOtherOwnersCannotUseTheLibrary() => RunAsync(false);

    [TestMethod]
    public Task LiveWebsiteEvidenceAppearsInTheAssignedAgentTest() => RunAsync(true);

    private static async Task RunAsync(bool live)
    {
        TestDb.RequireSql();
        var awsId = Environment.GetEnvironmentVariable("BLABBO_TEST_WEBSITE_KB");
        var providerSource = Environment.GetEnvironmentVariable("BLABBO_TEST_WEBSITE_SOURCE");
        var secondProviderSource = Environment.GetEnvironmentVariable("BLABBO_TEST_SECOND_WEBSITE_SOURCE");
        var secondIngestion = Environment.GetEnvironmentVariable("BLABBO_TEST_SECOND_WEBSITE_JOB");
        var bothSources = !live || (!string.IsNullOrEmpty(secondProviderSource) && !string.IsNullOrEmpty(secondIngestion));
        var ingestion = Environment.GetEnvironmentVariable("BLABBO_TEST_WEBSITE_JOB");
        var retrieval = Environment.GetEnvironmentVariable("BLABBO_TEST_KNOWLEDGE_RETRIEVAL_ROLE");
        var service = Environment.GetEnvironmentVariable("BLABBO_TEST_KNOWLEDGE_SERVICE_ROLE");
        if (live && (string.IsNullOrEmpty(awsId) || string.IsNullOrEmpty(providerSource)
            || string.IsNullOrEmpty(ingestion) || string.IsNullOrEmpty(retrieval) || string.IsNullOrEmpty(service)))
            Assert.Inconclusive("A pre-indexed test website and scoped Bedrock test roles are required.");
        await using var first = await AccountHarness.StartAsync();
        await using var second = await AccountHarness.StartAsync();
        var agentA = new Agent { AccountId = first.AccountId, Name = "Documentation agent" };
        var agentB = new Agent { AccountId = second.AccountId, Name = "Other agent" };
        var unassigned = new Agent { AccountId = first.AccountId, Name = "Unassigned agent" };
        first.Db.Agents.AddRange(agentA, agentB, unassigned);
        await first.Db.SaveChangesAsync();
        await using var budget = live ? null : await KnowledgeTestBudget.ReserveAsync(first.Db);
        var fake = new FakeKnowledgeProvider();
        var awsAccount = live ? retrieval!.Split(':')[4] : "123456789012";
        var options = new KnowledgeOptions
        {
            AwsAccountId = awsAccount,
            RetrievalRoleArn = live ? retrieval! : $"arn:aws:iam::{awsAccount}:role/test-retrieve",
            ServiceRoleArn = live ? service! : $"arn:aws:iam::{awsAccount}:role/test-service",
            PilotAccounts = [first.AccountId, second.AccountId],
            AllowedHosts = ["github.com"]
        };
        var secret = WebHelpers.NewSecret();
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = first.Email + "," + second.Email
        }, services =>
        {
            services.AddSingleton(options);
            budget?.Configure(services);
            if (!live) services.AddSingleton<IKnowledgeProvider>(fake);
        });
        try
        {
            using var a = app.NewClient();
            using var b = app.NewClient();
            await WebHelpers.LoginAsync(a, first.Email, secret);
            await WebHelpers.LoginAsync(b, second.Email, secret);
            var tokenA = WebHelpers.Token(await a.GetStringAsync("/Knowledge"));
            var tokenB = WebHelpers.Token(await b.GetStringAsync("/Knowledge"));
            var create = new Dictionary<string, string>
            {
                ["name"] = "Blabbo documentation", ["seedUrl"] = Url, ["depth"] = "0", ["permission"] = "true"
            };
            await Check(a, tokenA, "Create", create, HttpStatusCode.Redirect);
            var library = await first.Db.KnowledgeLibraries.AsNoTracking().SingleAsync(x => x.AccountId == first.AccountId);
            var fields = new Dictionary<string, string> { ["libraryId"] = library.Id.ToString() };
            var add = new Dictionary<string, string>(fields)
            {
                ["seedUrl"] = SecondUrl, ["depth"] = "0", ["permission"] = "true"
            };
            await Check(b, tokenB, "AddWebsite", add, HttpStatusCode.NotFound);
            if (bothSources)
            {
                await Check(a, tokenA, "AddWebsite", add, HttpStatusCode.Redirect);
                StringAssert.Contains(await a.GetStringAsync("/Knowledge"), SecondUrl);
            }
            if (live)
            {
                // Record the AWS jobs that indexed the synthetic fixture library.
                await first.Db.KnowledgeLibraries.Where(x => x.AccountId == first.AccountId && x.Id == library.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.KnowledgeBaseId, awsId)
                        .SetProperty(x => x.SyncRequestId, Guid.NewGuid())
                        .SetProperty(x => x.State, "Syncing"));
                var sources = first.Db.KnowledgeSources.Where(x => x.AccountId == first.AccountId && x.LibraryId == library.Id);
                await sources.Where(x => x.SeedUrl == Url).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.DataSourceId, providerSource).SetProperty(x => x.IngestionJobId, ingestion));
                if (bothSources)
                    await sources.Where(x => x.SeedUrl == SecondUrl).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.DataSourceId, secondProviderSource).SetProperty(x => x.IngestionJobId, secondIngestion));
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
            }
            else
            {
                await Check(a, tokenA, "Sync", fields, HttpStatusCode.Redirect);
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
                Assert.AreEqual("Syncing", await first.Db.KnowledgeLibraries.Where(x => x.Id == library.Id).Select(x => x.State).SingleAsync());
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
                Assert.AreEqual(2, await first.Db.KnowledgeSources.CountAsync(x => x.LibraryId == library.Id && x.LastSuccessfulSyncUtc != null));
            }
            StringAssert.Contains(await a.GetStringAsync("/Knowledge"), "Ready");
            Assert.IsFalse((await b.GetStringAsync("/Knowledge")).Contains("Blabbo documentation"));
            await Check(b, tokenB, "Sync", fields, HttpStatusCode.NotFound);
            await Check(b, tokenB, "Refresh", fields, HttpStatusCode.NotFound);
            await Check(b, tokenB, "Delete", new(fields) { ["confirm"] = "true" }, HttpStatusCode.NotFound);
            await Check(b, tokenB, "Assignment", new(fields) { ["agentId"] = agentB.Id.ToString(), ["attach"] = "true" }, HttpStatusCode.NotFound);
            await Check(a, tokenA, "Assignment", new(fields) { ["agentId"] = agentB.Id.ToString(), ["attach"] = "true" }, HttpStatusCode.NotFound);
            if (!live)
            {
                first.Db.AgentKnowledgeLibraries.Add(new() { AccountId = first.AccountId, AgentId = agentB.Id, LibraryId = library.Id });
                await Assert.ThrowsExactlyAsync<DbUpdateException>(() => first.Db.SaveChangesAsync());
                first.Db.ChangeTracker.Clear();
            }
            await Check(a, tokenA, "Assignment", new(fields) { ["agentId"] = agentA.Id.ToString(), ["attach"] = "true" }, HttpStatusCode.Redirect);
            var test = new Dictionary<string, string>(fields)
            {
                ["agentId"] = agentA.Id.ToString(),
                ["query"] = "What are the three ways to use a Blabbo agent?"
            };
            var result = await Check(a, tokenA, "Search", test, HttpStatusCode.OK);
            StringAssert.Contains(result, "Retrieved passages for Documentation agent");
            StringAssert.Contains(result, $"href=\"{Url}\" rel=\"noreferrer\">Open original page");
            StringAssert.Contains(result, live ? "reusable Markdown skills" : "Retrieved evidence");
            if (bothSources)
            {
                var secondResult = await Check(a, tokenA, "Search",
                    new(test) { ["query"] = "What is the purpose of the AWS SDK for .NET?" },
                    HttpStatusCode.OK);
                StringAssert.Contains(secondResult, $"href=\"{SecondUrl}\" rel=\"noreferrer\">Open original page");
            }
            await Check(b, tokenB, "Search", test, HttpStatusCode.NotFound);
            await Check(a, tokenA, "Search", new(test) { ["agentId"] = unassigned.Id.ToString() }, HttpStatusCode.NotFound);
            if (!live)
            {
                Assert.AreEqual(2, fake.Searches);
                var sources = first.Db.KnowledgeSources.Where(x => x.LibraryId == library.Id);
                var original = await sources.AsNoTracking().ToListAsync();
                var selected = original.Single(x => x.SeedUrl == Url);
                var sibling = original.Single(x => x.SeedUrl == SecondUrl);
                var sourceFields = new Dictionary<string, string>(fields) { ["sourceId"] = selected.Id.ToString() };
                StringAssert.Contains(await a.GetStringAsync("/Knowledge"), "Update source");
                await Check(b, tokenB, "Visibility", new(sourceFields) { ["visitorEligible"] = "true" }, HttpStatusCode.NotFound);
                await Check(b, tokenB, "Sync", sourceFields, HttpStatusCode.NotFound);
                await Check(a, tokenA, "Sync", new(fields) { ["sourceId"] = Guid.NewGuid().ToString() }, HttpStatusCode.NotFound);
                await AgeSelectedAttempt();
                fake.Starts.Clear();
                fake.FailNextSync = true;
                await Check(a, tokenA, "Sync", sourceFields, HttpStatusCode.Redirect);
                StringAssert.Contains(await a.GetStringAsync("/Knowledge"), "Check source progress");
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
                StringAssert.Contains(await a.GetStringAsync("/Knowledge"), "Retry source");
                Assert.AreEqual("Failed", await first.Db.KnowledgeLibraries.Where(x => x.Id == library.Id).Select(x => x.State).SingleAsync());
                var cooldown = await Check(a, tokenA, "Sync", sourceFields, HttpStatusCode.OK);
                StringAssert.Contains(cooldown, "Wait five minutes between update attempts");
                await AgeSelectedAttempt();
                await Check(a, tokenA, "Sync", sourceFields, HttpStatusCode.Redirect);
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
                Assert.AreEqual("Ready", await first.Db.KnowledgeLibraries.Where(x => x.Id == library.Id).Select(x => x.State).SingleAsync());
                CollectionAssert.AreEqual(new[] { selected.Id, selected.Id }, fake.Starts);
                var afterRetry = await sources.AsNoTracking().ToListAsync();
                Assert.IsTrue(afterRetry.Single(x => x.Id == selected.Id).ApprovalVersion > selected.ApprovalVersion);
                Assert.AreEqual(sibling.ApprovalVersion, afterRetry.Single(x => x.Id == sibling.Id).ApprovalVersion);
                Assert.IsNull(afterRetry.Single(x => x.Id == selected.Id).SyncFailure);
                Assert.AreEqual(sibling.LastSuccessfulSyncUtc, afterRetry.Single(x => x.Id == sibling.Id).LastSuccessfulSyncUtc);

                Task AgeSelectedAttempt() => sources.Where(x => x.Id == selected.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSyncAttemptUtc, DateTime.UtcNow.AddMinutes(-6)));

                var remove = new Dictionary<string, string>(sourceFields) { ["confirm"] = "true" };
                var impact = await a.GetStringAsync("/Knowledge");
                StringAssert.Contains(impact, "Affected agents (draft or published): Documentation agent");
                Assert.IsFalse(impact.Contains("Other agent"));
                await Check(b, tokenB, "DeleteWebsite", remove, HttpStatusCode.NotFound);
                await Check(a, tokenA, "DeleteWebsite", sourceFields, HttpStatusCode.OK);
                Assert.AreEqual(2, await sources.CountAsync());
                await Check(a, tokenA, "DeleteWebsite", remove, HttpStatusCode.Redirect);
                Assert.AreEqual(sibling.Id, (await sources.AsNoTracking().SingleAsync()).Id);
                Assert.AreEqual("Ready", await first.Db.KnowledgeLibraries.Where(x => x.Id == library.Id).Select(x => x.State).SingleAsync());

                await Check(a, tokenA, "Delete", new(fields) { ["confirm"] = "true" }, HttpStatusCode.Redirect);
                await Check(a, tokenA, "Refresh", fields, HttpStatusCode.Redirect);
                Assert.IsFalse(await first.Db.KnowledgeLibraries.AnyAsync(x => x.AccountId == first.AccountId));
            }
        }
        finally
        {
            await first.Db.KnowledgeLibraries.Where(x => x.AccountId == first.AccountId).ExecuteDeleteAsync();
        }
    }

    [TestMethod]
    public async Task DeploymentBudgetSurvivesLibraryRemoval()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var agent = new Agent { AccountId = owner.AccountId, Name = "Budget test" };
        var clock = new BudgetClock();
        var first = MakeLibrary("BUDGET0001");
        var second = MakeLibrary("BUDGET0002");
        var fake = new FakeKnowledgeProvider();
        var options = new KnowledgeOptions
        {
            AwsAccountId = "123456789012", AllowedHosts = ["github.com"], PilotAccounts = [owner.AccountId],
            ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieval", MaxDailyRetrievals = 1
        };
        var db = owner.Db;
        db.Agents.Add(agent);
        db.KnowledgeLibraries.AddRange(first, second);
        foreach (var library in new[] { first, second })
            db.AgentKnowledgeLibraries.Add(new() { AccountId = owner.AccountId, AgentId = agent.Id, LibraryId = library.Id });
        await db.SaveChangesAsync();
        var drafts = new Blabbo.Core.Services.AgentDraftService(db, new Blabbo.Core.Services.AgentService(db, clock), clock);
        var libraries = new KnowledgeLibraries(db, options, fake, new KnowledgeAssignments(db, drafts, options), clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<KnowledgeLibraries>.Instance);
        try
        {
            Assert.HasCount(1, await libraries.SearchAsync(owner.AccountId, first.Id, agent.Id, "Question?", default));
            await db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId && x.Id == first.Id).ExecuteDeleteAsync();
            var denied = await Assert.ThrowsExactlyAsync<KnowledgeInputException>(
                () => libraries.SearchAsync(owner.AccountId, second.Id, agent.Id, "Another question?", default));
            StringAssert.Contains(denied.Message, "deployment's daily limit");
            Assert.AreEqual(1, fake.Searches);
        }
        finally
        {
            await db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.KnowledgeRetrievalDaily WHERE DayUtc = {clock.GetUtcNow().UtcDateTime.Date}");
        }

        KnowledgeLibrary MakeLibrary(string id) => new()
        {
            AccountId = owner.AccountId, Name = id, KnowledgeBaseId = id, State = "Ready",
            Sources = [new() { SeedUrl = Url, PermissionConfirmedUtc = clock.GetUtcNow().UtcDateTime }], UsageDayUtc = clock.GetUtcNow().UtcDateTime.Date
        };
    }

    private sealed class BudgetClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2033, 3, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static async Task<string> Check(HttpClient client, string token, string handler,
        Dictionary<string, string> fields, HttpStatusCode expected)
    {
        using var response = await WebHelpers.PostAsync(client, "/Knowledge?handler=" + handler, token, fields);
        var html = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(expected, response.StatusCode, handler);
        return html;
    }

    private sealed class FakeKnowledgeProvider : IKnowledgeProvider
    {
        private bool deleted;
        public int Searches { get; private set; }
        public bool FailNextSync { get; set; }
        public List<Guid> Starts { get; } = [];
        public Task<string> CreateLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => Task.FromResult("TESTONLY01");
        public Task<string?> FindLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => Task.FromResult<string?>("TESTONLY01");
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => Task.FromResult(deleted ? null : "ACTIVE");
        public Task<string> CreateSourceAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => Task.FromResult(source.SeedUrl == Url ? "SOURCE0001" : "SOURCE0002");
        private readonly HashSet<Guid> removed = [];
        public Task<string> SourceStateAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(removed.Contains(source.Id) ? "ABSENT" : "AVAILABLE");
        public Task<string> StartAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct)
        {
            Starts.Add(source.Id);
            return Task.FromResult("INGEST0001");
        }
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct)
        {
            var result = FailNextSync ? new KnowledgeSync("FAILED", 0, 1) : new KnowledgeSync("COMPLETE", 1, 0);
            FailNextSync = false;
            return Task.FromResult(result);
        }
        public Task DeleteSourceAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct)
        {
            removed.Add(source.Id);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string id, CancellationToken ct) { deleted = true; return Task.CompletedTask; }
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary l, Guid agentId, Guid revisionId, string query, CancellationToken ct, bool forVisitors = false)
        {
            Searches++;
            return Task.FromResult<IReadOnlyList<KnowledgeHit>>([new("Retrieved evidence", Url), new("Federation evidence", SecondUrl)]);
        }
    }
}
