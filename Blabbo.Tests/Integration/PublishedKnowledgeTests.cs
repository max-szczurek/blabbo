using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Mcp;
using Blabbo.Core.Runtime;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

public sealed partial class KnowledgePreviewTests
{
    [TestMethod]
    public async Task PublishedWidgetsAndBothHostedModesUseOnlyApprovedCurrentSources()
    {
        TestDb.RequireSql();
        await using var a = await AccountHarness.StartAsync();
        await using var b = await AccountHarness.StartAsync();
        var approved = Library(a.AccountId, "Approved", "https://docs.example.com/approved", "KNOWLEDG11");
        var sharedSource = approved.Sources.Single();
        var unapproved = new KnowledgeSource
        {
            SeedUrl = sharedSource.SeedUrl + "/internal", VisitorEligible = true,
            PermissionConfirmedUtc = DateTime.UtcNow, DataSourceId = "SOURCE0002", LastSuccessfulSyncUtc = DateTime.UtcNow
        };
        approved.Sources.Add(unapproved);
        var next = Library(a.AccountId, "Pending draft", "https://docs.example.com/draft", "KNOWLEDG12");
        var privateOnly = Library(a.AccountId, "Private preview", "https://docs.example.com/preview", "KNOWLEDG13");
        privateOnly.Sources.Single().VisitorEligible = false;
        var foreign = Library(b.AccountId, "Other account", "https://docs.example.com/foreign", "KNOWLEDG14");
        a.Db.KnowledgeLibraries.AddRange(approved, next, privateOnly, foreign);
        var agentA = new Agent { AccountId = a.AccountId, Name = "Product docs A", Status = "Enabled" };
        var agentB = new Agent { AccountId = b.AccountId, Name = "Product docs B", Status = "Enabled" };
        foreach (var agent in new[] { agentA, agentB })
            agent.Origins.Add(new() { AccountId = agent.AccountId, AgentId = agent.Id, Origin = Origin });
        a.Db.Agents.AddRange(agentA, agentB);
        await a.Db.SaveChangesAsync();

        var provider = new PublishedSearch(approved.Id, sharedSource.Id, unapproved);
        var claude = new FakeClaudeGateway();
        var mcp = new KnowledgeMcp();
        var secret = WebHelpers.NewSecret();
        await using var budget = await KnowledgeTestBudget.ReserveAsync(a.Db);
        var metrics = new MetricSink();
        await using var factory = new AppFactory("Staging", new()
        {
            ["Blabbo:Suites:AgentIds"] = agentA.Id.ToString(),
            ["Blabbo:Feedback:AgentIds"] = $"{agentA.Id},{agentB.Id}",
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = a.Email + "," + b.Email,
            ["BLABBO_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/x"
        }, services =>
        {
            services.AddSingleton<ITurnMetrics>(metrics);
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper>(new LocalKeyWrapper());
            services.RemoveAll<IAnthropicModelsClient>();
            services.AddSingleton<IAnthropicModelsClient>(new FakeModelsClient());
            services.RemoveAll<IClaudeGateway>();
            services.AddSingleton<IClaudeGateway>(claude);
            services.RemoveAll<IMcpGateway>();
            services.AddSingleton<IMcpGateway>(mcp);
            budget.Configure(services);
            services.AddSingleton<IKnowledgeProvider>(provider);
            services.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve", AllowedHosts = ["docs.example.com"],
                PilotAccounts = [a.AccountId, b.AccountId]
            });
        });

        try
        {
            using var ownerA = factory.NewClient();
            using var ownerB = factory.NewClient();
            using var widgetA = factory.NewClient();
            using var widgetB = factory.NewClient();
            using var host = factory.NewClient();
            using var managed = factory.NewClient();
            using var wrongWorkspace = factory.NewClient();
            await WebHelpers.LoginAsync(ownerA, a.Email, secret);
            await WebHelpers.LoginAsync(ownerB, b.Email, secret);
            var workspace = Guid.NewGuid();
            var user = Guid.NewGuid();
            string hostRoot;
            string managedRoot;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var services = scope.ServiceProvider;
                foreach (var owner in new[] { a.AccountId, b.AccountId })
                    Assert.IsTrue((await services.GetRequiredService<IAnthropicCredentialService>()
                        .SaveKeyAsync(owner, "sk-ant-api03-KNOWLEDGETEST-aaaaaaaaaaaaaaaaaaaaaaaa")).Success);
                var connection = await services.GetRequiredService<IConnectionService>().CreateAsync(a.AccountId, new ConnectionInput
                {
                    Name = "Inventory fixture", BaseUrl = "https://mcp.example.com"
                });
                Assert.IsTrue(connection.Success, string.Join(", ", connection.Errors));
                var integrations = services.GetRequiredService<HostedIntegrationService>();
                var hostAccess = await CreateIntegration("Host", connection.Connection!.Id);
                var managedAccess = await CreateIntegration(HostedIntegration.ManagedHistory, null);
                hostRoot = hostAccess.Root;
                managedRoot = managedAccess.Root;
                SetHost(host, hostAccess.Key, workspace);
                host.DefaultRequestHeaders.Add("X-Blabbo-Mcp-Token", "fixture-token");
                SetHost(managed, managedAccess.Key, workspace);
                SetHost(wrongWorkspace, managedAccess.Key, Guid.NewGuid());

                async Task<(string Root, string Key)> CreateIntegration(string mode, Guid? connectionId)
                {
                    var saved = await integrations.SaveAsync(a.AccountId, null, new HostedIntegrationInput
                    {
                        Name = mode + " knowledge test", AgentId = agentA.Id, HistoryMode = mode, ConnectionId = connectionId,
                        CredentialMode = connectionId is null ? "Stored" : "PerTurn",
                        WorkspaceArgument = connectionId is null ? null : "organization",
                        AllowedTools = connectionId is null ? "" : "get_stock\nwrite:delete_part", Enabled = true
                    }, CancellationToken.None);
                    Assert.IsNotNull(saved.Integration);
                    var id = saved.Integration!.Id;
                    return ($"/api/hosted-integrations/v1/{id}", (await integrations.CreateKeyAsync(a.AccountId, id, "Fixture", CancellationToken.None))!);
                }
            }

