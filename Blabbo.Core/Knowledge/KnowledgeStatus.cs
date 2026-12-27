using Blabbo.Core.Data;

namespace Blabbo.Core.Knowledge;

public enum VisitorSourceStatus
{
    Live, Published, Indexing, AwaitingIndexing, CheckSource, NeedsApproval, ReadyToPublish, NotApproved, Unavailable
}

// Display state only. Authorization always goes through KnowledgeVisitorAccess.
public static class KnowledgeStatus
{
    public sealed record SourceState(string Processing, string DraftApproval, string VisitorAccess,
        bool CanApprove, bool PendingRemoval);

    public static SourceState Describe(KnowledgeLibrary library, KnowledgeSource source,
        KnowledgeSelection draft, KnowledgeSelection published, bool enabled)
    {
        var version = new KnowledgeSourceApproval(source.Id, source.ApprovalVersion);
        var selected = draft.VisitorSources?.Contains(version) == true;
        var review = draft.VisitorSourcesNeedingReview?.Contains(source.Id) == true;
        var wasApproved = published.VisitorSources?.Contains(version) == true;
        var available = wasApproved && KnowledgeVisitorAccess.CanSearch(library)
            && KnowledgeVisitorAccess.IsSearchableSource(library, source);
        return new(Processing(library, source),
            selected ? "Approved" : review ? "Review required" : "Private",
            !available ? "Off" : enabled ? "Live" : "Published · agent disabled",
            draft.Libraries.Contains(library.Id) && KnowledgeVisitorAccess.CanApprove(library, source),
            wasApproved && !selected);
    }

    public static string Processing(KnowledgeLibrary library, KnowledgeSource source)
    {
        if (source.DocumentState == "Removing" || library.State == "Deleting") return "Removing";
        if (source.SyncFailure != null || source.DocumentState == "Uploading") return "Needs attention";
        if (source.SyncQueued || library.State == "Syncing" && (library.SyncSourceId == null || library.SyncSourceId == source.Id)
            && source.CompletedSyncRequestId != library.SyncRequestId) return "Processing";
        if (KnowledgeVisitorAccess.IsIndexed(source)) return "Ready";
        return library.State == "Failed" ? "Needs attention" : "Update needed";
    }

    public static string Label(VisitorSourceStatus status) => status switch
    {
        VisitorSourceStatus.Live => "Live",
        VisitorSourceStatus.Published => "Published · agent disabled",
        VisitorSourceStatus.Indexing => "Processing",
        VisitorSourceStatus.AwaitingIndexing => "Waiting for processing",
        VisitorSourceStatus.CheckSource => "Needs attention",
        VisitorSourceStatus.NeedsApproval => "Review required",
        VisitorSourceStatus.ReadyToPublish => "Approved",
        VisitorSourceStatus.Unavailable => "Unavailable",
        _ => "Private"
    };

    public static string Library(KnowledgeLibrary library) => library.State switch
    {
        "Deleting" => "Deleting",
        "Syncing" => "Processing",
        _ when library.Sources.Any(s => s.SyncQueued) => "Processing",
        "Failed" => "Needs attention",
        _ when library.Sources.Count == 0 => "Empty",
        _ when library.Sources.Any(s => s.SyncFailure != null || s.DocumentState == "Uploading") => "Needs attention",
        "Ready" => "Ready",
        _ => "Update needed"
    };

    public static VisitorSourceStatus ForAgent(KnowledgeLibrary library, KnowledgeSource source,
        KnowledgeSelection draft, KnowledgeSelection published, bool enabled, bool needsReview)
    {
        if (library.State == "Deleting" || source.DocumentState == "Removing") return VisitorSourceStatus.Unavailable;
        if (source.SyncFailure != null || source.DocumentState == "Uploading") return VisitorSourceStatus.CheckSource;
        if (source.SyncQueued || library.State == "Syncing" && (library.SyncSourceId is null || library.SyncSourceId == source.Id)
            && source.CompletedSyncRequestId != library.SyncRequestId)
            return VisitorSourceStatus.Indexing;
        if (!KnowledgeVisitorAccess.IsIndexed(source)) return VisitorSourceStatus.AwaitingIndexing;
        if (!KnowledgeVisitorAccess.CanApprove(library, source))
            return library.State == "Syncing" ? VisitorSourceStatus.Indexing : VisitorSourceStatus.Unavailable;

        var approval = new KnowledgeSourceApproval(source.Id, source.ApprovalVersion);
        if (published.VisitorSources?.Contains(approval) == true)
            return enabled ? VisitorSourceStatus.Live : VisitorSourceStatus.Published;
        if (draft.VisitorSources?.Contains(approval) == true) return VisitorSourceStatus.ReadyToPublish;
        return needsReview ? VisitorSourceStatus.NeedsApproval : VisitorSourceStatus.NotApproved;
    }
}
