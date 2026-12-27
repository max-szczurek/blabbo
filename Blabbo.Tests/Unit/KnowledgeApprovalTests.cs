using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class KnowledgeApprovalTests
{
    [TestMethod]
    public void OpeningForOneDraftCannotResurrectBlockedApprovalsOrChangeSiblingReads()
    {
        var library = new KnowledgeLibrary { State = "Ready", KnowledgeBaseId = "ready" };
        KnowledgeSource File(bool open) => new()
        {
            LibraryId = library.Id, VisitorEligible = open, DataSourceId = "indexed", LastSuccessfulSyncUtc = DateTime.UtcNow,
            Kind = KnowledgeSource.Document, DocumentKey = Guid.NewGuid().ToString(), DocumentState = "Stored"
        };
        var shared = File(true);
        var blocked = File(false);
        library.Sources.AddRange([shared, blocked]);
        KnowledgeSourceGrant Snapshot(KnowledgeSource s) => new(s.Id, s.ApprovalVersion, Guid.NewGuid(), s.DocumentKey);
        var oldAgent = JsonSerializer.Serialize(new[] { Snapshot(shared), Snapshot(blocked) });
        var original = KnowledgeVisitorAccess.ReadSources(library, oldAgent).Values.Single();
        Assert.AreEqual(shared.Id, original.SourceId);
        Assert.IsTrue(KnowledgeVisitorAccess.CanApprove(library, blocked));
        KnowledgeVisitorAccess.ChangeBarrier(library, blocked, true);
        Assert.AreEqual(original, KnowledgeVisitorAccess.ReadSources(library, oldAgent).Values.Single());
        var newAgent = JsonSerializer.Serialize(new[] { Snapshot(blocked) });
        Assert.AreEqual(blocked.Id, KnowledgeVisitorAccess.ReadSources(library, newAgent).Values.Single().SourceId);
        KnowledgeVisitorAccess.ChangeBarrier(library, blocked, false);
        Assert.IsEmpty(KnowledgeVisitorAccess.ReadSources(library, newAgent));
        KnowledgeVisitorAccess.ChangeBarrier(library, blocked, true);
        Assert.IsEmpty(KnowledgeVisitorAccess.ReadSources(library, newAgent));
        Assert.AreEqual(original, KnowledgeVisitorAccess.ReadSources(library, oldAgent).Values.Single());
    }

    [TestMethod]
    public void QueuedFailedAndReplacedDocumentsCannotReceiveNewApproval()
    {
        var library = new KnowledgeLibrary { State = "Ready", KnowledgeBaseId = "ready" };
        var source = new KnowledgeSource { DataSourceId = "indexed", LastSuccessfulSyncUtc = DateTime.UtcNow };
        source.SyncQueued = true;
        Assert.IsFalse(KnowledgeVisitorAccess.CanApprove(library, source));
        source.SyncQueued = false;
        source.SyncFailure = "stopped";
        Assert.IsFalse(KnowledgeVisitorAccess.CanApprove(library, source));
        source.SyncFailure = null;
        library.State = "Syncing";
        library.SyncSourceId = library.ReplacementSourceId = source.Id;
        Assert.IsFalse(KnowledgeVisitorAccess.CanApprove(library, source));
        library.SyncSourceId = library.ReplacementSourceId = Guid.NewGuid();
        Assert.IsTrue(KnowledgeVisitorAccess.CanApprove(library, source));
    }
}