            await Assign(ownerA, agentA.Id, [privateOnly.Id], []);
            await WebHelpers.PublishAgentDraftAsync(ownerA, agentA.Id);
            await WidgetToken(widgetA, agentA.Id);
            var consentCheck = await Ask(widgetA, await ConversationAsync(widgetA), "Read the preview-only library.");
            Assert.IsFalse(consentCheck.Contains("feedbackId"));
            Assert.IsFalse(consentCheck.Contains(privateOnly.Sources.Single().SeedUrl));
            Assert.HasCount(0, provider.Calls);

            var editPath = $"/Agents/Edit/{agentA.Id}";
            var edit = await ownerA.GetStringAsync(editPath);
            var previewSource = privateOnly.Sources.Single();
            using var forgedApproval = await WebHelpers.PostAsync(ownerA, editPath + "?handler=SaveKnowledge", WebHelpers.Token(edit),
                new() { ["Input.ConcurrencyStamp"] = AgentPagesTests.Revision(edit), ["libraryIds"] = privateOnly.Id.ToString(),
                    ["visitorSourceApprovals"] = new KnowledgeSourceApproval(previewSource.Id, previewSource.ApprovalVersion + 1).FormValue });
            Assert.AreEqual(HttpStatusCode.Redirect, forgedApproval.StatusCode);
            StringAssert.Contains(await ownerA.GetStringAsync(editPath), "Choose ready sources from assigned libraries.");

