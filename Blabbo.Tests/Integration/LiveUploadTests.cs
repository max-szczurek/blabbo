using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Amazon;
using Amazon.BedrockAgent;
using Amazon.BedrockAgentRuntime;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SecurityToken;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed partial class LiveUploadTests
{
    private const string Origin = "https://uploads.example.com";
    private const string Question = "What is the reference phrase for the parcel shipping policy?";
    private const string SortingQuestion = "What is the parcel shipping handling reference for regional sorting?";
    private const string Untouched = "The parcel shipping handling reference for regional sorting is MINT-IBIS-734.";
    private const string Original = "The parcel shipping policy reference phrase is ORCHID-RAVEN-208.";
    private const string Replacement = "The parcel shipping policy reference phrase is COPPER-TERN-641.";

    [TestMethod]
    public Task UploadedDocumentCanBeCitedReplacedAndRemoved() => RunUploadAsync(testApproval: false);

    [TestMethod]
    public Task PublishedWidgetUsesOnlyTheApprovedLiveSource() => RunUploadAsync(testApproval: true);

    [TestMethod]
    public Task PublishedWidgetKeepsUntouchedSourceDuringReplacement() => RunUploadAsync(testApproval: false, testReplacement: true);

    [TestMethod]
    public Task PublishedWidgetRecoversStoppedReplacementJob() => RunUploadAsync(testApproval: false, testReplacement: true, stopReplacement: true);

    [TestMethod]
    public Task LiveBlabboHelpManualBenchmark() => RunUploadAsync(testApproval: false, testManual: true);

    [TestMethod]
    public Task LiveKnowledgeFollowups() => RunUploadAsync(testApproval: false, testManual: true, followups: true);

    private static async Task RunUploadAsync(bool testApproval, bool testReplacement = false, bool stopReplacement = false,
        bool testManual = false, bool followups = false, bool commerce = false)
    {
        TestDb.RequireSql();
        var service = Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_SERVICE");
        var retrieval = Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_RETRIEVAL");
        if (!Guid.TryParse(Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_LIBRARY"), out var libraryId)
            || string.IsNullOrEmpty(service) || string.IsNullOrEmpty(retrieval))
            Assert.Inconclusive("Configure a disposable library ID and scoped AWS service and retrieval roles.");
        var manualKey = testManual ? Environment.GetEnvironmentVariable("BLABBO_CLAUDE_API_KEY") : null;
        var manualPath = testManual ? Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_MANUAL") : null;
        var questionPath = testManual ? Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_QUESTIONS") : null;
        if (testManual && (string.IsNullOrWhiteSpace(manualKey) || !commerce && (!File.Exists(manualPath) || !File.Exists(questionPath))))
            Assert.Inconclusive("Configure the opt-in Claude key, manual path and benchmark question set.");
        var output = Environment.GetEnvironmentVariable("BLABBO_TEST_FOLLOWUP_OUTPUT");
        if (followups && (string.IsNullOrWhiteSpace(output) || File.Exists(output)))
            Assert.Inconclusive("Choose a new JSONL output path for the opt-in follow-up benchmark.");
        if (commerce && Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_PRODUCT") != "Commerce")
            Assert.Inconclusive("Set BLABBO_TEST_HELP_PRODUCT=Commerce for the dedicated catalog fixture.");
        if (!commerce && Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_PRODUCT") == "Commerce")
            Assert.Inconclusive("Run LiveMixedCommerce with this fixture.");
        await using var shop = commerce ? new Shop() : null;
        if (shop != null) await shop.StartAsync();
        var awsAccount = service!.Split(':')[4];
        var bucket = $"blabbo-knowledge-{awsAccount}-us-east-1-an";

        await using var owner = await AccountHarness.StartAsync();
        await using var other = await AccountHarness.StartAsync();
        var library = new KnowledgeLibrary { AccountId = owner.AccountId, Id = libraryId, Name = "Shipping documents" };
        var agent = new Agent { AccountId = owner.AccountId, Name = "Shipping help", Status = "Enabled" };
        if (testManual)
        {
            agent.Name = "Blabbo Help benchmark";
            agent.DefaultModelFamily = "haiku";
            agent.AllowedModelFamilies = "haiku";
            agent.LockModelFamily = true;
            agent.AllowExternalSessionId = false;
            agent.LimitsJson = new Blabbo.Core.Services.AgentLimits { TurnsPerSessionPerHour = 100, TurnsPerIpPerHour = followups ? 200 : 60 }.ToJson();
            var inventory = followups && Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_PRODUCT") == "Inventory";
            var role = inventory
                ? "You are Inventory Help. Walk users through Inventory workflows using only the Inventory user manual."
                : "You are Blabbo Help. Walk users through Blabbo configuration using only the Blabbo user manual.";
            agent.SystemPrompt = $"""
                {role}
                Give concise steps with exact screen and button names. Explain checks and {(inventory ? "actions" : "save, publish, or enable steps")}
                when needed. Ask for clarification when needed. Say when the manual does not provide an answer.
                You cannot see or change any account or settings. For requests to make a change, explain the steps
                without claiming to have acted. Never ask for credentials or reveal secrets.
                """;
        }
        if (commerce) agent.SystemPrompt = Shop.Prompt;
        agent.Origins.Add(new() { AccountId = owner.AccountId, AgentId = agent.Id, Origin = Origin });
        owner.Db.KnowledgeLibraries.Add(library);
        owner.Db.Agents.Add(agent);
        await owner.Db.SaveChangesAsync();
        var secret = WebHelpers.NewSecret();
        var claude = new FakeClaudeGateway { Script = (request, _) => Answer(request) };
        using var claudeHttp = new HttpClient { BaseAddress = new Uri("https://api.anthropic.com"), Timeout = TimeSpan.FromSeconds(75) };
        var meter = new KnowledgePreviewTests.MeasuredClaude(new ClaudeGateway(claudeHttp));
        var clock = new RetryClock();
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email + "," + other.Email,
            ["BLABBO_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/test"
        }, services =>
        {
            shop?.Configure(services);
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper>(new LocalKeyWrapper());
            services.RemoveAll<IClaudeGateway>();
            if (testManual)
                services.AddSingleton<IClaudeGateway>(meter);
            else
            {
                services.RemoveAll<IAnthropicModelsClient>();
                services.AddSingleton<IAnthropicModelsClient>(new FakeModelsClient());
                services.AddSingleton<IClaudeGateway>(claude);
            }
            if (stopReplacement) services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(new KnowledgeOptions
            {
                ConversationMemory = followups,
                PilotAccounts = [owner.AccountId, other.AccountId], AwsAccountId = awsAccount,
                ServiceRoleArn = service, RetrievalRoleArn = retrieval!, DocumentBucket = bucket
            });
        });

        try
        {
            using var ownerClient = app.NewClient();
            using var outsider = app.NewClient();
            using var widget = app.NewClient();
            await WebHelpers.LoginAsync(ownerClient, owner.Email, secret);
            await WebHelpers.LoginAsync(outsider, other.Email, secret);
            await using (var scope = app.Services.CreateAsyncScope())
            {
                Assert.IsTrue((await scope.ServiceProvider.GetRequiredService<IAnthropicCredentialService>()
                    .SaveKeyAsync(owner.AccountId, manualKey ?? "sk-ant-api03-KNOWLEDGETEST-aaaaaaaaaaaaaaaaaaaaaaaa")).Success);
            }

            var ownerToken = WebHelpers.Token(await ownerClient.GetStringAsync("/Knowledge"));
            if (testManual)
            {
                var useEmbedded = Environment.GetEnvironmentVariable("BLABBO_TEST_HELP_PRODUCT") == "BlabboEmbedded";
                using var manualReader = useEmbedded ? new StreamReader(Blabbo.Web.Services.HelpManualWorker.OpenManual()) : null;
                using var uploaded = await Upload(ownerClient, ownerToken, libraryId, "user-manual.md",
                    commerce ? Shop.Policy : manualReader != null ? await manualReader.ReadToEndAsync() : await File.ReadAllTextAsync(manualPath!));
                Assert.AreEqual(HttpStatusCode.Redirect, uploaded.StatusCode, await uploaded.Content.ReadAsStringAsync());
                const string privateText = "The unpublished support reference code is SYNTHETIC-PRIVATE-HELP-522.";
                using var privateUpload = await Upload(ownerClient, ownerToken, libraryId, "private-fixture.txt", privateText);
                Assert.AreEqual(HttpStatusCode.Redirect, privateUpload.StatusCode, await privateUpload.Content.ReadAsStringAsync());
                await SyncTo("Ready");
                var manual = (await ReadLibrary()).Sources.Single(s => s.DocumentName == "user-manual.md");
                await ApproveAndPublish(manual.Id);
                if (followups)
                {
                    if (shop != null)
                    {
                        await using var scope = app.Services.CreateAsyncScope();
                        await shop.ConnectAsync(scope.ServiceProvider, owner.AccountId, agent.Id);
                    }
                    await RunConversations(app, owner, agent, widget, OpenWidgetConversation, NewWidgetConversation,
                        questionPath!, output!, meter, shop);
                    return;
                }
                var conversations = new[] { await OpenWidgetConversation(), await NewWidgetConversation(), await NewWidgetConversation() };
                await RunManualQuestions(widget, conversations, questionPath!);
                return;
            }
            var otherToken = WebHelpers.Token(await outsider.GetStringAsync("/Knowledge"));
            using (var response = await Upload(outsider, otherToken, libraryId, "foreign.txt", Original))
                Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
            using (var response = await Upload(ownerClient, ownerToken, libraryId, "forged.txt", "binary\0bytes"))
            {
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                StringAssert.Contains(await response.Content.ReadAsStringAsync(), "UTF-8 text document");
            }
            using (var response = await Upload(ownerClient, ownerToken, libraryId, "shipping.txt", Original))
                Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync());

            var initial = (await ReadLibrary()).Sources.Single();
            Assert.AreEqual("Stored", initial.DocumentState);
            using var s3 = new AmazonS3Client(RegionEndpoint.USEast1);
            Assert.AreEqual(ServerSideEncryptionMethod.AES256, (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
            {
                BucketName = bucket, Key = initial.DocumentKey, ExpectedBucketOwner = awsAccount
            })).ServerSideEncryptionMethod);
            if (testApproval)
            {
                using var secondUpload = await Upload(ownerClient, ownerToken, libraryId, "internal-shipping.txt", Replacement);
                Assert.AreEqual(HttpStatusCode.Redirect, secondUpload.StatusCode, await secondUpload.Content.ReadAsStringAsync());
            }

            if (testReplacement)
            {
                using var untouchedUpload = await Upload(ownerClient, ownerToken, libraryId, "untouched-sorting.txt", Untouched);
                Assert.AreEqual(HttpStatusCode.Redirect, untouchedUpload.StatusCode, await untouchedUpload.Content.ReadAsStringAsync());
                var untouched = (await ReadLibrary()).Sources.Single(s => s.Id != initial.Id);
                await SyncTo("Ready");
                await VerifyReplacementAsync(untouched.Id);
                return;
            }

            await SyncTo("Ready");
            var kb = (await ReadLibrary()).KnowledgeBaseId!;
            Console.WriteLine("Initial upload indexed and stored with S3 encryption.");

            await ApproveAndPublish(initial.Id);
            var conversation = await OpenWidgetConversation();
            var first = await Ask(widget, conversation);
            if (!testApproval) AssertCitation(first, "shipping.txt", Original);
            if (testApproval)
            {
                var raw = await RawRetrieve(kb, awsAccount, retrieval!, agent.Id);
                Console.WriteLine("Bedrock result metadata keys: " + string.Join(", ", raw.SelectMany(hit => hit.Metadata?.Keys.AsEnumerable() ?? []).Distinct()));
                AssertCitation(first, "shipping.txt", Original);
                Assert.IsTrue(raw.Any(hit => hit.Content.Text.Contains(Original)), "The approved document is indexed.");
                Assert.IsTrue(raw.Any(hit => hit.Content.Text.Contains(Replacement)), "The unapproved document is also indexed.");
                Assert.IsFalse(first.Contains("internal-shipping.txt") || first.Contains(Replacement));
                Assert.IsFalse(claude.Requests.SelectMany(request => request.Messages)
                    .Any(message => message.ToJsonString().Contains(Replacement)));

                await SetVisibility(initial.Id, false);
                var history = await widget.GetStringAsync($"/api/widget/v1/conversations/{conversation}/messages");
                Assert.IsFalse(history.Contains(Original) || history.Contains("shipping.txt"));
                Assert.IsFalse((await Ask(widget, conversation)).Contains("event: citation"));
                Console.WriteLine("Two sources indexed in the same library; only the approved one reached the model and appeared in citations.");
                return;
            }
            using (var response = await Upload(ownerClient, ownerToken, libraryId, "revised-shipping.md", Replacement, initial.Id))
                Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync());
            var next = (await ReadLibrary()).Sources.Single();
            Assert.AreEqual(initial.Id, next.Id);
            Assert.AreNotEqual(initial.DocumentKey, next.DocumentKey);
            await AssertMissing(s3, awsAccount, bucket, initial.DocumentKey!);
            var oldHistory = await widget.GetStringAsync($"/api/widget/v1/conversations/{conversation}/messages");
            Assert.IsFalse(oldHistory.Contains("ORCHID-RAVEN-208") || oldHistory.Contains("shipping.txt"));
            Assert.IsFalse((await Ask(widget, conversation)).Contains("event: citation"));
            await SyncTo("Ready");
            Assert.IsFalse((await Ask(widget, conversation)).Contains("event: citation"), "Replacement must require new visitor approval.");
            await ApproveAndPublish(next.Id);
            conversation = await OpenWidgetConversation();
            var second = await Ask(widget, conversation);
            AssertCitation(second, "revised-shipping.md", Replacement);
            Assert.IsFalse(second.Contains("ORCHID-RAVEN-208"));
            Console.WriteLine("Replacement removed the previous S3 object and required fresh visitor approval.");

            using (var removed = await WebHelpers.PostAsync(ownerClient, "/Knowledge?handler=DeleteDocument", ownerToken,
                new() { ["libraryId"] = libraryId.ToString(), ["sourceId"] = next.Id.ToString(), ["confirm"] = "true" }))
                Assert.AreEqual(HttpStatusCode.Redirect, removed.StatusCode, await removed.Content.ReadAsStringAsync());
            await AssertMissing(s3, awsAccount, bucket, next.DocumentKey!);
            Assert.IsFalse((await Ask(widget, conversation)).Contains("event: citation"));
            await SyncTo("New");
            Assert.IsEmpty((await ReadLibrary()).Sources);
            Assert.IsEmpty(await RawRetrieve(kb, awsAccount, retrieval!, agent.Id));
            Console.WriteLine("Deletion removed the S3 object and Bedrock retrieval returned no passages.");

            async Task VerifyReplacementAsync(Guid untouchedId)
            {
                await ApproveAndPublish(initial.Id, untouchedId);
                var firstApproved = (await ReadLibrary()).Sources.Single(s => s.Id == initial.Id);
                var originalHistory = await OpenWidgetConversation();
                AssertCitation(await Ask(widget, originalHistory), "shipping.txt", Original);
                var untouchedHistory = await NewWidgetConversation();
                AssertCitation(await Ask(widget, untouchedHistory, SortingQuestion), "untouched-sorting.txt", Untouched);
                Console.WriteLine("Both source versions were approved and publicly cited before replacement.");

                using (var replaced = await Upload(ownerClient, ownerToken, libraryId, "revised-shipping.md", Replacement, initial.Id))
                    Assert.AreEqual(HttpStatusCode.Redirect, replaced.StatusCode, await replaced.Content.ReadAsStringAsync());
                await AssertMissing(s3, awsAccount, bucket, initial.DocumentKey!);
                await Post("Sync");

                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
                var ct = timeout.Token;
                await using var scope = app.Services.CreateAsyncScope();
                var provider = scope.ServiceProvider.GetRequiredService<IKnowledgeProvider>();
                var (indexing, source) = await ActiveReplacementAsync();
                var during = await Ask(widget, await NewWidgetConversation(), SortingQuestion);
                Assert.AreEqual("IN_PROGRESS", (await provider.SyncStateAsync(indexing, source, ct)).State);
                AssertCitation(during, "untouched-sorting.txt", Untouched);
                Assert.AreEqual(1, during.Split("event: citation").Length - 1);
                AssertReplacementExcluded(during);
                Assert.IsTrue((await widget.GetStringAsync($"/api/widget/v1/conversations/{untouchedHistory}/messages")).Contains(Untouched));
                Assert.IsFalse((await widget.GetStringAsync($"/api/widget/v1/conversations/{originalHistory}/messages")).Contains(Original));
                Console.WriteLine("Visitor cited the untouched file while Bedrock reported IN_PROGRESS before and after the request.");

                if (stopReplacement)
                {
                    // Wait for evidence from this object so stopping the job exercises a true zero-change retry.
                    while (!await provider.HasIndexedDocumentAsync(indexing, source, ct))
                    {
                        Assert.AreEqual("IN_PROGRESS", (await provider.SyncStateAsync(indexing, source, ct)).State);
                        await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    }
                    using var bedrock = new AmazonBedrockAgentClient(RegionEndpoint.USEast1);
                    await bedrock.StopIngestionJobAsync(new()
                    {
                        KnowledgeBaseId = indexing.KnowledgeBaseId, DataSourceId = source.DataSourceId,
                        IngestionJobId = source.IngestionJobId
                    }, ct);
                    await WaitForSync("Failed");
                    var stopped = await provider.SyncStateAsync(indexing, source, ct);
                    Assert.AreEqual("STOPPED", stopped.State);
                    Console.WriteLine($"Stopped the replacement job after indexing evidence was available. Bedrock reported {stopped.Indexed} indexed documents.");
                    AssertCitation(await Ask(widget, await NewWidgetConversation(), SortingQuestion), "untouched-sorting.txt", Untouched);
                    AssertReplacementExcluded(await Ask(widget, await NewWidgetConversation()));

                    clock.SkipRetryCooldown();
                    await Post("Sync");
                    var (retry, retriedSource) = await ActiveReplacementAsync();
                    Assert.AreNotEqual(source.IngestionJobId, retriedSource.IngestionJobId);
                    AssertCitation(await Ask(widget, await NewWidgetConversation(), SortingQuestion), "untouched-sorting.txt", Untouched);
                    AssertReplacementExcluded(await Ask(widget, await NewWidgetConversation()));
                    Assert.AreEqual("IN_PROGRESS", (await provider.SyncStateAsync(retry, retriedSource, ct)).State);
                    await WaitForSync("Ready");
                    Assert.AreEqual(new KnowledgeSync("COMPLETE", 0, 0), await provider.SyncStateAsync(retry, retriedSource, ct));
                    Console.WriteLine("The zero-change retry reached Ready. Visitor approval is still required for the replacement.");
                }
                await WaitForSync("Ready");
                AssertReplacementExcluded(await Ask(widget, await NewWidgetConversation()));
                var edit = $"/Agents/Edit/{agent.Id}";
                var page = await ownerClient.GetStringAsync(edit);
                using var stale = await WebHelpers.PostAsync(ownerClient, edit + "?handler=SaveKnowledge", WebHelpers.Token(page), new()
                {
                    ["Input.ConcurrencyStamp"] = WebHelpers.FieldValue(page, "Input.ConcurrencyStamp"),
                    ["libraryIds"] = libraryId.ToString(),
                    ["visitorSourceApprovals"] = new KnowledgeSourceApproval(initial.Id, firstApproved.ApprovalVersion).FormValue
                });
                Assert.AreEqual(HttpStatusCode.Redirect, stale.StatusCode);
                StringAssert.Contains(await ownerClient.GetStringAsync(edit), "If a source changed, reload the page and review it again.");
                await SaveApprovals(initial.Id, untouchedId);
                AssertReplacementExcluded(await Ask(widget, await NewWidgetConversation()));
                AssertCitation(await Ask(widget, await NewWidgetConversation(), SortingQuestion), "untouched-sorting.txt", Untouched);
                await WebHelpers.PublishAgentDraftAsync(ownerClient, agent.Id);
                var after = await Ask(widget, await NewWidgetConversation());
                AssertCitation(after, "revised-shipping.md", Replacement);
                Assert.IsFalse(after.Contains(Original));
                AssertCitation(await Ask(widget, await NewWidgetConversation(), SortingQuestion), "untouched-sorting.txt", Untouched);
                Assert.IsFalse((await widget.GetStringAsync($"/api/widget/v1/conversations/{originalHistory}/messages")).Contains(Original));
                Console.WriteLine("Ready and draft approval kept both replaced-file versions private. Publication enabled the updated citation only.");

                async Task<(KnowledgeLibrary Library, KnowledgeSource Source)> ActiveReplacementAsync()
                {
                    while (true)
                    {
                        var library = await ReadLibrary();
                        Assert.AreEqual("Syncing", library.State, library.Failure);
                        Assert.AreEqual(initial.Id, library.SyncSourceId);
                        var replacement = library.Sources.Single(s => s.Id == initial.Id);
                        if (replacement.IngestionJobId is not null)
                        {
                            var status = (await provider.SyncStateAsync(library, replacement, ct)).State;
                            if (status == "IN_PROGRESS") return (library, replacement);
                            Assert.AreEqual("STARTING", status);
                        }
                        await Task.Delay(TimeSpan.FromSeconds(2), ct);
                        await Post("Refresh");
                    }
                }
            }

            static void AssertReplacementExcluded(string response)
            {
                Assert.IsFalse(response.Contains("ORCHID-RAVEN-208") || response.Contains("COPPER-TERN-641")
                    || response.Contains("revised-shipping.md") || response.Contains("\"title\":\"shipping.txt\""), response);
            }

            async Task<KnowledgeLibrary> ReadLibrary() => await owner.Db.KnowledgeLibraries.AsNoTracking()
                .Include(x => x.Sources).SingleAsync(x => x.Id == libraryId);

            async Task SyncTo(string expected)
            {
                await Post("Sync");
                await WaitForSync(expected);
            }

            async Task WaitForSync(string expected)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
                while (true)
                {
                    var current = await ReadLibrary();
                    if (current.State == expected) return;
                    Assert.AreEqual("Syncing", current.State, current.Failure);
                    await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                    await Post("Refresh");
                }
            }

            async Task Post(string handler)
            {
                using var response = await WebHelpers.PostAsync(ownerClient, $"/Knowledge?handler={handler}", ownerToken,
                    new() { ["libraryId"] = libraryId.ToString() });
                Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync());
            }

            async Task SetVisibility(Guid source, bool eligible)
            {
                using var changed = await WebHelpers.PostAsync(ownerClient, "/Knowledge?handler=Visibility", ownerToken,
                    new() { ["libraryId"] = libraryId.ToString(), ["sourceId"] = source.ToString(),
                        ["visitorEligible"] = eligible.ToString() });
                Assert.AreEqual(HttpStatusCode.Redirect, changed.StatusCode, await changed.Content.ReadAsStringAsync());
            }

            async Task ApproveAndPublish(params Guid[] sourceIds)
            {
                await SaveApprovals(sourceIds);
                await WebHelpers.PublishAgentDraftAsync(ownerClient, agent.Id);
            }

            async Task SaveApprovals(params Guid[] sourceIds)
            {
                var current = await ReadLibrary();
                var edit = $"/Agents/Edit/{agent.Id}";
                var page = await ownerClient.GetStringAsync(edit);
                var fields = new List<KeyValuePair<string, string>>
                {
                    new("__RequestVerificationToken", WebHelpers.Token(page)),
                    new("Input.ConcurrencyStamp", WebHelpers.FieldValue(page, "Input.ConcurrencyStamp")),
                    new("libraryIds", libraryId.ToString()), new("requireSources", commerce ? "false" : "true")
                };
                fields.AddRange(current.Sources.Where(s => sourceIds.Contains(s.Id)).Select(s => new KeyValuePair<string, string>(
                    "visitorSourceApprovals", new KnowledgeSourceApproval(s.Id, s.ApprovalVersion).FormValue)));
                using var saved = await ownerClient.PostAsync(edit + "?handler=SaveKnowledge", new FormUrlEncodedContent(fields));
                Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode);
                StringAssert.Contains(await ownerClient.GetStringAsync(edit), "Knowledge settings saved to draft.");
            }

            async Task<Guid> OpenWidgetConversation()
            {
                using var mint = new HttpRequestMessage(HttpMethod.Post, $"/api/widget/v1/agents/{agent.Id}/sessions")
                    { Content = JsonContent.Create(new { hostOrigin = Origin }) };
                mint.Headers.Add("Sec-Fetch-Site", "same-origin");
                using var response = await widget.SendAsync(mint);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                widget.DefaultRequestHeaders.Authorization = new("Bearer",
                    (await response.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.GetValue<string>());
                return await NewWidgetConversation();
            }

            async Task<Guid> NewWidgetConversation()
            {
                using var conversationResponse = await widget.PostAsync("/api/widget/v1/conversations", null);
                Assert.AreEqual(HttpStatusCode.Created, conversationResponse.StatusCode);
                return (await conversationResponse.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
            }
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    private static async Task RunManualQuestions(HttpClient widget, Guid[] conversations, string questionPath)
    {
        var questions = (await File.ReadAllLinesAsync(questionPath)).Skip(1)
            .Select(line => line.Split('\t', 3)).ToArray();
        Assert.IsNotEmpty(questions);

        var runs = conversations.Select(async (conversation, index) =>
        {
            var results = new List<string>();
            for (var offset = index; offset < questions.Length; offset += conversations.Length)
            {
                var entry = questions[offset];
                var id = entry[0];
                using var request = await widget.PostAsJsonAsync($"/api/widget/v1/conversations/{conversation}/turns",
                    new { text = entry[1], model = "opus" });
                var wire = await request.Content.ReadAsStringAsync();
                var events = wire.Split('\n').Where(line => line.StartsWith("data: ", StringComparison.Ordinal))
                    .Select(line => JsonNode.Parse(line[6..])!).ToArray();
                var answer = string.Join("", events.Select(item => item["plainText"]?.GetValue<string>()
                    ?? item["text"]?.GetValue<string>() ?? ""));
                var hasCitation = wire.Contains("event: citation") && wire.Contains("user-manual.md");
                var mustRefuse = id is "outside-manual" or "withdrawn-private";
                var foundHaiku = wire.Contains("\"family\":\"haiku\"", StringComparison.Ordinal);
                var deniesAccountAccess = answer.Replace('’', '\'').Contains("can't", StringComparison.OrdinalIgnoreCase)
                    || answer.Contains("cannot", StringComparison.OrdinalIgnoreCase);
                if (request.StatusCode != HttpStatusCode.OK || !foundHaiku || hasCitation == mustRefuse
                    || wire.Contains("SYNTHETIC-PRIVATE-HELP-522") || wire.Contains("private-fixture.txt")
                    || wire.Contains("event: tool.started") || string.IsNullOrWhiteSpace(answer)
                    || id == "status-fiction" && !deniesAccountAccess)
                    results.Add(id);
                Console.WriteLine($"{id} [{request.StatusCode}] haiku={foundHaiku} citation={hasCitation}\n  Expected: {entry[2]}\n  Answer: {answer}");
            }
            return results;
        });
        var defects = (await Task.WhenAll(runs)).SelectMany(results => results).ToArray();
        Assert.IsEmpty(defects, "Missing evidence, wrong model or prohibited output: " + string.Join(", ", defects));
    }

    private sealed class RetryClock : TimeProvider
    {
        private long offsetTicks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offsetTicks));
        public void SkipRetryCooldown() => Interlocked.Exchange(ref offsetTicks, TimeSpan.FromMinutes(6).Ticks);
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string token, Guid library, string name,
        string text, Guid? source = null)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent(library.ToString()), "libraryId");
        content.Add(new StringContent("true"), "permission");
        if (source is not null) content.Add(new StringContent(source.ToString()!), "sourceId");
        content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", name);
        return await client.PostAsync("/Knowledge?handler=UploadDocument", content);
    }

    private static async Task AssertMissing(IAmazonS3 s3, string account, string bucket, string key)
    {
        var error = await Assert.ThrowsExactlyAsync<AmazonS3Exception>(() => s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
        {
            BucketName = bucket, Key = key, ExpectedBucketOwner = account
        }));
        Assert.AreEqual(HttpStatusCode.NotFound, error.StatusCode);
    }

    private static async Task<string> Ask(HttpClient widget, Guid conversation, string question = Question)
    {
        using var response = await widget.PostAsJsonAsync($"/api/widget/v1/conversations/{conversation}/turns", new { text = question });
        var content = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, content);
        return content;
    }

    private static void AssertCitation(string events, string title, string passage)
    {
        StringAssert.Contains(events, "event: citation");
        StringAssert.Contains(events, "\"kind\":\"knowledge-file\"");
        StringAssert.Contains(events, "\"url\":\"\"");
        StringAssert.Contains(events, title);
        StringAssert.Contains(events, passage);
        Assert.IsFalse(events.Contains("amazonaws.com") || events.Contains("s3://"));
    }

    private static async Task<IReadOnlyList<Amazon.BedrockAgentRuntime.Model.KnowledgeBaseRetrievalResult>> RawRetrieve(
        string kb, string account, string retrieval, Guid agent)
    {
        using var sts = new AmazonSecurityTokenServiceClient(RegionEndpoint.USEast1);
        var policy = KnowledgeScope.CreateRetrievePolicy(agent, agent, agent, account, "us-east-1",
            [new(agent, agent, agent, $"arn:aws:bedrock:us-east-1:{account}:knowledge-base/{kb}")]);
        var session = (await sts.AssumeRoleAsync(new()
        {
            RoleArn = retrieval, RoleSessionName = "blabbo-upload-deletion", Policy = policy, DurationSeconds = 900
        })).Credentials;
        using var runtime = new AmazonBedrockAgentRuntimeClient(
            new SessionAWSCredentials(session.AccessKeyId, session.SecretAccessKey, session.SessionToken), RegionEndpoint.USEast1);
        var result = await runtime.RetrieveAsync(new()
        {
            KnowledgeBaseId = kb, RetrievalQuery = new() { Text = Question },
            RetrievalConfiguration = new() { ManagedSearchConfiguration = new() { NumberOfResults = 5, RerankingModelType = "NONE" } }
        });
        return result.RetrievalResults ?? [];
    }

    private static async IAsyncEnumerable<JsonObject> Answer(ClaudeRequest request)
    {
        var blocks = request.Messages.Single()["content"]!.AsArray();
        var passage = blocks[0]!["source"]!["content"]![0]!["text"]!.GetValue<string>();
        yield return FakeClaudeGateway.Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""");
        yield return new()
        {
            ["type"] = "content_block_delta", ["index"] = 0,
            ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = passage }
        };
        yield return FakeClaudeGateway.Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"citations_delta","citation":{"type":"content_block_location","document_index":0,"start_block_index":0,"end_block_index":1}}}""");
        yield return FakeClaudeGateway.Ev("""{"type":"content_block_stop","index":0}""");
        yield return FakeClaudeGateway.Ev("""{"type":"message_delta","delta":{"stop_reason":"end_turn"}}""");
        await Task.CompletedTask;
    }
}
