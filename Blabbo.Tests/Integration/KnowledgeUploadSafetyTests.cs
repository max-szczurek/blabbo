using System.Text;
using Amazon.Runtime;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Outbound;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeUploadSafetyTests
{
    [TestMethod]
    public async Task FailedUploadsRemainUnavailableAndCanBeRetriedOrRemoved()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var options = new KnowledgeOptions
        {
            AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve",
            DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId]
        };
        var store = new DocumentStore();
        var libraries = new KnowledgeLibraries(owner.Db, options, null!, null!, TimeProvider.System,
            NullLogger<KnowledgeLibraries>.Instance, store);
        try
        {
            var library = await libraries.CreateDocumentLibraryAsync(owner.AccountId, "Product docs", default);
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                Upload("unsupported.pdf", "%PDF-1.7", null), "A rich file cannot skip its scan.");
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                Upload("binary.txt", "ASCII followed by a null byte\0", null));
            Assert.HasCount(0, store.Objects);

            store.FailWrite = true;
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() => Upload("guide.txt", "Interrupted write", null));
            var pending = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.LibraryId == library);
            Assert.AreEqual("Uploading", pending.DocumentState);
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.AdvanceAsync(owner.AccountId, library, synchronize: true, delete: false, default));
            Assert.HasCount(1, store.Objects);

            store.FailWrite = false;
            await Upload("guide.txt", "Retried write", pending.Id);
            var completed = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.LibraryId == library);
            Assert.AreEqual("Stored", completed.DocumentState);
            Assert.AreEqual(pending.DocumentKey, completed.DocumentKey);
            Assert.AreEqual("Retried write", store.Objects[completed.DocumentKey!]);

            store.FailDelete = true;
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.DeleteDocumentAsync(owner.AccountId, library, completed.Id, default));
            Assert.AreEqual("Removing", await owner.Db.KnowledgeSources.AsNoTracking().Where(x => x.LibraryId == library)
                .Select(x => x.DocumentState).SingleAsync());
            store.FailDelete = false;
            await libraries.DeleteDocumentAsync(owner.AccountId, library, completed.Id, default);
            Assert.HasCount(0, store.Objects);
            Assert.IsFalse(await owner.Db.KnowledgeSources.AnyAsync(x => x.LibraryId == library));

            async Task Upload(string name, string body, Guid? source)
            {
                await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
                await libraries.UploadDocumentAsync(owner.AccountId, library, source, name, stream, true, default);
            }
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    [TestMethod]
    public async Task PublicDocumentRefreshKeepsTheOriginalUrlAndChecksTheDownload()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var options = new KnowledgeOptions
        {
            AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve",
            DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId]
        };
        var store = new DocumentStore();
        var remote = new PublicDocumentClient();
        var imports = new KnowledgePublicSources(remote, new SystemDnsResolver(), new DefaultIpPolicy(), new OutboundOptions());
        var libraries = new KnowledgeLibraries(owner.Db, options, null!, null!, TimeProvider.System,
            NullLogger<KnowledgeLibraries>.Instance, store, imports);
        var id = await libraries.CreateDocumentLibraryAsync(owner.AccountId, "Public documents", default);
        var url = "https://example.blob.core.windows.net/docs/guide.txt";
        try
        {
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.ImportPublicDocumentAsync(owner.AccountId, id, null, url + "?token=fixture", true, default));
            Assert.AreEqual(0, remote.Requests);
            remote.ContentType = "text/html; charset=utf-8";
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.ImportPublicDocumentAsync(owner.AccountId, id, null, url, true, default));
            Assert.HasCount(0, store.Objects);

            remote.ContentType = "text/plain";
            await libraries.ImportPublicDocumentAsync(owner.AccountId, id, null, url, true, default);
            var first = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.LibraryId == id);
            Assert.AreEqual(url, first.PublicDocumentUrl);
            var sibling = new KnowledgeSource
            {
                AccountId = owner.AccountId, LibraryId = id, SeedUrl = "https://example.org/",
                VisitorEligible = true, ApprovalVersion = 7, LastSuccessfulSyncUtc = DateTime.UtcNow, DataSourceId = "SIBLING001"
            };
            owner.Db.KnowledgeSources.Add(sibling);
            await owner.Db.SaveChangesAsync();
            remote.Text = "Second version of public notes.";
            await libraries.ImportPublicDocumentAsync(owner.AccountId, id, first.Id, url + "?ignored=fixture", true, default);
            var updated = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.Id == first.Id);
            Assert.IsTrue(updated.ApprovalVersion > first.ApprovalVersion);
            await owner.Db.Entry(sibling).ReloadAsync();
            Assert.AreEqual(7, sibling.ApprovalVersion);
            Assert.IsTrue(sibling.VisitorEligible);
            Assert.AreEqual(url, updated.PublicDocumentUrl);
            Assert.AreEqual(url, remote.LastRequestedUrl);
            Assert.AreNotEqual(first.DocumentKey, updated.DocumentKey);
            Assert.HasCount(1, store.Objects);
            Assert.AreEqual(remote.Text, store.Objects[updated.DocumentKey!]);
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    private sealed class PublicDocumentClient : IOutboundHttpClientFactory, IOutboundClient
    {
        public string ContentType { get; set; } = "text/plain";
        public string Text { get; set; } = "Initial public notes.";
        public string? LastRequestedUrl { get; private set; }
        public int Requests { get; private set; }
        public IOutboundClient Create() => this;
        public HttpClient CreateHttpClient(OutboundHttpClientOptions options, TimeSpan timeout) => throw new NotSupportedException();

        public Task<OutboundResponse> SendAsync(OutboundRequest request, OutboundCallOptions? options = null, CancellationToken ct = default)
        {
            Requests++;
            LastRequestedUrl = request.Url.AbsoluteUri;
            Assert.IsNull(request.Credential);
            Assert.AreEqual(0, options?.MaxRedirects);
            Assert.AreEqual(10 * 1024 * 1024, options?.MaxBytes);
            return Task.FromResult(new OutboundResponse(200, new Dictionary<string, string> { ["Content-Type"] = ContentType },
                Encoding.UTF8.GetBytes(Text), request.Url, 0));
        }
    }

    private sealed class DocumentStore : IKnowledgeDocumentStore
    {
        public Dictionary<string, string> Objects { get; } = [];
        public bool FailWrite { get; set; }
        public bool FailDelete { get; set; }

        public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
        {
            using var reader = new StreamReader(content);
            Objects[key] = await reader.ReadToEndAsync(ct);
            if (FailWrite) throw new AmazonServiceException("Simulated failure after saving the object");
        }

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            if (FailDelete) throw new AmazonServiceException("Simulated deletion failure");
            Objects.Remove(key);
            return Task.CompletedTask;
        }
    }
}