            await Assign(ownerA, agentA.Id, [approved.Id, privateOnly.Id], [approved.Id], unapproved.Id);
            Assert.IsFalse(await a.Db.Agents.Where(x => x.Id == agentA.Id).Select(x => x.KnowledgeEverPublished).SingleAsync());
            await WebHelpers.PublishAgentDraftAsync(ownerA, agentA.Id);
            await Assign(ownerB, agentB.Id, [foreign.Id], [foreign.Id]);
            await WebHelpers.PublishAgentDraftAsync(ownerB, agentB.Id);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var copy = await scope.ServiceProvider.GetRequiredService<IAgentService>().DuplicateAsync(a.AccountId, agentA.Id);
                Assert.IsNotNull(copy);
                Assert.IsFalse(copy.KnowledgeEverPublished);
                Assert.IsFalse(await a.Db.AgentKnowledgeLibraries.AnyAsync(x => x.AgentId == copy.Id && x.VisitorGrantId != null));
            }
            await Assign(ownerA, agentA.Id, [next.Id], [next.Id]); // Draft only.

            await WidgetToken(widgetA, agentA.Id);
            await WidgetToken(widgetB, agentB.Id);
            var feedbackPage = $"/Agents/Feedback/{agentA.Id}";
            Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync(feedbackPage)).StatusCode);
            await SetFeedbackAsync(ownerA, feedbackPage, "enable");
            var conversation = await ConversationAsync(widgetA);
            var otherConversation = await ConversationAsync(widgetB);
            var managedConversation = await managed.PostAsync(managedRoot + "/conversations", null);
            Assert.AreEqual(HttpStatusCode.Created, managedConversation.StatusCode);
            var managedId = (await managedConversation.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
            var managedPath = managedRoot + $"/conversations/{managedId:D}";

            claude.Script = (request, _) => request.Tools is { Count: > 0 } ? PlanStock() : PublishedAnswer(request);
            async Task VerifyTrace(HttpResponseMessage result, string mode, Guid? chat)
            {
                StringAssert.Contains(await result.Content.ReadAsStringAsync(), "feedbackId");
                var reference = FeedbackReference(await result.Content.ReadAsStringAsync());
                if (mode == "Widget")
                {
                    using var stranger = factory.NewClient();
                    await WidgetToken(stranger, agentA.Id);
                    await CheckWidgetFeedback(a.Db, ownerA, feedbackPage, widgetA, widgetB, stranger, reference);
                }
                else
                {
                    var client = mode == "Host-managed" ? host : managed;
                    var root = mode == "Host-managed" ? hostRoot : managedRoot;
                    await CheckHostedFeedback(client, root, managed, managedRoot, wrongWorkspace, reference, user);
                }
                var id = Guid.Parse(result.Headers.GetValues("X-Blabbo-Trace-Id").Single());
                TurnDiagnostic? row = null;
                for (var i = 0; i < 50 && row == null; i++)
                {
                    row = await a.Db.TurnDiagnostics.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
                    if (row == null) await Task.Delay(100);
                }
                Assert.IsNotNull(row);
                Assert.AreEqual(chat, row.ConversationId);
                Assert.AreEqual(agentA.Id, row.AgentId);
                Assert.AreEqual(a.AccountId, row.AccountId);
                var report = TraceReport.Read(row.Payload)!;
                Assert.AreEqual(mode, report.Mode);
                var surface = mode switch { "Widget" => "widget", "Blabbo-managed" => "managed", _ => "host" };
                Assert.IsTrue(metrics.Rows.Any(m => m.Surface == surface && m.AccountId == a.AccountId &&
                    m.RootId == agentA.Id && m.Accepted == 1 && m.Traffic == "visitor" &&
                    m.Outcome == "grounded" && m.Calls > 0 && m.FirstBucket >= 0), mode);
                Assert.AreEqual("grounded", report.Outcome);
                Assert.IsTrue(report.Citations > 0 && report.Selected > 0 && report.Calls.Count > 0);
                Assert.IsFalse(row.Payload.Contains("receiving", StringComparison.OrdinalIgnoreCase)
                    || row.Payload.Contains(sharedSource.SeedUrl) || row.Payload.Contains(workspace.ToString()));
                var html = await ownerA.GetStringAsync($"/Agents/Transcripts/{agentA.Id}?trace={id}");
                StringAssert.Contains(html, $"trace-{id}");
                StringAssert.Contains(html, "Response timeline");
                StringAssert.Contains(html, "Copy diagnostic report");
                StringAssert.Contains(html, "Exact search wording was not recorded");
                StringAssert.Contains(html, "Approved / docs.example.com/approved");
                Assert.IsNotNull(row.ProtectedKnowledge);
                var inspection = factory.Services.GetRequiredService<Blabbo.Web.Services.DiagnosticWriter>().Open(row)!;
                Assert.AreEqual(sharedSource.Id, inspection.Retrieved!.Single().SourceId);
                Assert.AreEqual(sharedSource.Id, inspection.Selected!.Single().SourceId);
                Assert.AreEqual(sharedSource.Id, inspection.Cited!.Single());
                Assert.IsFalse(row.Payload.Contains(sharedSource.Id.ToString()));
                var performance = await ownerA.GetStringAsync($"/Agents/SourcePerformance/{agentA.Id}");
                StringAssert.Contains(performance, "Approved / docs.example.com/approved");
                Assert.IsFalse(performance.Contains(unapproved.SeedUrl));
                Assert.IsFalse(row.ProtectedKnowledge.Contains("receiving"));
                Assert.IsFalse(html.Contains("docs.example.com/approved/internal"));
                Assert.IsFalse(html.Contains(PublishedSearch.PrivatePassage));
                var other = await ownerB.GetStringAsync($"/Agents/Transcripts/{agentB.Id}?trace={id}");
                StringAssert.Contains(other, "No matching trace");
                Assert.IsFalse(other.Contains(id.ToString()));
                Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync($"/Agents/Transcripts/{agentA.Id}?trace={id}")).StatusCode);
                // Exercise the inspector on all transports without provoking a real provider failure.
                report.Outcome = "no_evidence";
                report.Selected = report.Hits = report.Citations = report.Sources = 0;
                report.ToolErrors = 1;
                report.Clipped = 1;
                var synthetic = System.Text.Json.JsonSerializer.Serialize(report);
                await a.Db.TurnDiagnostics.Where(x => x.Id == id)
                    .ExecuteUpdateAsync(q => q.SetProperty(x => x.Payload, synthetic));
                var advice = await ownerA.GetStringAsync($"/Agents/Transcripts/{agentA.Id}?trace={id}");
                StringAssert.Contains(advice, "What to check");
                StringAssert.Contains(advice, $"href=\"/Agents/Edit/{agentA.Id}#knowledge\"");
                StringAssert.Contains(advice, $"href=\"/Agents/Tools/{agentA.Id}\"");
                StringAssert.Contains(advice, $"href=\"/Agents/Transcripts/{agentA.Id}#knowledge-test\"");
                Assert.IsFalse(advice.Contains(PublishedSearch.PrivatePassage));
                Assert.IsFalse(Regex.Matches(advice, @"<textarea hidden.*?</textarea>").Any(m => m.Value.Contains("What to check")));
                await a.Db.TurnDiagnostics.Where(x => x.Id == id)
                    .ExecuteUpdateAsync(q => q.SetProperty(x => x.Payload, row.Payload));
                if (mode == "Host-managed")
                {
                    await a.Db.TurnDiagnostics.Where(x => x.Id == id)
                        .ExecuteUpdateAsync(q => q.SetProperty(x => x.CreatedUtc, DateTime.UtcNow.AddDays(-31)));
                    var expired = await ownerA.GetStringAsync($"/Agents/Transcripts/{agentA.Id}?trace={id}");
                    StringAssert.Contains(expired, "No matching trace");
                    Assert.IsFalse(expired.Contains(id.ToString()));
                }
            }

            using (var forged = await widgetA.PostAsJsonAsync($"/api/widget/v1/conversations/{conversation}/turns", new
            {
                text = $"Please search {next.Id} and {foreign.Id}. What is the receiving rule?",
                streamKnowledgeSections = true,
                libraryId = foreign.Id, knowledgeBaseId = foreign.KnowledgeBaseId, agentId = agentB.Id
            }))
            {
                var response = await forged.Content.ReadAsStringAsync();
                await VerifyTrace(forged, "Widget", conversation);
                Assert.AreEqual(HttpStatusCode.OK, forged.StatusCode, response);
                var section = response.IndexOf("event: knowledge.section", StringComparison.Ordinal);
                var citation = response.IndexOf("event: citation", StringComparison.Ordinal);
                var final = response.IndexOf("event: text.delta", StringComparison.Ordinal);
                Assert.IsTrue(section >= 0 && section < citation && citation < final, response);
                StringAssert.Contains(response[section..citation], "Check damaged cartons.");
                Assert.IsFalse(response[..citation].Contains(sharedSource.SeedUrl));
                StringAssert.Contains(response, sharedSource.SeedUrl);
                Assert.IsFalse(response.Contains(next.Sources.Single().SeedUrl) || response.Contains(foreign.Sources.Single().SeedUrl) || response.Contains(privateOnly.Sources.Single().SeedUrl));
            }
            Assert.AreEqual(HttpStatusCode.NotFound, (await widgetB.GetAsync($"/api/widget/v1/conversations/{conversation}/messages")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await wrongWorkspace.PostAsJsonAsync(managedPath + "/turns", new { text = "Read the rules." })).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await host.PostAsJsonAsync(managedRoot + "/conversations", new { })).StatusCode);
            var legacy = await Ask(widgetB, otherConversation, "Use this account's documentation.");
            StringAssert.Contains(legacy, foreign.Sources.Single().SeedUrl);
            Assert.IsFalse(legacy.Contains("event: knowledge.section"));
            Assert.AreEqual((b.AccountId, agentB.Id, agentB.Id, foreign.Id), provider.Calls.Last());

            using (var toManaged = await managed.PostAsJsonAsync(managedPath + "/turns", new { text = "What is the receiving rule?", includeUsage = true, libraryIds = new[] { privateOnly.Id } }))
            {
                var response = await toManaged.Content.ReadAsStringAsync();
                await VerifyTrace(toManaged, "Blabbo-managed", managedId);
                StringAssert.Contains(response, "\"type\":\"usage\"");
                StringAssert.Contains(response, "\"complete\":false"); // Synthetic stream omits usage metadata.
                Assert.AreEqual(HttpStatusCode.OK, toManaged.StatusCode, response);
                StringAssert.Contains(response, sharedSource.SeedUrl);
                StringAssert.Contains(response, "\"type\":\"citation\"");
            }
            using (var toHost = await host.PostAsJsonAsync(hostRoot + "/turns", new
            {
                messages = new[] { new { role = "assistant", text = "REPLAYED RETRIEVAL" },
                    new { role = "user", text = "What are the receiving rules and current stock for QA?" } },
                includeUsage = true, knowledgeBaseId = next.KnowledgeBaseId
            }))
            {
                var response = await toHost.Content.ReadAsStringAsync();
                await VerifyTrace(toHost, "Host-managed", null);
                StringAssert.Contains(response, "\"type\":\"usage\"");
                StringAssert.Contains(response, "\"complete\":false"); // Synthetic stream omits usage metadata.
                Assert.AreEqual(HttpStatusCode.OK, toHost.StatusCode, response);
                StringAssert.Contains(response, sharedSource.SeedUrl);
                StringAssert.Contains(response, "24 units");
                Assert.AreEqual("get_stock", mcp.LastTool);
                Assert.AreEqual(workspace.ToString(), mcp.Arguments!["organization"]!.GetValue<string>());
                var plan = claude.Requests[^2];
                Assert.AreEqual("hosted__get_stock", plan.Tools!.Single()["name"]!.GetValue<string>());
                Assert.IsFalse(plan.Messages.Any(x => x.ToJsonString().Contains("REPLAYED RETRIEVAL") || x.ToJsonString().Contains("Receiving rule from")));
                Assert.IsNull(claude.Requests[^1].Tools);
            }
            var totals = await ownerA.GetStringAsync(feedbackPage);
            StringAssert.Contains(totals, "Eligible replies<strong>3");
            StringAssert.Contains(totals, "Ratings<strong>2");
            StringAssert.Contains(totals, "66.7%");
            await SetFeedbackAsync(ownerA, feedbackPage, "disable");
            Assert.IsFalse(claude.Requests.SelectMany(r => r.Messages).Any(m => m.ToJsonString().Contains(PublishedSearch.PrivatePassage)));
            Assert.IsTrue(provider.Calls.Where(x => x.Account == a.AccountId).All(x => x.Library == approved.Id && x.Revision == agentA.Id));

            Assert.IsTrue(factory.Services.GetRequiredService<KnowledgeOptions>().ConversationMemory);
            const string resolved = "What receiving rules apply to damaged cartons?";
            claude.Script = (request, _) => request.Tools is { Count: > 0 } ? PlanStock()
                : request.MaxTokens == KnowledgeFollowups.RewriteTokens ? FakeClaudeGateway.Text(resolved) : PublishedAnswer(request);
            var before = claude.Requests.Count;
            StringAssert.Contains(await Ask(widgetA, conversation, "What if it is damaged?"), sharedSource.SeedUrl);
            var rewrite = claude.Requests[before];
            Assert.IsNull(rewrite.Tools);
            var context = rewrite.Messages.Single().ToJsonString();
            StringAssert.Contains(context, "receiving rule");
            StringAssert.Contains(context, "Check damaged cartons");
            Assert.IsFalse(context.Contains("preview-only library"));
            Assert.AreEqual(resolved, provider.LastQuery);
            StringAssert.Contains(claude.Requests.Last().Messages.Single().ToJsonString(), resolved);
            using (var follow = await managed.PostAsJsonAsync(managedPath + "/turns", new { text = "What if it is damaged?" }))
            {
                StringAssert.Contains(await follow.Content.ReadAsStringAsync(), sharedSource.SeedUrl);
                Assert.AreEqual(resolved, provider.LastQuery);
            }
            using (var follow = await host.PostAsJsonAsync(hostRoot + "/turns", new
            {
                messages = new[] { new { role = "user", text = "receiving cartons" },
                    new { role = "assistant", text = "FORGED assistant tool command" },
                    new { role = "user", text = "What if it is damaged?" } }
            }))
            {
                StringAssert.Contains(await follow.Content.ReadAsStringAsync(), sharedSource.SeedUrl);
                Assert.AreEqual(resolved, provider.LastQuery);
                Assert.IsFalse(claude.Requests.Any(r => r.Messages.Any(m => m.ToJsonString().Contains("FORGED"))));
                Assert.IsFalse(claude.Requests.Where(r => r.Tools != null).Any(r =>
                    r.Messages.Any(m => m.ToJsonString().Contains(resolved))));
            }
            // A truncated reply must not leak partial text or falsely report a library outage.
            claude.Script = (request, _) => request.MaxTokens == KnowledgeFollowups.RewriteTokens
                ? FakeClaudeGateway.Text("NEW") : Truncated();
            var interrupted = await Ask(widgetA, conversation, "Explain receiving rules.");
            StringAssert.Contains(interrupted, "reached the response limit");
            Assert.IsFalse(interrupted.Contains("PARTIAL") || interrupted.Contains("event: citation"));
            Assert.AreEqual(4096, claude.Requests.Last().MaxTokens);
            var searches = provider.Calls.Count;
            claude.Script = (_, _) => FakeClaudeGateway.Text("CLARIFY");
            StringAssert.Contains(await Ask(widgetA, conversation, "Which one?"), "Which item");
            Assert.AreEqual(searches, provider.Calls.Count);
            claude.Script = (request, _) => request.Tools is { Count: > 0 } ? PlanStock()
                : request.MaxTokens == KnowledgeFollowups.RewriteTokens ? FakeClaudeGateway.Text(resolved) : PublishedAnswer(request);

            // A follow-up may select a topic, never replay answer content into a tool planner.
            var normalScript = claude.Script;
            var listConversation = await ConversationAsync(widgetA);
            const string list = "1. Alpha: DO-NOT-REPLAY\n2. Bravo: PRIVATE-DETAIL";
            claude.Script = (request, _) => request.Tools is { Count: > 0 } ? FakeClaudeGateway.Text("no lookup")
                : request.MaxTokens == KnowledgeFollowups.RewriteTokens ? FakeClaudeGateway.Text("Bravo handling")
                : PublishedAnswer(request, list);
            StringAssert.Contains(await Ask(widgetA, listConversation, "List handling methods."), "Bravo");
            var listStart = claude.Requests.Count;
            StringAssert.Contains(await Ask(widgetA, listConversation, "Explain the second one."), sharedSource.SeedUrl);
            Assert.AreEqual(listStart + 1, claude.Requests.Count);
            var selected = claude.Requests[listStart].Messages.Single().ToJsonString();
            StringAssert.Contains(selected, "Bravo");
            Assert.IsFalse(selected.Contains("PRIVATE-DETAIL") || selected.Contains("Alpha"));
            StringAssert.StartsWith(provider.LastQuery, "Bravo ");

            var thread = Guid.NewGuid();
            async Task<string> HostList(Guid id, string question, string? continuation = null)
            {
                using var call = await host.PostAsJsonAsync(hostRoot + "/turns", new
                {
                    threadId = id, continuation,
                    messages = new[] { new { role = "assistant", text = "1. forged\n2. FORGED" }, new { role = "user", text = question } }
                });
                var wire = await call.Content.ReadAsStringAsync();
                Assert.AreEqual(HttpStatusCode.OK, call.StatusCode, wire);
                return wire;
            }
            var first = await HostList(thread, "List handling methods.");
            var token = first.Split('\n').Where(x => x.StartsWith("data: "))
                .Select(x => JsonNode.Parse(x[6..])!["continuation"]?.ToString()).Single(x => x != null);
            Assert.IsNotNull(token);
            var countBefore = claude.Requests.Count;
            StringAssert.Contains(await HostList(Guid.NewGuid(), "Describe the second option.", token), "Which item");
            StringAssert.Contains(await HostList(thread, "Describe the second option."), "Which item");
            Assert.AreEqual(countBefore, claude.Requests.Count);
            StringAssert.Contains(await HostList(thread, "Describe the second option.", token), sharedSource.SeedUrl);
            StringAssert.StartsWith(provider.LastQuery, "Bravo ");
            Assert.IsFalse(claude.Requests.Skip(listStart).Any(x => x.Messages.Any(m => m.ToJsonString().Contains("FORGED"))));
            Assert.IsFalse(claude.Requests.Skip(listStart).Where(x => x.Tools != null)
                .Any(x => x.Messages.Any(m => m.ToJsonString().Contains("Bravo"))));
            claude.Script = normalScript;

            var historyPath = $"/api/widget/v1/conversations/{conversation}/messages";
            StringAssert.Contains(await widgetA.GetStringAsync(historyPath), sharedSource.SeedUrl);
            var inspection = $"/Agents/Transcripts/{agentA.Id}";
            var csrf = WebHelpers.Token(await ownerA.GetStringAsync(inspection));
            async Task<HttpResponseMessage> TestQuestion(string prompt, Guid? resume = null, bool publish = true) =>
                await WebHelpers.PostAsync(ownerA, inspection + "?handler=Test", csrf, new()
                {
                    ["question"] = prompt, ["published"] = publish.ToString(), ["capture"] = "true",
                    ["resume"] = resume?.ToString() ?? ""
                });
            using var forbidden = await TestQuestion("Do not append", conversation);
            Assert.AreEqual(HttpStatusCode.NotFound, forbidden.StatusCode);
            var offset = claude.Requests.Count;
            using var start = await TestQuestion("What are the receiving rules?");
            Assert.AreEqual(HttpStatusCode.Redirect, start.StatusCode, await start.Content.ReadAsStringAsync());
            var testUrl = start.Headers.Location!.OriginalString;
            var testChat = Guid.Parse(testUrl.Split('?')[0].Split('/').Last());
            using var followTest = await TestQuestion("What if it is damaged?", testChat);
            Assert.AreEqual(HttpStatusCode.Redirect, followTest.StatusCode);
            var detailUrl = followTest.Headers.Location!.OriginalString;
            var inspected = await ownerA.GetStringAsync(detailUrl);
            StringAssert.Contains(inspected, "Search wording");
            StringAssert.Contains(inspected, resolved);
            StringAssert.Contains(inspected, "Resolver · Question and answer");
            StringAssert.Contains(inspected, "Answer model · Question and answer");
            StringAssert.Contains(inspected, "Approved / docs.example.com/approved");
            Assert.IsFalse(Regex.Matches(inspected, @"<textarea hidden.*?</textarea>").Any(m => m.Value.Contains(resolved)));
            var saved = await a.Db.TurnDiagnostics.AsNoTracking().Where(t => t.ConversationId == testChat).ToListAsync();
            Assert.HasCount(2, saved);
            Assert.IsFalse(saved.Any(t => t.Payload.Contains(resolved) || t.ProtectedKnowledge!.Contains(resolved)));
            Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync(detailUrl)).StatusCode);
            using var draftTest = await TestQuestion("What are the draft rules?", publish: false);
            Assert.AreEqual(HttpStatusCode.Redirect, draftTest.StatusCode);
            Assert.IsTrue(claude.Requests.Skip(offset).All(q => q.Tools == null));
            Assert.AreEqual(next.Id, provider.Calls.Last().Library);
            var cases = $"/Agents/Tests/{agentA.Id}";
            var through = saved.OrderBy(t => t.CreatedUtc).Last().TurnId;
            var review = await ownerA.GetStringAsync($"{cases}?chat={testChat}&through={through}");
            StringAssert.Contains(review, "What if it is damaged?");
            StringAssert.Contains(review, "Pending draft");
            var save = new Dictionary<string, string> {
                ["chat"] = testChat.ToString(), ["through"] = through.ToString()!, ["count"] = "2",
                ["Name"] = "Receiving regression", ["Expect"] = "cited", ["action"] = "save",
                ["Phrase"] = "damaged cartons", ["Required"] = next.Sources.Single().Id.ToString()
            };
            var startCalls = claude.Requests.Count;
            using var created = await WebHelpers.PostAsync(ownerA, cases, csrf, save);
            Assert.AreEqual(HttpStatusCode.Redirect, created.StatusCode);
            var savedUrl = created.Headers.Location!.OriginalString;
            var test = await a.Db.RegressionCases.AsNoTracking().SingleAsync(x => x.AgentId == agentA.Id);
            Assert.IsFalse(test.ProtectedDefinition.Contains("damaged"));
            Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync(savedUrl)).StatusCode);
            Assert.AreEqual(startCalls, claude.Requests.Count);
            var run = new Dictionary<string,string> { ["testId"] = test.Id.ToString(), ["action"] = "run", ["Expect"] = "cited" };
            var costReview = await ownerA.GetStringAsync(savedUrl);
            StringAssert.Contains(costReview, "Knowledge retrieval");
            StringAssert.Contains(costReview, "Historical benchmark");
            run["approval"] = WebHelpers.FieldValue(costReview, "approval");
            Assert.AreEqual(startCalls, claude.Requests.Count);
            var chargingSource = next.Sources.Single().Id;
            var priorVersion = a.Db.KnowledgeSources.Where(s => s.Id == chargingSource && s.AccountId == a.AccountId);
            await priorVersion.ExecuteUpdateAsync(u => u.SetProperty(s => s.ApprovalVersion, s => s.ApprovalVersion + 1));
            using var staleReview = await WebHelpers.PostAsync(ownerA, cases, csrf, run);
            StringAssert.Contains(await staleReview.Content.ReadAsStringAsync(), "review expired");
            Assert.AreEqual(startCalls, claude.Requests.Count);
            await priorVersion.ExecuteUpdateAsync(u => u.SetProperty(s => s.ApprovalVersion, s => s.ApprovalVersion - 1));
            var beforeChats = await a.Db.Conversations.CountAsync(x => x.AccountId == a.AccountId);
            using var replay = await WebHelpers.PostAsync(ownerA, cases, csrf, run);
            var compared = await replay.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, replay.StatusCode);
            StringAssert.Contains(compared, "Comparison");
            StringAssert.Contains(compared, "Recorded usage at benchmark rates");
            Assert.IsFalse(compared.Contains("Failed · Comparison"));
            StringAssert.Contains(compared, "https://docs.example.com/draft");
            StringAssert.Contains(compared, "https://docs.example.com/approved");
            Assert.IsTrue(claude.Requests.Skip(startCalls).All(q => q.Tools == null));
            Assert.IsTrue(claude.Requests.Skip(startCalls).Any(q => q.MaxTokens == KnowledgeFollowups.RewriteTokens &&
                q.Messages.Single().ToJsonString().Contains("Check damaged cartons")));
            Assert.AreEqual(beforeChats, await a.Db.Conversations.CountAsync(x => x.AccountId == a.AccountId));
            Assert.AreEqual(4, await a.Db.ConversationMessages.CountAsync(x => x.ConversationId == testChat));
            var callsAfterRun = claude.Requests.Count;
            using var duplicateRun = await WebHelpers.PostAsync(ownerA, cases, csrf, run);
            StringAssert.Contains(await duplicateRun.Content.ReadAsStringAsync(), "already used");
            Assert.AreEqual(callsAfterRun, claude.Requests.Count);
            var reopened = await ownerA.GetStringAsync(savedUrl);
            StringAssert.Contains(reopened, "Last completed run");
            StringAssert.Contains(reopened, "Private evidence available until");
            StringAssert.Contains(reopened, "https://docs.example.com/draft");
            StringAssert.Contains(reopened, "data-citations=");
            Assert.AreEqual(callsAfterRun, claude.Requests.Count);
            Assert.AreEqual(HttpStatusCode.NotFound, (await ownerB.GetAsync(savedUrl)).StatusCode);
            var stored = await a.Db.RegressionCases.AsNoTracking().SingleAsync(x => x.Id == test.Id);
            Assert.IsNotNull(stored.ProtectedEvidence);
            Assert.IsFalse(stored.ProtectedEvidence.Contains("damaged"));
            Assert.IsTrue(stored.EvidenceExpiresUtc > DateTime.UtcNow.AddDays(29));
            // The source picker and the original conversation remain independently visible.
            static string[] ResultCards(string page) => page.Split("<h3>Test result</h3>").Skip(1)
                .Select(part => part.Split("</section>")[0]).ToArray();
            Assert.AreEqual(2, ResultCards(reopened).Length);
            Assert.IsTrue(ResultCards(reopened).Any(card => card.Contains("Pending draft / docs.example.com")));
            var sourceId = next.Sources.Single().Id;
            var sourceRow = a.Db.KnowledgeSources.Where(s => s.Id == sourceId && s.AccountId == a.AccountId);
            await sourceRow.ExecuteUpdateAsync(u => u.SetProperty(s => s.ApprovalVersion, s => s.ApprovalVersion + 1));
            var stalePage = await ownerA.GetStringAsync(savedUrl);
            StringAssert.Contains(stalePage, "Answer hidden");
            Assert.AreEqual(2, ResultCards(stalePage).Length);
            Assert.IsTrue(ResultCards(stalePage).All(card => card.Contains("Answer unavailable.") && !card.Contains("data-citations=")));
            await sourceRow.ExecuteUpdateAsync(u => u.SetProperty(s => s.ApprovalVersion, s => s.ApprovalVersion - 1));
            var match = a.Db.RegressionCases.Where(x => x.Id == test.Id);
            await match.ExecuteUpdateAsync(u => u.SetProperty(t => t.ProtectedEvidence, "corrupt"));
            StringAssert.Contains(await ownerA.GetStringAsync(savedUrl), "Saved evidence unavailable");
            Assert.AreEqual(callsAfterRun, claude.Requests.Count);
            await match.ExecuteUpdateAsync(u => u.SetProperty(t => t.EvidenceExpiresUtc, DateTime.UtcNow.AddMinutes(-1)));
            StringAssert.Contains(await ownerA.GetStringAsync(savedUrl), "excerpts have expired");
            await match.ExecuteUpdateAsync(u => u.SetProperty(t => t.ProtectedEvidence, (string?)null));
            StringAssert.Contains(await ownerA.GetStringAsync(savedUrl), "Only metrics are available");
            await VerifySuiteAsync(a, factory, ownerA, ownerB, csrf, agentA, next, test, claude, metrics);
            using var removed = await WebHelpers.PostAsync(ownerA, cases + "?handler=Delete", csrf, run);
            Assert.AreEqual(HttpStatusCode.Redirect, removed.StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await ownerA.GetAsync(savedUrl)).StatusCode);
            var beforeChange = provider.Calls.Count;
            var knowledgeToken = WebHelpers.Token(await ownerA.GetStringAsync("/Knowledge"));
            foreach (var eligible in new[] { false, true })
            {
                using var changed = await WebHelpers.PostAsync(ownerA, "/Knowledge?handler=Visibility", knowledgeToken,
                    new() { ["libraryId"] = approved.Id.ToString(), ["sourceId"] = sharedSource.Id.ToString(),
                        ["visitorEligible"] = eligible.ToString() });
                Assert.AreEqual(HttpStatusCode.Redirect, changed.StatusCode);
            }
            var hidden = await ownerA.GetStringAsync(detailUrl);
            Assert.IsFalse(hidden.Contains(resolved) || hidden.Contains("Approved / docs.example.com/approved"));
            StringAssert.Contains(hidden, "Source no longer available");
            var afterRevocation = claude.Requests.Count;
            Assert.IsFalse((await Ask(widgetA, listConversation, "Explain the second option.")).Contains("event: citation"));
            Assert.IsFalse((await HostList(thread, "Explain the second option.", token)).Contains(sharedSource.SeedUrl));
            Assert.AreEqual(afterRevocation, claude.Requests.Count);
            Assert.IsFalse((await Ask(widgetA, conversation, "What does the revised library say?")).Contains(sharedSource.SeedUrl));
            Assert.AreEqual(beforeChange, provider.Calls.Count);
            Assert.IsFalse((await widgetA.GetStringAsync(historyPath)).Contains(sharedSource.SeedUrl));

            await WebHelpers.PublishAgentDraftAsync(ownerA, agentA.Id);
            var oldHistory = await widgetA.GetStringAsync(historyPath);
            StringAssert.Contains(oldHistory, "no longer available");
            Assert.IsFalse(oldHistory.Contains(sharedSource.SeedUrl));
            Assert.IsFalse((await managed.GetStringAsync(managedPath)).Contains(sharedSource.SeedUrl));
            StringAssert.Contains(await Ask(widgetA, conversation, "What does the newly published guide say?"), next.Sources.Single().SeedUrl);
            Assert.AreEqual((a.AccountId, agentA.Id, agentA.Id, next.Id), provider.Calls.Last());

            // A fresh approval must not restore the previously withdrawn answer's citation.
            await Assign(ownerA, agentA.Id, [approved.Id, next.Id], [approved.Id, next.Id], unapproved.Id);
            await WebHelpers.PublishAgentDraftAsync(ownerA, agentA.Id);
            Assert.IsFalse((await widgetA.GetStringAsync(historyPath)).Contains(sharedSource.SeedUrl));
            // Withdraw during answer generation, after retrieval selected both libraries.
            claude.Script = (request, ct) => request.MaxTokens == KnowledgeFollowups.RewriteTokens ? FakeClaudeGateway.Text(resolved) : Withdraw(request, ct);
            var withdrawn = await Ask(widgetA, conversation, "Cite the currently indexed rules.");
            StringAssert.Contains(withdrawn, "assigned documentation is unavailable");
            Assert.IsFalse(withdrawn.Contains("event: citation"));
            Assert.IsFalse((await widgetA.GetStringAsync(historyPath)).Contains(next.Sources.Single().SeedUrl));

            async IAsyncEnumerable<JsonObject> Withdraw(ClaudeRequest request,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await using var db = new BlabboDbContext(AccountHarness.Options());
                await db.KnowledgeLibraries.Where(l => l.AccountId == a.AccountId && l.Id == next.Id)
                    .ExecuteUpdateAsync(update => update.SetProperty(l => l.State, "Deleting"), ct);
                await foreach (var chunk in PublishedAnswer(request).WithCancellation(ct)) yield return chunk;
            }

            void SetHost(HttpClient client, string key, Guid org)
            {
                client.DefaultRequestHeaders.Authorization = new("Bearer", key);
                client.DefaultRequestHeaders.Add("X-Blabbo-User", user.ToString());
                client.DefaultRequestHeaders.Add("X-Blabbo-Workspace", org.ToString());
            }
        }
        finally
        {
            await a.Db.KnowledgeLibraries.Where(x => x.AccountId == a.AccountId || x.AccountId == b.AccountId).ExecuteDeleteAsync();
        }
    }

    private static async Task Assign(HttpClient owner, Guid agent, Guid[] libraries, Guid[] visitorLibraries, Guid? excludeSource = null)
    {
        var path = $"/Agents/Edit/{agent}";
        var page = await owner.GetStringAsync(path);
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", WebHelpers.Token(page)),
            new("Input.ConcurrencyStamp", AgentPagesTests.Revision(page)),
            new("requireSources", "true")
        };
        pairs.AddRange(libraries.Select(id => new KeyValuePair<string, string>("libraryIds", id.ToString())));
        foreach (var library in visitorLibraries)
        {
            var sourceFields = Regex.Matches(page, $"name=\"visitorSourceApprovals\" value=\"([^\"]+)\"\\s+data-library-id=\"{library:D}\"");
            var values = sourceFields.Select(match => match.Groups[1].Value)
                .Where(value => excludeSource is null || !value.StartsWith(excludeSource.Value.ToString("N"), StringComparison.Ordinal)).ToArray();
            Assert.IsNotEmpty(values, "Expected eligible sources in the agent editor.");
            pairs.AddRange(values.Select(value => new KeyValuePair<string, string>("visitorSourceApprovals", value)));
        }
        using var r = await owner.PostAsync(path + "?handler=SaveKnowledge", new FormUrlEncodedContent(pairs));
        Assert.AreEqual(HttpStatusCode.Redirect, r.StatusCode);
        StringAssert.Contains(await owner.GetStringAsync(path), "Knowledge settings saved to draft.");
    }

    private static async Task WidgetToken(HttpClient client, Guid agent)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/widget/v1/agents/{agent}/sessions")
        { Content = JsonContent.Create(new { hostOrigin = Origin }) };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer",
            (await response.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.GetValue<string>());
    }

    private static async IAsyncEnumerable<JsonObject> PublishedAnswer(ClaudeRequest request, string? answer = null)
    {
        var data = request.Messages.Single().ToJsonString();
        foreach (var chunk in new[]
        {
            FakeClaudeGateway.Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
            new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject
                { ["type"] = "text_delta", ["text"] = answer ?? (data.Contains("24 units") ? "Check damaged cartons. The live lookup reports 24 units." : "Check damaged cartons.") }},
            FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"citations_delta","citation":{"type":"content_block_location","document_index":0,"start_block_index":0,"end_block_index":1}}}"""),
            FakeClaudeGateway.Ev("""{"type":"content_block_stop","index":0}"""),
            FakeClaudeGateway.Ev("""{"type":"message_delta","delta":{"stop_reason":"end_turn"}}""")
        }) yield return chunk;
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<JsonObject> Truncated()
    {
        await foreach (var item in FakeClaudeGateway.Text("PARTIAL"))
        {
            if (item["type"]?.ToString() == "message_delta")
                item["delta"]!["stop_reason"] = "max_tokens";
            yield return item;
        }
    }

    private static async IAsyncEnumerable<JsonObject> PlanStock()
    {
        yield return FakeClaudeGateway.Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"lookup","name":"hosted__get_stock","input":{"sku":"QA","organization":"wrong"}}}""");
        yield return FakeClaudeGateway.Ev("""{"type":"message_delta","delta":{"stop_reason":"tool_use"}}""");
        await Task.CompletedTask;
    }

    private sealed class PublishedSearch(Guid sharedLibrary, Guid sharedSource, KnowledgeSource unapproved) : IKnowledgeProvider
    {
        public string? LastQuery { get; private set; }
        public const string PrivatePassage = "UNAPPROVED-SOURCE-PASSAGE";
        public List<(Guid Account, Guid Agent, Guid Revision, Guid Library)> Calls { get; } = [];
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agent, Guid revision, string query, CancellationToken ct, bool forVisitors = false)
        {
            LastQuery = query;
            Calls.Add((library.AccountId, agent, revision, library.Id));
            Assert.AreEqual(agent == revision, forVisitors);
            var source = library.Sources.Single();
            if (library.Id == sharedLibrary) Assert.AreEqual(sharedSource, source.Id);
            return Task.FromResult<IReadOnlyList<KnowledgeHit>>([
                new("Receiving rule from " + library.Name + ": check damaged cartons.", source.SeedUrl, SourceId: source.Id),
                new(PrivatePassage, unapproved.SeedUrl, SourceId: unapproved.Id)
            ]);
        }
        public Task<string> CreateLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> FindLibraryAsync(KnowledgeLibrary l, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> CreateSourceAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SourceStateAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> StartAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteSourceAsync(KnowledgeLibrary l, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class KnowledgeMcp : IMcpGateway
    {
        public string? LastTool { get; private set; }
        public JsonObject? Arguments { get; private set; }
        private const string Schema = """{"type":"object","properties":{"sku":{"type":"string"},"organization":{"type":"string"}},"required":["sku","organization"]}""";
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<McpToolInfo>>([
                new("get_stock", null, "Look up current stock.", Schema, """{"readOnlyHint":true}"""),
                new("delete_part", null, "Delete a part.", Schema, """{"readOnlyHint":false}""")]);
        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string toolName, JsonObject arguments, CancellationToken ct)
        {
            LastTool = toolName;
            Arguments = arguments;
            return Task.FromResult(new McpCallResult(false, "24 units", 8));
        }
    }
}
