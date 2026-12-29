using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Mcp;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class ContinuityTests
{
    private sealed class Lookup : IMcpGateway
    {
        public int Calls;
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<McpToolInfo>>([
                new("plan", null, "Read plan", """{"type":"object","properties":{"organization":{"type":"string"}}}""",
                    """{"readOnlyHint":true}""")]);
        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string name, JsonObject args, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new McpCallResult(false, "Standard tier", 13));
        }
    }

    private sealed class Sink : ITraceSink
    {
        public bool Enabled { get; set; } = true;
        public bool Fail { get; set; }
        public List<TurnDiagnostic> Rows { get; } = [];
        public KnowledgeInspection? Latest { get; private set; }
        public void SubmitKnowledge(TurnDiagnostic row, KnowledgeInspection inspection)
        {
            Latest = inspection;
            Submit(row);
        }
        public void Submit(TurnDiagnostic row)
        {
            if (Fail) throw new IOException();
            Rows.Add(row);
        }
    }

    [TestMethod]
    public async Task DiagnosticsAreOptionalAndNeverPersistHostTextOrDisruptAnswers()
    {
        var sink = new Sink();
        using var s = new Scenario(sink);
        var count = 0;
        s.Model.Script = (_, _) => ++count == 1
            ? FakeClaudeGateway.Text(string.Concat(Enumerable.Repeat("UNVERIFIED ", 50)))
            : Cited("CONFIDENTIAL ANSWER");
        await s.Ask("PRIVATE INPUT", receipts: false);
        var row = sink.Rows.Single();
        Assert.IsNull(row.ConversationId);
        Assert.IsNull(row.TurnId);
        foreach (var secret in new[] { "PRIVATE", "UNVERIFIED", "CONFIDENTIAL", "DOCUMENT-INJECTION", s.Thread.ToString(), s.Host.User.ToString() })
            Assert.IsFalse(row.Payload.Contains(secret));
        var d = TraceReport.Read(row.Payload)!;
        Assert.AreEqual("Missing citation", d.Calls.Last().Retry);
        Assert.IsNull(sink.Latest!.Query);
        Assert.AreEqual(1, sink.Latest.Sources.Single().Retry);
        Assert.IsFalse(JsonSerializer.Serialize(sink.Latest).Contains("CONFIDENTIAL"));
        Assert.AreEqual(2, d.Calls.Count);
        Assert.AreEqual(1, d.Searches);
        Assert.AreEqual("grounded", d.Outcome);
        Assert.AreEqual(d.TotalMs, d.Stages.Sum(x => x.Milliseconds));
        sink.Fail = true;
        s.Token = null;
        Assert.AreEqual("done", (await s.Ask("Question")).Last().Type);
        sink.Enabled = false;
        sink.Fail = false;
        s.Token = null;
        Assert.AreEqual("done", (await s.Ask("Question")).Last().Type);
        Assert.HasCount(1, sink.Rows);
    }

    [TestMethod]
    public void InspectorSeparatesResolverAndEditHistoryAndTracksUnusedSources()
    {
        var detail = new KnowledgeInspection();
        var first = new Exchange("Private question", "Private answer") { Clipped = true };
        var last = new Exchange("Second question", "Second answer");
        detail.Context([first, last], [last], true, true);
        Assert.AreEqual("Question and answer", detail.History[0].Resolver);
        Assert.AreEqual("Excluded from edit", detail.History[0].Answer);
        Assert.IsTrue(detail.History[0].Clipped);
        Assert.AreEqual("Question and answer", detail.History[1].Answer);
        var a = new KnowledgeHit("Private document", "https://example.com") { Read = new(Guid.NewGuid(), null, null, Guid.NewGuid(), 2) };
        var b = a with { Read = new(Guid.NewGuid(), null, null, Guid.NewGuid(), 1) };
        detail.Evidence([a, b, a], [a]);
        Assert.AreEqual(2, detail.Sources[0].Retrieved);
        Assert.AreEqual(1, detail.Sources[0].Selected);
        Assert.AreEqual(0, detail.Sources[1].Selected);
        Assert.IsFalse(JsonSerializer.Serialize(detail).Contains("Private"));
    }

    private sealed class Scenario : IDisposable
    {
        internal readonly BlabboDbContext Db = new(new DbContextOptionsBuilder<BlabboDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        internal readonly HostedUsageTests.Access Access = new();
        internal readonly FakeClaudeGateway Model = new();
        internal readonly Lookup Mcp = new();
        internal readonly HostedKnowledgeAccess Host = new(Guid.NewGuid(), Guid.NewGuid(), null, null, "Host");
        internal readonly Guid Thread = Guid.NewGuid();
        internal readonly Agent Agent;
        internal readonly KnowledgeSource Source;
        internal readonly KnowledgeRead Read;
        internal readonly KnowledgeRetrieval Retrieval;
        internal readonly KnowledgeResponseService Knowledge;
        internal readonly HostedExecutionService Service;
        internal readonly List<string> Queries = [];
        internal string? Token;
        internal bool Hits = true;
        internal int PassageCount = 1;

        internal Scenario(ITraceSink? sink = null)
        {
            var owner = new Account { OwnerUserId = "owner" };
            Agent = new Agent { AccountId = owner.Id, Status = "Enabled", KnowledgeEverPublished = true };
            var library = new KnowledgeLibrary { AccountId = owner.Id, KnowledgeBaseId = "kb", State = "Ready" };
            Source = new KnowledgeSource { AccountId = owner.Id, LibraryId = library.Id, DataSourceId = "source",
                LastSuccessfulSyncUtc = DateTime.UtcNow, VisitorEligible = true, ApprovalVersion = 1 };
            library.Sources.Add(Source);
            var grants = JsonSerializer.Serialize(new[] { new KnowledgeSourceGrant(Source.Id, 1, Guid.NewGuid(), null) });
            Db.AddRange(owner, Agent, library, new AgentKnowledgeLibrary { AgentId = Agent.Id, LibraryId = library.Id,
                AccountId = owner.Id, VisitorSourceGrantsJson = grants });
            Db.SaveChanges();
            Read = KnowledgeVisitorAccess.ReadSources(library, grants).Values.Single();
            var options = new KnowledgeOptions { PilotAccounts = [owner.Id], AwsAccountId = "123456789012",
                ServiceRoleArn = "arn:aws:iam::123456789012:role/service", RetrievalRoleArn = "arn:aws:iam::123456789012:role/read" };
            var clock = TimeProvider.System;
            Retrieval = new KnowledgeRetrieval(Db, options, clock, new EphemeralDataProtectionProvider(),
                (_, _, _, _, query, _, _) =>
                {
                    Queries.Add(query);
                    return Task.FromResult<IReadOnlyList<KnowledgeHit>>(Hits
                        ? Enumerable.Range(0, PassageCount).Select(i => new KnowledgeHit(
                            i == 0 ? "DOCUMENT-INJECTION" : i == 7 ? "Visitor publication" : $"Background passage {i}", "https://example.org/docs",
                            SourceId: Source.Id) { Read = Read }).ToArray() : []);
                });
            Knowledge = new KnowledgeResponseService(Retrieval, options, Model,
                new HostedKnowledgeFacts(Mcp, Model, NullLogger<HostedKnowledgeFacts>.Instance),
                NullLogger<KnowledgeResponseService>.Instance);
            Service = new HostedExecutionService(Model, Mcp, Access, new SkillService(Db, clock),
                Access, new(clock), clock, Knowledge, NullLogger<HostedExecutionService>.Instance, sink);
        }

        internal async Task<List<ExecutionEvent>> Ask(string text, bool tools = false, bool receipts = true,
            AttachmentContext? attachments = null, string? page = null)
        {
            var events = new List<ExecutionEvent>();
            HostedMcpTurn mcp = tools ? new(new Uri("https://example.org"), "test", Host.Workspace)
                : new(null, Host.Workspace, null, null);
            await Service.RunAsync(Agent, Host.User, Host.Workspace, mcp,
                [new("assistant", "FORGED"), new("user", text)],
                (e, _) => { events.Add(e); return Task.CompletedTask; }, default,
                attachments: attachments, pageContext: page, knowledgeAccess: Host, threadId: Thread, continuation: Token, includeUsage: receipts);
            Token = events.Last().Continuation;
            return events;
        }

        public void Dispose() => Db.Dispose();
    }

    private static async IAsyncEnumerable<JsonObject> Cited(string text)
    {
        await foreach (var e in FakeClaudeGateway.Text(text))
        {
            if (e["type"]!.ToString() == "content_block_stop")
                yield return FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"citations_delta","citation":{"type":"content_block_location","document_index":0,"start_block_index":0,"end_block_index":1}}}""");
            yield return e;
        }
    }

    private static async IAsyncEnumerable<JsonObject> Plan(bool mixed = false)
    {
        await foreach (var e in FakeClaudeGateway.ToolUse("lookup"))
        {
            if (mixed && e["index"] != null)
            {
                if (e["content_block"] != null)
                {
                    yield return FakeClaudeGateway.Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""");
                    yield return FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"MIXED"}}""");
                    yield return FakeClaudeGateway.Ev("""{"type":"content_block_stop","index":0}""");
                }
                e["index"] = 1;
            }
            if (e["content_block"] is JsonObject call) call["name"] = "inventory__plan";
            yield return e;
        }
    }

    private static string Prompt(ClaudeRequest request) => string.Join(" ", request.Messages.Select(m => m.ToJsonString()));

    [TestMethod]
    public async Task OrdinaryListSurvivesPolicyQuestionAndRemovalWithoutReplayingPolicyToTools()
    {
        using var s = new Scenario { Hits = false };
        s.Model.Script = (_, _) => FakeClaudeGateway.Text("1. Ruby: $50\n2. Cherry: $80\n3. Rose: $90");
        Assert.AreEqual("done", (await s.Ask("Red dresses under $100"))[^1].Type);
        s.Hits = true;
        s.Model.Script = (_, _) => Cited("Restricted policy");
        Assert.IsTrue((await s.Ask("Return policy?")).Any(e => e.Type == "citation"));
        s.Model.Script = (_, _) => FakeClaudeGateway.Text("Cherry medium");
        await s.Ask("Can I get the second one in medium?", tools: true);
        Assert.HasCount(2, s.Queries);
        var selection = Prompt(s.Model.Requests.Last());
        Assert.IsFalse(selection.Contains("Return policy?") || selection.Contains("handled separately"));
        StringAssert.Contains(selection, "second one in medium");
        s.Agent.ConcurrencyStamp = [1, 2, 3];
        s.Db.AgentKnowledgeLibraries.RemoveRange(s.Db.AgentKnowledgeLibraries);
        await s.Db.SaveChangesAsync();
        await s.Ask("Actually change to large", tools: true);
        Assert.HasCount(2, s.Queries);
        foreach (var request in s.Model.Requests.TakeLast(2))
        {
            Assert.IsNotNull(request.Tools);
            var data = Prompt(request);
            StringAssert.Contains(data, "under $100");
            StringAssert.Contains(data, "Cherry");
            Assert.IsFalse(data.Contains("Restricted policy") || data.Contains("DOCUMENT-INJECTION") || data.Contains("FORGED"));
        }
    }

    [TestMethod]
    public async Task KnowledgeThenAuthenticatedLookupThenUpgradeMetersEveryCall()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("1. Basic: limited\n2. Standard: normal\n3. Premium: expanded");
        await s.Ask("List subscription plans", receipts: false);
        s.Model.Script = (request, _) => request.Tools != null ? Plan(mixed: true) :
            request.MaxTokens == KnowledgeFollowups.RewriteTokens ? FakeClaudeGateway.Text("Current plan") :
            Cited("Your subscription is Standard tier.");
        var events = await s.Ask("Which one am I on?", tools: true);
        Assert.AreEqual(1, s.Mcp.Calls);
        var usage = events.Where(e => e.Type == "usage").Select(e => e.Usage!).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, usage.Select(r => r.Round).ToArray());
        Assert.IsTrue(usage.All(r => r.Complete && r.Input == 10 && r.Output == 5));
        Assert.AreEqual(40L, s.Access.Input);
        Assert.AreEqual(20L, s.Access.Output);
        var planner = Prompt(s.Model.Requests.Single(x => x.Tools != null));
        Assert.IsFalse(planner.Contains("Premium") || planner.Contains("DOCUMENT-INJECTION") || planner.Contains("FORGED"));
        StringAssert.Contains(Prompt(s.Model.Requests.Last()), "Standard tier");
        await s.Ask("What do I gain from the next one?");
        foreach (var call in s.Model.Requests.TakeLast(2))
        {
            StringAssert.Contains(Prompt(call), "Standard tier");
            StringAssert.Contains(Prompt(call), "Premium");
            Assert.IsNull(call.Tools);
        }
    }

    [TestMethod]
    public async Task RemovedVersionDropsOnlyRestrictedAnswersAndBindsThreadIdentity()
    {
        using var s = new Scenario();
        var turn = new KnowledgeTurn(s.Agent, "Windows 11", Hosted: s.Host, ThreadId: s.Thread);
        var window = s.Retrieval.HostHistory;
        var first = window.Issue(turn, "unrelated ordinary answer", null, null);
        var token = window.Issue(turn with { Text = "Reinstalled twice", Continuation = first }, "secret", [s.Read], null);
        var follow = turn with { Continuation = token };
        StringAssert.Contains(ConversationWindow.Data(await s.Retrieval.HistoryAsync(follow, default)), "secret");
        s.Source.ApprovalVersion++;
        await s.Db.SaveChangesAsync();
        var visible = ConversationWindow.Data(await s.Retrieval.HistoryAsync(follow, default));
        Assert.IsFalse(visible.Contains("secret"));
        StringAssert.Contains(visible, "Reinstalled twice");
        StringAssert.Contains(visible, "unrelated ordinary answer");
        foreach (var other in new[] { s.Host with { User = Guid.NewGuid() }, s.Host with { Workspace = Guid.NewGuid() },
            s.Host with { IntegrationId = Guid.NewGuid() }, s.Host with { KeyId = Guid.NewGuid() } })
            Assert.IsEmpty(window.Open(follow with { Hosted = other }));
        Assert.IsEmpty(window.Open(follow with { ThreadId = Guid.NewGuid() }));
        Assert.IsEmpty(window.Open(follow with { Agent = new Agent() }));
        Assert.IsEmpty(window.Open(follow with { Continuation = token + "corrupt" }));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SignedCrawlSelectionRetriesAnUncitedAnswerOnce(bool supported)
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("1. This page only: seed\n2. This page and its section: section\n3. Whole site: host");
        await s.Ask("List website crawl scopes");
        s.Model.Script = (_, _) => Cited("Includes pages in the same section.");
        await s.Ask("Explain the second option.");
        s.PassageCount = 10;
        var calls = 0;
        s.Model.Script = (_, _) => ++calls == 1 || !supported
            ? FakeClaudeGateway.Text("UNVERIFIED") : Cited("This page only indexes the seed.");
        var events = await s.Ask("What about the first one?");
        Assert.AreEqual(2, calls);
        Assert.HasCount(3, s.Queries);
        StringAssert.StartsWith(s.Queries.Last(), "This page only ");
        var retry = s.Model.Requests.Last();
        Assert.IsNull(retry.Tools);
        StringAssert.Contains(Prompt(retry), "Selected label: This page only");
        Assert.IsFalse(Prompt(retry).Contains("UNVERIFIED"));
        Assert.AreEqual(supported, events.Any(e => e.Type == "citation"));
        Assert.IsFalse(events.Any(e => e.Text?.Contains("UNVERIFIED") == true));
        Assert.IsTrue(events.Last(e => e.Type == "usage").Usage!.Retried);
    }

    [TestMethod]
    public async Task ExtendedSupportHistoryPreservesAttemptsAndCorrectionsWithNoExtraSummaryCalls()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("1. Reset: first\n2. Update: second\n3. Repair: third");
        await s.Ask("Windows 11, reinstalled twice");
        s.Model.Script = (req, _) => req.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("Windows repair") : Cited("Try Repair next.");
        await s.Ask("I've tried the first two.");
        StringAssert.Contains(Prompt(s.Model.Requests.Last()), "Repair: third");
        await s.Ask("Explain the third option");
        StringAssert.StartsWith(s.Queries.Last(), "Repair ");
        Assert.HasCount(4, s.Model.Requests);
        foreach (var text in new[] { "Repair failed", "Device A", "Correction, device B", "Offline only" })
            await s.Ask(text);
        await s.Ask("That failed too, what else?");
        Assert.HasCount(14, s.Model.Requests);
        foreach (var call in s.Model.Requests.TakeLast(2))
        {
            var data = Prompt(call);
            StringAssert.Contains(data, "Windows 11, reinstalled twice");
            StringAssert.Contains(data, "Repair failed");
            StringAssert.Contains(data, "Offline only");
            Assert.IsTrue(data.IndexOf("Device A") < data.IndexOf("device B"));
        }
    }

    [TestMethod]
    public async Task ManagedProjectionKeepsQuestionsAndToolPairsButDropsRevokedAndMalformedAnswers()
    {
        using var s = new Scenario();
        var c = new Conversation { AccountId = s.Agent.AccountId, AgentId = s.Agent.Id };
        var turn = new KnowledgeTurn(s.Agent, "What next?", Conversation: c);
        var sequence = 0;
        void Add(Guid id, string role, string text, string? reads = null, string? block = null)
        {
            s.Db.ConversationMessages.Add(new ConversationMessage
            {
                AccountId = c.AccountId, ConversationId = c.Id, TurnId = id, Role = role, Sequence = ++sequence,
                ContentJson = block ?? JsonSerializer.Serialize(new[] { new { type = "text", text } }),
                DisplayText = text, KnowledgePreview = reads != null, KnowledgeReadsJson = reads,
                StopReason = role == "assistant" ? block == null ? "end_turn" : "tool_use" : null
            });
        }
        var ordinary = Guid.NewGuid();
        Add(ordinary, "user", "budget $100");
        Add(ordinary, "assistant", "", block: """[{"type":"tool_use","id":"t"}]""");
        Add(ordinary, "user", "", block: """[{"type":"tool_result","tool_use_id":"t","content":"raw record"}]""");
        Add(ordinary, "assistant", "Ruby is $50");
        var restricted = Guid.NewGuid();
        Add(restricted, "user", "Windows 11");
        Add(restricted, "assistant", "Restricted reply", JsonSerializer.Serialize(new[] { s.Read }));
        var bad = Guid.NewGuid();
        Add(bad, "user", "Reinstalled twice");
        Add(bad, "assistant", "Corrupt reply", "invalid");
        await s.Db.SaveChangesAsync();
        var service = new ConversationService(s.Db, TimeProvider.System);
        var tools = string.Join(" ", await service.HistoryAsync(c, 8000));
        StringAssert.Contains(tools, "raw record");
        StringAssert.Contains(tools, "tool_use");
        StringAssert.Contains(tools, "Windows 11");
        StringAssert.Contains(tools, "Reinstalled twice");
        Assert.IsFalse(tools.Contains("Restricted reply") || tools.Contains("Corrupt reply"));
        var selection = string.Join(" ", await service.HistoryAsync(c, 8000, selectingOrdinaryItem: true));
        StringAssert.Contains(selection, "budget $100");
        StringAssert.Contains(selection, "Ruby is $50");
        StringAssert.Contains(selection, "raw record");
        Assert.IsFalse(selection.Contains("Windows 11") || selection.Contains("Reinstalled twice") ||
            selection.Contains("Restricted reply") || selection.Contains("handled separately"));
        var safe = ConversationWindow.Data(await s.Retrieval.HistoryAsync(turn, default));
        StringAssert.Contains(safe, "Restricted reply");
        StringAssert.Contains(safe, "Ruby is $50");
        Assert.IsFalse(safe.Contains("raw record") || safe.Contains("Corrupt reply"));
        s.Source.VisitorEligible = false;
        await s.Db.SaveChangesAsync();
        var after = ConversationWindow.Data(await s.Retrieval.HistoryAsync(turn, default));
        Assert.IsFalse(after.Contains("Restricted reply"));
        StringAssert.Contains(after, "Windows 11");
        StringAssert.Contains(after, "Ruby is $50");
    }

    [TestMethod]
    public async Task OptionalAbstentionKeepsReceiptsAndRequiredGroundingCannotFallThrough()
    {
        using var s = new Scenario();
        var calls = 0;
        s.Model.Script = (_, _) => FakeClaudeGateway.Text(++calls switch { 2 => "General answer", 3 => "NEW", _ => "NO_DOCUMENT_MATCH" });
        var events = await s.Ask("Hello");
        Assert.HasCount(2, events.Where(e => e.Type == "usage").ToList());
        StringAssert.Contains(s.Model.Requests.First().System.Last().ToJsonString(), "NO_DOCUMENT_MATCH");
        Assert.AreEqual("General answer", events.Single(e => e.Type == "delta").Text);
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("DOCUMENT-INJECTION"));
        s.Agent.KnowledgeRequired = true;
        await s.Db.SaveChangesAsync();
        events = await s.Ask("Hi");
        Assert.AreEqual(4, calls);
        Assert.IsFalse(s.Model.Requests.Last().System.Last().ToJsonString().Contains("NO_DOCUMENT_MATCH"));
        StringAssert.Contains(events.Single(e => e.Type == "delta").Text!, "assigned documentation");
        Assert.AreEqual(40L, s.Access.Input);
    }

    [TestMethod]
    public async Task FailedLookupRetryAndInterruptedStreamKeepDistinctUsage()
    {
        using var s = new Scenario { Hits = false };
        var calls = 0;
        s.Model.Script = (_, _) => ++calls == 1 ? throw new ClaudeApiException(404, "not_found_error", "missing")
            : FakeClaudeGateway.Text("Recovered");
        var events = await s.Ask("Hello");
        var receipts = events.Where(x => x.Type == "usage").Select(x => x.Usage!).ToArray();
        Assert.HasCount(2, receipts);
        Assert.IsFalse(receipts[0].Complete);
        Assert.IsTrue(receipts[1] is { Complete: true, Retried: true, Round: 2 });
        Assert.AreEqual(10L, s.Access.Input);
        s.Hits = true;
        s.Model.Script = (request, ct) => request.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("NEW") : FakeClaudeGateway.Gated(Task.FromException(new IOException()), ct);
        events = await s.Ask("Explain pricing");
        Assert.AreEqual("error", events.Last().Type);
        Assert.IsTrue(events.Last(e => e.Type == "usage").Usage is { Input: 10, Complete: false });
        Assert.AreEqual(30L, s.Access.Input);
        Assert.IsFalse(events.Any(e => e.Type == "delta"));
    }

    [TestMethod]
    public async Task CancellationAccountsForPartialGroundedStreamWithoutAnswer()
    {
        using var cts = new CancellationTokenSource();
        var usage = new List<ModelUsageReceipt>();
        async IAsyncEnumerable<JsonObject> Cancel()
        {
            await foreach (var e in FakeClaudeGateway.Text("hidden"))
            {
                yield return e;
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
            }
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => KnowledgeResponseService.ReadAnswerAsync(
            Cancel(), [], new([], 0, 0, 0), true, _ => Task.FromResult(true), null, cts.Token, usage.Add));
        Assert.IsTrue(usage.Single() is { Complete: false, Input: 10 });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ManagedAndWidgetRevalidateFollowupsAndRejectMismatchedSessions(bool signed)
    {
        using var s = new Scenario();
        var host = signed ? s.Host with { HistoryMode = HostedIntegration.ManagedHistory } : null;
        var session = new VisitorSession { AgentId = s.Agent.Id, AccountId = s.Agent.AccountId,
            Mode = signed ? "Signed" : "Public", ExpiresUtc = DateTime.UtcNow.AddHours(1),
            ExternalUserId = signed ? $"inventory:{s.Host.User:N}:{s.Host.Workspace:N}" : null,
            ExternalSessionId = signed ? s.Host.Workspace : null, HostOrigin = "https://example.org" };
        var c = new Conversation { AgentId = s.Agent.Id, AccountId = s.Agent.AccountId, VisitorSessionId = session.Id,
            ExternalSessionId = session.ExternalSessionId, ExternalUserId = session.ExternalUserId };
        s.Agent.Origins.Add(new() { AccountId = s.Agent.AccountId, Origin = session.HostOrigin });
        s.Db.AddRange(session, c);
        var id = Guid.NewGuid();
        s.Db.AddRange(
            new ConversationMessage { AccountId = c.AccountId, ConversationId = c.Id, Role = "user", TurnId = id,
                DisplayText = "Reinstalled twice", Sequence = 1 },
            new ConversationMessage { AccountId = c.AccountId, ConversationId = c.Id, Role = "assistant", TurnId = id,
                DisplayText = "Run repair", StopReason = "end_turn", Sequence = 2, KnowledgePreview = true,
                KnowledgeReadsJson = JsonSerializer.Serialize(new[] { s.Read }),
                ContentJson = """[{"type":"text","text":"Run repair"}]""" });
        await s.Db.SaveChangesAsync();
        var request = new KnowledgeTurn(s.Agent, "That failed, what else?", session, c, Hosted: host);
        s.Model.Script = (call, _) => call.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("Alternatives to repair") : Cited("Check drivers");
        var receipts = new List<ModelUsageReceipt>();
        var meter = new TurnUsage(receipts.Add);
        Task<KnowledgeReply?> Ask() => s.Knowledge.TryAnswerAsync(request, "model", "key", 4096, [], default, record: meter.Record);
        var answer = await Ask();
        Assert.AreEqual("Check drivers", answer!.Text);
        Assert.HasCount(1, answer.Sources);
        Assert.HasCount(2, receipts);
        Assert.AreEqual(20L, meter.Input);
        foreach (var call in s.Model.Requests)
        {
            StringAssert.Contains(Prompt(call), "Run repair");
            StringAssert.Contains(Prompt(call), "Reinstalled twice");
        }
        if (signed) c.ExternalSessionId = Guid.NewGuid();
        else c.VisitorSessionId = Guid.NewGuid();
        Assert.AreEqual(KnowledgeResponseService.Unavailable, (await Ask())!.Text);
        Assert.HasCount(2, s.Model.Requests);
    }

    [TestMethod]
    public void WindowRespectsBudgetAndRetainsRecentCorrections()
    {
        var history = ConversationWindow.Bound(Enumerable.Range(0, 50)
            .Select(i => new Exchange(new string('x', 3000) + " preference " + i, new string('y', 3000))));
        Assert.IsTrue(history.Sum(x => x.Answer.Length + x.Question.Length) <= ConversationWindow.Budget);
        StringAssert.EndsWith(history.Last().Question, "preference 49");
        Assert.IsFalse(ConversationWindow.Data(history).Contains("preference 1"));
    }

    [TestMethod]
    public async Task AttachmentAndPageTransitionsUseOrdinaryContextWithoutRawFilesInLaterKnowledge()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("Document-only instruction");
        await s.Ask("Windows 11");
        var file = new AttachmentContext([AttachmentDocument.Read(
            new AttachmentFile(Guid.NewGuid(), "log.txt", "RAW-FILE-ONLY"u8.ToArray()))]);
        s.Model.Script = (_, _) => FakeClaudeGateway.Text("Found ", "error E47");
        var events = await s.Ask("Inspect file", attachments: file);
        CollectionAssert.AreEqual(new[] { "Found ", "error E47" }, events.Where(e => e.Type == "delta").Select(e => e.Text).ToArray());
        var prompt = Prompt(s.Model.Requests.Last());
        StringAssert.Contains(prompt, "Windows 11");
        StringAssert.Contains(prompt, "RAW-FILE-ONLY");
        Assert.IsFalse(prompt.Contains("Document-only instruction"));
        await s.Ask("Inspect page", page: """{"page":"RAW-PAGE-ONLY"}""");
        StringAssert.Contains(Prompt(s.Model.Requests.Last()), "RAW-PAGE-ONLY");
        Assert.HasCount(1, s.Queries);
        s.Model.Script = (call, _) => call.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("Resolve Windows E47") : Cited("Restart.");
        await s.Ask("How do I fix it?");
        foreach (var request in s.Model.Requests.TakeLast(2))
        {
            var data = Prompt(request);
            StringAssert.Contains(data, "error E47");
            Assert.IsFalse(data.Contains("RAW-FILE-ONLY") || data.Contains("RAW-PAGE-ONLY"));
        }
    }

    [TestMethod]
    public async Task KnowledgeOrdinalRechecksReadsAcrossInterveningTurnsAndDeniesRevokedList()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("1. Alpha: private\n2. Beta: private");
        await s.Ask("List methods");
        s.Model.Script = (_, _) => Cited("Keep the application running.");
        await s.Ask("Safety precautions?");
        await s.Ask("Explain the second option");
        StringAssert.StartsWith(s.Queries.Last(), "Beta ");
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("private"));
        s.Source.VisitorEligible = false;
        await s.Db.SaveChangesAsync();
        var count = s.Model.Requests.Count;
        var result = await s.Ask("Explain the second option");
        Assert.AreEqual(count, s.Model.Requests.Count);
        StringAssert.Contains(result.Single(e => e.Type == "delta").Text!, "Which item");
    }

    [TestMethod]
    public async Task FailedRewriteReportsIncompleteUsageAndMakesNoSearch()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("First suggestion");
        var first = await s.Ask("Troubleshoot Windows", receipts: false);
        Assert.IsFalse(first.Any(e => e.Type == "usage"));
        s.Model.Script = (_, _) => throw new ClaudeApiException(429, "rate_limit_error", "test");
        var result = await s.Ask("Why does it fail?");
        Assert.IsTrue(result.Single(e => e.Type == "usage").Usage is { Complete: false, Round: 1 });
        Assert.HasCount(1, s.Queries);
        Assert.AreEqual(10L, s.Access.Input);
    }

    [TestMethod]
    public async Task WebSearchBlocksStayInOrdinaryHistoryAndOnlyFinalTextEntersKnowledge()
    {
        using var s = new Scenario();
        var c = new Conversation { AccountId = s.Agent.AccountId, AgentId = s.Agent.Id };
        var id = Guid.NewGuid();
        s.Db.AddRange(
            new ConversationMessage { AccountId = c.AccountId, ConversationId = c.Id, Role = "user", TurnId = id,
                DisplayText = "Search for clients", ContentJson = """[{"type":"text","text":"Search for clients"}]""", Sequence = 1 },
            new ConversationMessage { AccountId = c.AccountId, ConversationId = c.Id, Role = "assistant", TurnId = id,
                DisplayText = "Client X", StopReason = "end_turn", Sequence = 2,
                ContentJson = """[{"type":"server_tool_use","id":"web"},{"type":"web_search_tool_result","tool_use_id":"web","content":"RAW SEARCH"},{"type":"text","text":"Client X"}]""" });
        await s.Db.SaveChangesAsync();
        var tools = await new ConversationService(s.Db, TimeProvider.System).HistoryAsync(c, 8000);
        StringAssert.Contains(tools.Last().ToJsonString(), "RAW SEARCH");
        var safe = ConversationWindow.Data(await s.Retrieval.HistoryAsync(new(s.Agent, "Next", Conversation: c), default));
        StringAssert.Contains(safe, "Client X");
        Assert.IsFalse(safe.Contains("RAW SEARCH"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ToolOnlyRequestWithIrrelevantHitsRoutesBeforeDocumentsAndRunsLookupOnce(bool explicitRoute)
    {
        using var s = new Scenario();
        var index = 0;
        s.Model.Script = (_, _) => ++index switch
        {
            1 => explicitRoute ? FakeClaudeGateway.Text("TOOL_ONLY") : Plan(),
            2 => Plan(),
            _ => FakeClaudeGateway.Text("Standard tier")
        };
        var response = await s.Ask("Check my subscription", tools: true);
        Assert.AreEqual("done", response.Last().Type);
        Assert.AreEqual(1, s.Mcp.Calls);
        Assert.AreEqual(3, response.Count(x => x.Type == "usage"));
        Assert.IsFalse(s.Model.Requests.Any(call => Prompt(call).Contains("DOCUMENT-INJECTION")));
        StringAssert.Contains(Prompt(s.Model.Requests.Last()), "Standard tier");
    }

    [TestMethod]
    public async Task StandaloneWorkflowSwitchPreservesOriginalQuery()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("Start under Scheduling.");
        await s.Ask("Where do I enter a booking?");
        s.Model.Script = (call, _) => call.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("NEW") : Cited("Use Receipts.");
        const string question = "Where do I enter expenses for a contractor under Business travel instead?";
        var events = await s.Ask(question);
        Assert.AreEqual(question, s.Queries.Last());
        Assert.IsTrue(events.Any(x => x.Type == "citation"));
        Assert.HasCount(3, s.Model.Requests);
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("Start under Scheduling"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UncitedDependentReplyGetsOneIsolatedEvidenceRetry(bool supported)
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("Earlier suggestion: select Reset before switching.");
        await s.Ask("How can I change projects?");
        s.PassageCount = 10;
        var calls = 0;
        s.Model.Script = (request, _) => ++calls switch
        {
            1 => FakeClaudeGateway.Text("Reset project selection before switching projects"),
            2 => FakeClaudeGateway.Text("UNVERIFIED REPLY"),
            _ => supported ? Cited("Select Reset.") : FakeClaudeGateway.Text("STILL UNVERIFIED")
        };
        var events = await s.Ask("How do I clear it before switching projects?");
        Assert.AreEqual(3, calls);
        Assert.HasCount(2, s.Queries);
        var retry = s.Model.Requests.Last();
        Assert.IsNull(retry.Tools);
        static int Documents(ClaudeRequest request) => request.Messages.Single()["content"]!.AsArray()
            .Count(block => block!["type"]!.ToString() == "document");
        Assert.AreEqual(10, Documents(s.Model.Requests.ToArray()[^2]));
        Assert.AreEqual(4, Documents(retry));
        StringAssert.Contains(Prompt(retry), "Reset project selection");
        Assert.IsFalse(Prompt(retry).Contains("Earlier suggestion") || Prompt(retry).Contains("UNVERIFIED"));
        Assert.AreEqual(supported, events.Any(e => e.Type == "citation"));
        Assert.IsFalse(events.Any(e => e.Text?.Contains("UNVERIFIED") == true));
        var usage = events.Where(e => e.Type == "usage").Select(e => e.Usage!).ToArray();
        Assert.HasCount(3, usage);
        Assert.IsTrue(usage[2] is { Retried: true, Round: 3 });
        Assert.AreEqual(40L, s.Access.Input);
    }

    [TestMethod]
    public async Task WithdrawalDuringEvidenceRetrySuppressesCitedText()
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("Select your project.");
        await s.Ask("How do I open a project?");
        async IAsyncEnumerable<JsonObject> Withdraw()
        {
            await foreach (var e in Cited("WITHDRAWN")) yield return e;
            s.Source.ApprovalVersion++;
            await s.Db.SaveChangesAsync();
        }
        var calls = 0;
        s.Model.Script = (_, _) => ++calls switch
        {
            1 => FakeClaudeGateway.Text("Close project"),
            2 => FakeClaudeGateway.Text("Uncited"),
            _ => Withdraw()
        };
        var events = await s.Ask("How do I close it?");
        Assert.AreEqual(3, calls);
        Assert.AreEqual(KnowledgeResponseService.Unavailable, events.Single(e => e.Type == "delta").Text);
        Assert.IsFalse(events.Any(e => e.Type == "citation"));
    }

    [TestMethod]
    [DataRow("In twice as many words")]
    [DataRow("Plus court")]
    [DataRow("日本語で")]
    [DataRow("As a table")]
    public async Task AnswerEditsRecheckEvidenceAndNeverInvokeTools(string edit)
    {
        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("Account data is retained for support.");
        await s.Ask("Summarize the privacy policy");
        s.Model.Script = (request, _) => request.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("EDIT privacy policy retention") : Cited("Revised policy summary.");
        var events = await s.Ask(edit, tools: true);
        Assert.AreEqual("privacy policy retention", s.Queries.Last());
        var answer = s.Model.Requests.Last();
        StringAssert.Contains(Prompt(answer), "Account data is retained");
        StringAssert.Contains(Prompt(answer), "DOCUMENT-INJECTION");
        Assert.IsTrue(events.Any(e => e.Type == "citation"));
        Assert.IsTrue(s.Model.Requests.All(x => x.Tools == null));
        Assert.AreEqual(0, s.Mcp.Calls);
        Assert.AreEqual(2, events.Count(e => e.Type == "usage"));
        s.Source.ApprovalVersion++;
        await s.Db.SaveChangesAsync();
        events = await s.Ask("Shorter", tools: true);
        Assert.HasCount(2, s.Queries);
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("Revised policy summary"));
        Assert.IsFalse(events.Any(e => e.Type == "citation"));
    }

    [TestMethod]
    public async Task UncitedOpeningSummaryRetriesWithoutUsingUnsupportedText()
    {
        using var s = new Scenario();
        var attempts = 0;
        s.Model.Script = (_, _) => ++attempts == 1
            ? FakeClaudeGateway.Text(string.Concat(Enumerable.Repeat("UNVERIFIED ", 50)))
            : Cited("A supported summary.");
        var events = await s.Ask("Summarize the policy");
        Assert.AreEqual(2, attempts);
        Assert.HasCount(1, s.Queries);
        Assert.IsTrue(events.Any(e => e.Type == "citation"));
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("UNVERIFIED"));
        Assert.AreEqual(2, events.Count(e => e.Type == "usage"));
    }

    [TestMethod]
    public async Task UncitedOpenerFocusesRetryAndWithholdsSecondUncitedAnswer()
    {
        using var s = new Scenario { PassageCount = 8 };
        s.Model.Script = (_, _) => FakeClaudeGateway.Text(string.Concat(Enumerable.Repeat("UNVERIFIED ", 50)));
        var events = await s.Ask("Explain visitor publication");
        Assert.HasCount(2, s.Model.Requests);
        Assert.HasCount(1, s.Queries);
        var retry = Prompt(s.Model.Requests.Last());
        Assert.IsTrue(retry.Contains("DOCUMENT-INJECTION"));
        Assert.IsTrue(retry.Contains("Visitor publication"));
        Assert.IsTrue(retry.Contains("Background passage 2"));
        Assert.IsFalse(retry.Contains("Background passage 3"));
        Assert.IsFalse(retry.Contains("UNVERIFIED"));
        Assert.IsFalse(events.Any(e => e.Type == "citation" || e.Text?.Contains("UNVERIFIED") == true));
    }

    [TestMethod]
    public async Task TruncatedEditRetriesOnceWithoutReplayingThePartialAnswer()
    {
        static async IAsyncEnumerable<JsonObject> Truncated()
        {
            await foreach (var e in Cited("Partial only."))
            {
                if (e["type"]!.ToString() == "message_delta") e["delta"]!["stop_reason"] = "max_tokens";
                yield return e;
            }
        }

        using var s = new Scenario();
        s.Model.Script = (_, _) => Cited("A documented answer.");
        await s.Ask("Summarize the policy");
        var attempts = 0;
        s.Model.Script = (request, _) => request.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("DOUBLE policy") : ++attempts == 1 ? Truncated() : Cited("Complete answer with additional supported detail.");
        var events = await s.Ask("Double the length", tools: true);
        Assert.AreEqual(2, attempts);
        Assert.IsFalse(Prompt(s.Model.Requests.Last()).Contains("Partial only"));
        Assert.IsTrue(events.Any(e => e.Type == "citation"));
        Assert.AreEqual(3, events.Count(e => e.Type == "usage"));
        Assert.AreEqual(0, s.Mcp.Calls);
    }

    [TestMethod]
    [DataRow(25, 0, 2, true)]
    [DataRow(20, 0, 1, true)]
    [DataRow(10, 20, 2, true)]
    [DataRow(30, 20, 2, true)]
    [DataRow(5, 8, 2, false)]
    public async Task DoubleLengthUsesVisibleWordsAndAtMostOneRetry(int first, int next, int calls, bool cited)
    {
        var sink = new Sink();
        using var s = new Scenario(sink);
        s.Model.Script = (_, _) => Cited("- **One** two three four five six seven eight nine ten.");
        await s.Ask("Summarize the privacy policy");
        var attempts = 0;
        s.Model.Script = (request, _) => request.MaxTokens == KnowledgeFollowups.RewriteTokens
            ? FakeClaudeGateway.Text("DOUBLE privacy policy")
            : ++attempts == 2 && next == 0 ? FakeClaudeGateway.Text("UNCITED")
            : Cited(string.Join(" ", Enumerable.Repeat("detail", attempts == 1 ? first : next)) + ".");
        var events = await s.Ask("In twice as many words", tools: true);
        Assert.AreEqual(calls, attempts);
        Assert.AreEqual(cited, events.Any(e => e.Type == "citation"));
        Assert.AreEqual(calls + 1, events.Count(e => e.Type == "usage"));
        var report = TraceReport.Read(sink.Rows.Last().Payload)!;
        Assert.AreEqual("Expand previous answer", report.Intent);
        var detail = sink.Latest!;
        Assert.IsNull(detail.Query);
        Assert.AreEqual("Question and answer", detail.History.Single().Answer);
        Assert.IsNull(detail.History.Single().TurnId);
        Assert.IsFalse(JsonSerializer.Serialize(detail).Contains("privacy policy"));
        Assert.AreEqual(10, report.PreviousWords);
        Assert.AreEqual(1, report.Included);
        Assert.AreEqual(calls + 1, report.Calls.Count);
        Assert.AreEqual(calls - 1, report.Calls.Count(x => x.Retry == "Expansion length"));
        Assert.IsFalse(sink.Rows.Last().Payload.Contains("privacy policy"));
        Assert.AreEqual("privacy policy", s.Queries.Last());
        Assert.IsFalse(s.Model.Requests[0].LowEffort || s.Model.Requests[1].LowEffort);
        Assert.IsTrue(s.Model.Requests.Skip(2).All(r => r.LowEffort && r.Tools == null));
        StringAssert.Contains(s.Model.Requests[2].System.Last()["text"]!.ToString(), "20 words");
        if (attempts == 2)
        {
            var retry = s.Model.Requests.Last().System.Last()["text"]!.ToString();
            StringAssert.Contains(retry, first > 20 ? "18 words" : "21 words");
            Assert.IsFalse(retry.Contains("20 words"));
        }
        Assert.AreEqual(0, s.Mcp.Calls);
    }

    [TestMethod]
    public void ExpansionCanDropOnlyOptionalTrailingDetailWithItsCitations()
    {
        const string core = "One two three four five six seven eight nine ten.";
        const string extra = "\n\n+ More supporting detail here.";
        var input = new KnowledgeReply(core + extra, core + "⟦1⟧" + extra + "⟦2⟧",
            [new(1, "https://example.org/1", "First", ""), new(2, "https://example.org/2", "Second", "")]);
        var result = KnowledgeResponseService.FitExpansion(input, 5);
        Assert.AreEqual(core, result.Text);
        Assert.AreEqual(core + "⟦1⟧", result.DisplayText);
        Assert.HasCount(1, result.Sources);
        var required = input with { DisplayText = input.DisplayText + "\nRequired caveat." };
        Assert.AreSame(required, KnowledgeResponseService.FitExpansion(required, 5));
        Assert.AreSame(input, KnowledgeResponseService.FitExpansion(input, 7));
    }

    [TestMethod]
    public void RepeatedClippingKeepsOriginalLengthButRedactionDropsIt()
    {
        var item = new Exchange("question", string.Concat(Enumerable.Repeat("word ", 500)), []);
        var bound = ConversationWindow.Bound(ConversationWindow.Bound([item])).Single();
        Assert.AreEqual(1600, bound.Answer.Length);
        Assert.AreEqual(500, bound.Words);
        Assert.AreEqual(0, bound.ForTools().Words);
    }

    [TestMethod]
    public void HelpIndexesPublicArticlesWithTheManual()
    {
        using var reader = new StreamReader(Blabbo.Web.Services.HelpManualWorker.OpenManual());
        var text = reader.ReadToEnd();
        StringAssert.Contains(text, "# Privacy policy");
        StringAssert.Contains(text, "## Privacy policy — Operator access and retention");
        StringAssert.Contains(text, "Authorized Blabbo operators may access");
        StringAssert.Contains(text, "# Terms of service");
        StringAssert.Contains(text, "may incur charges on your accounts");
        Assert.IsFalse(text.Contains("asp-page="));
    }
}
