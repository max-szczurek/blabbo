using System.Net;
using System.Text;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeAutoSyncTests
{
    [TestMethod]
    public async Task ManualRotationKeepsVisitorAccessUntilEvidenceAndRejectsOwnerEdits()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var provider = new SyncProvider();
        var secret = WebHelpers.NewSecret();
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email
        }, s =>
        {
            s.AddSingleton<IKnowledgeProvider>(provider);
            s.AddSingleton<IKnowledgeDocumentStore, DocumentStore>();
            s.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieval",
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId]
            });
        }, runKnowledgeWorker: false);

        var account = owner.AccountId;
        var agent = new Agent { AccountId = account, Name = "Help", Status = "Enabled",
            HasPublished = true, KnowledgeRequired = true, KnowledgeEverPublished = true };
        owner.Db.Agents.Add(agent);
        var first = Seed("LIBRARY001");
        var second = Seed("LIBRARY002");
        var target = new ManualTarget(agent.Id, first, second);
        await owner.Db.SaveChangesAsync();
        var ids = await owner.Db.KnowledgeLibraries.Where(l => l.AccountId == account).Select(l => l.Id).ToArrayAsync();
        var active = owner.Db.KnowledgeSources.Local.Single(s => s.Id == first.SourceId).LibraryId;
        var spare = ids.Single(x => x != active);
        var ct = CancellationToken.None;
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<KnowledgeLibraries>();
        var assignments = scope.ServiceProvider.GetRequiredService<KnowledgeAssignments>();
        try
        {
            Assert.AreEqual(0, (await assignments.ReplaceAsync(account, agent.Id, [active], true,
                [new(first.SourceId, 2)], ct)).Count);
            await db.SaveChangesAsync();
            var original = await Read();
            Assert.AreEqual(ManualState.Blocked, await Sync(false));
            Assert.AreEqual(ManualState.Indexing, await Sync());
            Assert.AreEqual(original, await Read());
            await Tick();
            Assert.AreEqual(ManualState.Indexing, await Sync());
            Assert.AreEqual(original, await Read());
            provider.Evidence = true;
            Assert.AreEqual(true, await service.ProbeActiveManualAsync(target, ct));
            provider.Evidence = false;
            provider.CanComplete = true;
            await Tick();
            await db.KnowledgeLibraries.Where(l => l.Id == spare)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.State, "Failed"));
            Assert.AreEqual(ManualState.Failed, await Sync());
            Assert.AreEqual(original, await Read());
            await db.KnowledgeLibraries.Where(l => l.Id == spare)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.State, "Ready"));
            Assert.AreEqual(ManualState.Checking, await Sync());
            Assert.AreEqual(original, await Read());
            provider.Evidence = true;
            Assert.AreEqual(ManualState.Blocked, await Sync(false));
            Assert.AreEqual(original, await Read());
            Assert.AreEqual(ManualState.Published, await Sync());
            Assert.AreEqual(second.SourceId, (await Read()).SourceId);
            Assert.AreEqual(ManualState.Current, await Sync());
            Assert.AreEqual(1, provider.StartCount);
            await db.KnowledgeSources.Where(s => s.Id == first.SourceId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ApprovalVersion, 3));
            Assert.AreEqual(ManualState.Blocked, await Sync());
            Assert.AreEqual(second.SourceId, (await Read()).SourceId);
        }
        finally
        {
            await db.AgentKnowledgeLibraries.Where(x => x.AccountId == account).ExecuteDeleteAsync();
            await db.KnowledgeLibraries.Where(x => x.AccountId == account).ExecuteDeleteAsync();
        }

        ManualSlot Seed(string name)
        {
            var lib = new KnowledgeLibrary { AccountId = account, Name = name, State = "Ready",
                KnowledgeBaseId = name, SyncRequestId = Guid.NewGuid(), LastSuccessfulSyncUtc = DateTime.UtcNow };
            var source = new KnowledgeSource { AccountId = account, LibraryId = lib.Id, Kind = KnowledgeSource.Document,
                DocumentName = "user-manual.md", DocumentState = "Stored", VisitorEligible = true, ApprovalVersion = 2,
                DataSourceId = name, PermissionConfirmedUtc = DateTime.UtcNow, LastSuccessfulSyncUtc = DateTime.UtcNow,
                CompletedSyncRequestId = lib.SyncRequestId };
            var key = Guid.NewGuid();
            source.DocumentKey = KnowledgeDocuments.Prefix(source) + $"{key:N}.md";
            lib.Sources.Add(source);
            owner.Db.KnowledgeLibraries.Add(lib);
            return new(source.Id, key, 2);
        }

        async Task<KnowledgeRead> Read() =>
            (await KnowledgeVisitorAccess.CurrentReadsAsync(db, account, agent.Id, ids, ct)).Single();

        Task<ManualState> Sync(bool live = true)
        {
            db.ChangeTracker.Clear();
            return service.SyncManualAsync(target, "# New help manual"u8.ToArray(), _ => Task.FromResult(live), ct);
        }

        async Task Tick()
        {
            db.ChangeTracker.Clear();
            await db.KnowledgeLibraries.Where(l => l.Id == spare)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.NextSyncCheckUtc, (DateTime?)null));
            await service.AdvancePendingSyncAsync(account, spare, ct);
        }
    }

    [TestMethod]
    public async Task UploadedDocumentsReachReadyAfterRestartWithoutProgressPosts()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        await using var outsider = await AccountHarness.StartAsync();
        var library = new KnowledgeLibrary { AccountId = owner.AccountId, Name = "Auto-sync documents" };
        owner.Db.KnowledgeLibraries.Add(library);
        await owner.Db.SaveChangesAsync();
        var provider = new SyncProvider();
        var secret = WebHelpers.NewSecret();

        try
        {
            await using (var initial = Factory(worker: false))
            {
                using var console = initial.NewClient();
                await WebHelpers.LoginAsync(console, owner.Email, secret);
                await Upload(console, "first-guide.md");
                var queued = await CurrentLibrary();
                Assert.IsTrue(queued.Sources.Single().SyncQueued);
                Assert.AreEqual("Stored", queued.Sources.Single().DocumentState);
                var page = await console.GetStringAsync("/Knowledge");
                StringAssert.Contains(page, "Queued for indexing");
                StringAssert.Contains(page, "data-track-sync=\"true\"");
            }

            await using var restarted = Factory(worker: true);
            using var client = restarted.NewClient();
            using var other = restarted.NewClient();
            await WebHelpers.LoginAsync(client, owner.Email, secret);
            await WebHelpers.LoginAsync(other, outsider.Email, secret);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            await provider.Started.Task.WaitAsync(timeout.Token);
            var syncing = await WaitForLibrary(l => l.State == "Syncing" && l.LeaseUntilUtc == null, timeout.Token);
            Assert.AreEqual(syncing.Sources.Single().Id, syncing.SyncSourceId);
            Assert.IsFalse(syncing.Sources.Single().SyncQueued);
            StringAssert.Contains(WebUtility.HtmlDecode(await client.GetStringAsync("/Knowledge", timeout.Token)), "Processing…");
            Assert.IsFalse((await other.GetStringAsync("/Knowledge", timeout.Token)).Contains("first-guide.md"));

            // Simulate the worker changing the row version after the editor loaded the library.
            await using (var editor = restarted.Services.CreateAsyncScope())
            {
                var db = editor.ServiceProvider.GetRequiredService<BlabboDbContext>();
                await db.KnowledgeLibraries.Include(l => l.Sources).SingleAsync(l => l.Id == library.Id);
                await owner.Db.KnowledgeLibraries.Where(l => l.Id == library.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(l => l.NextSyncCheckUtc, DateTime.UtcNow.AddSeconds(1)));
                using var bytes = new MemoryStream("Second guide"u8.ToArray());
                await editor.ServiceProvider.GetRequiredService<KnowledgeLibraries>().UploadDocumentAsync(
                    owner.AccountId, library.Id, null, "second-guide.md", bytes, true, timeout.Token, fromEditor: true);
            }
            var appended = await CurrentLibrary();
            Assert.AreEqual(2, appended.Sources.Count);
            Assert.AreEqual(syncing.SyncRequestId, appended.SyncRequestId);
            Assert.IsTrue(appended.Sources.Single(s => s.DocumentName == "second-guide.md").SyncQueued);
            provider.CanComplete = true;
            var ready = await WaitForLibrary(l => l.State == "Ready", timeout.Token);
            Assert.IsTrue(ready.Sources.All(s => s.LastSuccessfulSyncUtc != null && !s.SyncQueued && !s.VisitorEligible));
            Assert.AreEqual(2, provider.StartCount);

            var complete = await client.GetStringAsync("/Knowledge", timeout.Token);
            StringAssert.Contains(complete, ">Ready</span>");
            StringAssert.Contains(complete, "Last indexed");
            Assert.IsFalse(complete.Contains("data-track-sync=\"true\""));
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }

        AppFactory Factory(bool worker) => new("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email + "," + outsider.Email
        }, s =>
        {
            s.AddSingleton<IKnowledgeProvider>(provider);
            s.AddSingleton<IKnowledgeDocumentStore, DocumentStore>();
            s.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieval",
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId, outsider.AccountId]
            });
        }, runKnowledgeWorker: worker);

        async Task Upload(HttpClient client, string name)
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(WebHelpers.Token(await client.GetStringAsync("/Knowledge"))), "__RequestVerificationToken");
            content.Add(new StringContent(library.Id.ToString()), "libraryId");
            content.Add(new StringContent("true"), "permission");
            content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("A synthetic document.")), "file", name);
            using var response = await client.PostAsync("/Knowledge?handler=UploadDocument", content);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        Task<KnowledgeLibrary> CurrentLibrary(CancellationToken ct = default) => owner.Db.KnowledgeLibraries.AsNoTracking()
            .Include(l => l.Sources).SingleAsync(l => l.AccountId == owner.AccountId && l.Id == library.Id, ct);

        async Task<KnowledgeLibrary> WaitForLibrary(Func<KnowledgeLibrary, bool> condition, CancellationToken ct)
        {
            while (true)
            {
                var current = await CurrentLibrary(ct);
                if (condition(current)) return current;
                await Task.Delay(250, ct);
            }
        }
    }

    [TestMethod]
    public async Task InlineEditorCreatesUploadsApprovesAndOpensPreviewWithoutPublishing()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        await using var outsider = await AccountHarness.StartAsync();
        var agent = new Agent { AccountId = owner.AccountId, Name = "Editor test", Status = "Disabled", HasPublished = false };
        owner.Db.Agents.Add(agent);
        await owner.Db.SaveChangesAsync();
        var secret = WebHelpers.NewSecret();
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret, ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email + "," + outsider.Email
        }, services =>
        {
            services.AddSingleton<Blabbo.Core.Security.IKeyWrapper>(new Blabbo.Core.Security.LocalKeyWrapper());
            services.AddSingleton<IKnowledgeProvider>(new SyncProvider { CanComplete = true });
            services.AddSingleton<IKnowledgeDocumentStore, DocumentStore>();
            services.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieval", AllowedHosts = ["docs.example.org"],
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId, outsider.AccountId]
            });
        }, runKnowledgeWorker: false);
        using var client = app.NewClient();
        using var other = app.NewClient();
        await WebHelpers.LoginAsync(client, owner.Email, secret);
        await WebHelpers.LoginAsync(other, outsider.Email, secret);
        var edit = $"/Agents/Edit/{agent.Id}";
        var post = edit + "?handler=AddKnowledge";
        var panel = edit + "?handler=KnowledgePanel";
        var html = await client.GetStringAsync(edit + "?section=knowledge");
        StringAssert.Contains(html, "Save and preview");
        var token = WebHelpers.Token(html);
        var fields = new Dictionary<string, string> { ["kind"] = "create", ["title"] = "Inline guides" };
        try
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await other.GetAsync(panel)).StatusCode);
            using var denied = await WebHelpers.PostAsync(other, post, WebHelpers.Token(await other.GetStringAsync("/Knowledge")), fields);
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
            using var created = await WebHelpers.PostAsync(client, post, token, fields);
            Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync());
            async Task<KnowledgeLibrary> Read() => await owner.Db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
                .SingleAsync(l => l.AccountId == owner.AccountId);
            var id = (await Read()).Id;
            foreach (var file in new[] { "public.md", "internal.txt" })
            {
                using var body = new MultipartFormDataContent();
                body.Add(new StringContent(token), "__RequestVerificationToken");
                body.Add(new StringContent("upload"), "kind");
                body.Add(new StringContent(id.ToString()), "libraryId");
                body.Add(new StringContent("true"), "permission");
                body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("Sample guide for " + file)), "file", file);
                using var result = await client.PostAsync(post, body);
                Assert.AreEqual(HttpStatusCode.OK, result.StatusCode, await result.Content.ReadAsStringAsync());
            }
            StringAssert.Contains(await client.GetStringAsync(panel), "data-processing");
            Assert.IsTrue((await Read()).Sources.All(s => s.SyncQueued && !s.VisitorEligible));
            for (int i = 0; i < 10 && (await Read()).State != "Ready"; i++)
            {
                await owner.Db.KnowledgeLibraries.Where(l => l.AccountId == owner.AccountId && l.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(l => l.NextSyncCheckUtc, (DateTime?)null));
                await using var tick = app.Services.CreateAsyncScope();
                await tick.ServiceProvider.GetRequiredService<KnowledgeLibraries>().AdvancePendingSyncAsync(owner.AccountId, id, default);
            }
            var ready = await Read();
            Assert.AreEqual("Ready", ready.State);
            var approved = ready.Sources.Single(s => s.DocumentName == "public.md");
            StringAssert.Contains(await client.GetStringAsync(panel), "Allow visitors to use public.md");
            using var saved = await WebHelpers.PostAsync(client, edit + "?handler=SaveKnowledge", token, new()
            {
                ["Input.ConcurrencyStamp"] = AgentPagesTests.Revision(html), ["libraryIds"] = id.ToString(),
                ["visitorSourceApprovals"] = new KnowledgeSourceApproval(approved.Id, approved.ApprovalVersion).FormValue,
                ["preview"] = "open"
            });
            Assert.AreEqual(HttpStatusCode.Redirect, saved.StatusCode);
            StringAssert.Contains(saved.Headers.Location!.ToString(), "preview=open");
            var link = await owner.Db.AgentKnowledgeLibraries.AsNoTracking().SingleAsync(l => l.AgentId == agent.Id);
            Assert.AreEqual(approved.Id, (await Read()).Sources.Single(s => KnowledgeVisitorAccess.HasApproval(link, s)).Id);
            var badges = WebUtility.HtmlDecode(await client.GetStringAsync(panel));
            StringAssert.Contains(badges, "Draft · Approved");
            StringAssert.Contains(badges, "Draft · Private");
            StringAssert.Contains(badges, "Visitors · Off");
            Assert.IsEmpty(await KnowledgeVisitorAccess.CurrentReadsAsync(owner.Db, owner.AccountId, agent.Id, [id], default));
            var state = await owner.Db.Agents.AsNoTracking().SingleAsync(a => a.Id == agent.Id);
            Assert.IsFalse(state.HasPublished);
            Assert.AreEqual("Disabled", state.Status);
            using var preview = await WebHelpers.PostAsync(client, $"/Agents/Preview/{agent.Id}?handler=Session", token, new());
            Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
            fields["kind"] = "text";
            fields["libraryId"] = id.ToString();
            fields["text"] = "Notes from the editor";
            using var missingPermission = await WebHelpers.PostAsync(client, post, token, fields);
            Assert.AreEqual(HttpStatusCode.UnprocessableEntity, missingPermission.StatusCode);
            fields["permission"] = "true";
            using var notes = await WebHelpers.PostAsync(client, post, token, fields);
            Assert.AreEqual(HttpStatusCode.OK, notes.StatusCode);
            fields["kind"] = "website";
            fields["url"] = "https://docs.example.org/";
            fields["scope"] = "page";
            using var page = await WebHelpers.PostAsync(client, post, token, fields);
            Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
            var appended = await Read();
            Assert.AreEqual(2, appended.Sources.Count(s => s.SyncQueued));
            Assert.AreEqual(approved.Id, appended.Sources.Single(s => KnowledgeVisitorAccess.HasApproval(link, s)).Id);
        }
        finally
        {
            await owner.Db.AgentKnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    private sealed class DocumentStore : IKnowledgeDocumentStore
    {
        public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SyncProvider : IKnowledgeProvider
    {
        public bool Evidence;
        public Task<bool> HasIndexedDocumentAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
            => Task.FromResult(Evidence);
        private int starts;
        public int StartCount => Volatile.Read(ref starts);
        public volatile bool CanComplete;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> CreateLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => Task.FromResult("LIBRARY001");
        public Task<string?> FindLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => Task.FromResult<string?>("ACTIVE");
        public Task<string> CreateSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(source.Id.ToString("N")[^10..]);
        public Task<string> SourceStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult("AVAILABLE");
        public Task<string> StartAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
        {
            var count = Interlocked.Increment(ref starts);
            Started.TrySetResult();
            return Task.FromResult($"JOB{count:D7}");
        }
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(CanComplete ? new KnowledgeSync("COMPLETE", 1, 0) : new KnowledgeSync("IN_PROGRESS", 0, 0));
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agentId, Guid revisionId,
            string query, CancellationToken ct, bool forVisitors = false) => throw new NotSupportedException();
    }
}
