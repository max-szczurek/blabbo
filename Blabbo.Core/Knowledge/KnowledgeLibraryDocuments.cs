using Amazon.Runtime;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Blabbo.Core.Knowledge;

public sealed partial class KnowledgeLibraries
{
    public async Task UploadDocumentAsync(Guid accountId, Guid libraryId, Guid? replaces, string fileName,
        Stream content, bool permission, CancellationToken ct, bool fromEditor = false)
    {
        // The worker may claim the previous file while this one is being scanned.
        // Retry only a rejected reservation, never a potentially committed storage write.
        ValidatedKnowledgeDocument? upload = null;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var (library, source) = await DocumentTargetAsync(accountId, libraryId, replaces, permission, ct, allowAppend: replaces is null);
                if (source.PublicDocumentUrl is not null || source.IsPastedText)
                    throw new KeyNotFoundException();
                upload ??= await KnowledgeDocuments.ReadAsync(fileName, content, options.DocumentScannerPath, ct);
                await StoreDocumentAsync(library, source, upload, replaces is null, ct, fromEditor);
                return;
            }
            catch (KnowledgeInputException ex) when (fromEditor && replaces is null && ex.ReservationConflict && attempt < 6)
            {
                db.ChangeTracker.Clear();
                await Task.Delay(Math.Min(250 << attempt, 4000), ct);
            }
        }
    }

    public async Task ImportPublicDocumentAsync(Guid accountId, Guid libraryId, Guid? sourceId, string? url,
        bool permission, CancellationToken ct, bool fromEditor = false)
    {
        var (library, source) = await DocumentTargetAsync(accountId, libraryId, sourceId, permission, ct);
        if (sourceId != null && source.PublicDocumentUrl is null) throw new KeyNotFoundException();
        var link = KnowledgeWebsite.ParsePublicUrl(source.PublicDocumentUrl ?? url)
            ?? throw new KnowledgeInputException("Enter a public HTTPS document link without a query or fragment.");
        if (sourceId is null && library.Sources.Any(s => s.PublicDocumentUrl == link.AbsoluteUri))
            throw new KnowledgeInputException("This document link is already in the library. Refresh the existing source.");
        var document = await PublicSources.ReadDocumentAsync(link, options.DocumentScannerPath, ct);
        source.PublicDocumentUrl = link.AbsoluteUri;
        await StoreDocumentAsync(library, source, document, sourceId is null, ct, fromEditor);
    }

    public async Task SavePastedTextAsync(Guid accountId, Guid libraryId, Guid? sourceId, string? title,
        string? text, bool permission, CancellationToken ct, bool fromEditor = false)
    {
        var (library, source) = await DocumentTargetAsync(accountId, libraryId, sourceId, permission, ct);
        if (sourceId != null && !source.IsPastedText) throw new KeyNotFoundException();
        title = title?.Trim();
        if (title is not { Length: > 0 and <= 200 } || title.Any(c =>
            char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new KnowledgeInputException("Enter a title of up to 200 characters.");
        if (text is not { Length: > 0 and <= 100_000 } || string.IsNullOrWhiteSpace(text))
            throw new KnowledgeInputException("Enter up to 100,000 characters of text.");
        using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text), writable: false);
        var document = await KnowledgeDocuments.ReadAsync("pasted.txt", bytes, options.DocumentScannerPath, ct);
        source.IsPastedText = true;
        await StoreDocumentAsync(library, source, document with { Name = title }, sourceId is null, ct, fromEditor);
    }

    private async Task<(KnowledgeLibrary Library, KnowledgeSource Source)> DocumentTargetAsync(Guid accountId,
        Guid libraryId, Guid? replaces, bool permission, CancellationToken ct, bool allowAppend = false)
    {
        RequireUploadAccess(accountId);
        if (!permission) throw new KnowledgeInputException("Confirm you have permission to index this content.");
        var library = await EditableLibraryAsync(accountId, libraryId, ct, allowAppend);
        var source = replaces is { } id ? FindDocument(library, id) : new KnowledgeSource
        {
            AccountId = accountId, LibraryId = library.Id, Kind = KnowledgeSource.Document
        };
        if (source.DocumentState == "Removing") throw new KnowledgeInputException("This document is being removed.");
        if (replaces is null && library.Sources.Count >= MaxSourcesPerLibrary)
            throw new KnowledgeInputException("Early access supports up to five sources per library.");
        return (library, source);
    }

    private async Task StoreDocumentAsync(KnowledgeLibrary library, KnowledgeSource source, ValidatedKnowledgeDocument upload,
        bool isNew, CancellationToken ct, bool fromEditor)
    {
        if (source.DocumentState == "Uploading" && source.DocumentKey?.StartsWith(
            KnowledgeDocuments.Prefix(source) + "help-", StringComparison.Ordinal) == true)
            throw new KnowledgeInputException("This upload is reserved for automatic Help updates.");
        await PrepareDocumentAsync(library, source, upload, isNew, ct, privateAppend: fromEditor && isNew);
        await WriteDocumentAsync(library, source, upload, ct, queue: fromEditor);
    }

    private async Task PrepareDocumentAsync(KnowledgeLibrary library, KnowledgeSource source,
        ValidatedKnowledgeDocument upload, bool isNew, CancellationToken ct, string? manualKey = null, bool privateAppend = false)
    {
        var retry = source.DocumentState == "Uploading";
        if (retry)
        {
            if (Path.GetExtension(source.DocumentKey) != upload.Extension)
                throw new KnowledgeInputException("Retry this upload with the same file type, or remove it first.");
        }
        else
        {
            source.PreviousDocumentKey = source.DocumentKey;
            source.DocumentKey = manualKey ?? KnowledgeDocuments.Prefix(source) + Guid.NewGuid().ToString("N") + upload.Extension;
        }
        source.DocumentName = upload.Name;
        source.DocumentState = "Uploading";
        source.SyncQueued = false;
        source.PermissionConfirmedUtc = Now;
        source.LastSuccessfulSyncUtc = null;
        source.LastSyncAttemptUtc = null;
        source.SyncFailure = null;
        if (isNew) library.Sources.Add(source);

        if (!isNew && source.PublicDocumentUrl is null && !source.IsPastedText)
        {
            if (!retry || library.ReplacementSourceId != source.Id)
                source.ApprovalVersion++;
            if (library.State == "Ready" || library.ReplacementSourceId != null)
                library.ReplacementSourceId = source.Id;
            library.SourceSetVersion++;
        }
        else if (privateAppend) library.SourceSetVersion++;
        else InvalidateVisitorApprovals(library);

        await BeginDocumentChangeAsync(library, ct);
    }

    private async Task WriteDocumentAsync(KnowledgeLibrary library, KnowledgeSource source,
        ValidatedKnowledgeDocument upload, CancellationToken ct, bool queue = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            await using var bytes = new MemoryStream(upload.Bytes, writable: false);
            await DocumentStore.PutAsync(source.DocumentKey!, bytes, upload.ContentType, timeout.Token);
            if (source.PreviousDocumentKey is { } previous)
                await DocumentStore.DeleteAsync(previous, timeout.Token);
            source.PreviousDocumentKey = null;
            source.DocumentState = "Stored";
            source.SyncQueued = queue || source.PublicDocumentUrl is null && !source.IsPastedText;
        }
        catch (Exception ex) when (IsStorageFailure(ex, ct))
        {
            log.LogWarning("Writing the knowledge document failed ({ErrorType}).", ex.GetType().Name);
            throw new KnowledgeInputException("The upload could not finish. Retry the document upload or remove it.");
        }
        finally
        {
            library.LeaseUntilUtc = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    public async Task DeleteDocumentAsync(Guid accountId, Guid libraryId, Guid sourceId, CancellationToken ct)
    {
        RequireUploadAccess(accountId);
        var library = await EditableLibraryAsync(accountId, libraryId, ct);
        var source = FindDocument(library, sourceId);
        source.DocumentState = "Removing";
        source.SyncQueued = false;
        source.LastSyncAttemptUtc = null;
        source.SyncFailure = null;

        InvalidateVisitorApprovals(library);
        await BeginDocumentChangeAsync(library, ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            await RemoveObjectsAsync(source, timeout.Token);
            if (source.DataSourceId is null) RemoveDocument(library, source);
        }
        catch (Exception ex) when (IsStorageFailure(ex, ct))
        {
            log.LogWarning("Deleting the knowledge document failed ({ErrorType}).", ex.GetType().Name);
            throw new KnowledgeInputException("The document is unavailable to agents. Sync the library to retry removal.");
        }
        finally
        {
            library.LeaseUntilUtc = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private async Task BeginDocumentChangeAsync(KnowledgeLibrary library, CancellationToken ct)
    {
        if (library.State != "Syncing")
        {
            library.State = "New";
            library.Failure = null;
            library.LastSyncAttemptUtc = null;
        }
        library.LeaseUntilUtc = Now.AddMinutes(2);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new KnowledgeInputException("The library changed. Reload it before continuing.") { ReservationConflict = true };
        }
    }

    private async Task<bool> SynchronizeRemovalAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        await RemoveObjectsAsync(source, ct);
        var state = source.DataSourceId is null ? "ABSENT" : await provider.SourceStateAsync(library, source, ct);
        if (state is "ABSENT" or "DELETING")
        {
            RemoveDocument(library, source);
            return true;
        }
        if (state == "CREATING") return false;
        if (state != "AVAILABLE")
        {
            FailSource(library, source, "Bedrock could not remove a document source. Retry processing.");
            return false;
        }
        if (source.IngestionJobId is null)
        {
            source.IngestionJobId = await provider.StartAsync(library, source, ct);
            return false;
        }
        var sync = await provider.SyncStateAsync(library, source, ct);
        if (sync.State is "STARTING" or "IN_PROGRESS" or "STOPPING") return false;
        if (sync.State != "COMPLETE" || sync.Failed > 0)
        {
            FailSource(library, source, "Bedrock could not remove the indexed document. Retry processing.");
            return false;
        }
        await provider.DeleteSourceAsync(library, source, ct);
        RemoveDocument(library, source);
        return true;
    }

    private void RemoveDocument(KnowledgeLibrary library, KnowledgeSource source)
    {
        library.Sources.Remove(source);
        db.KnowledgeSources.Remove(source);
    }

    private async Task RemoveObjectsAsync(KnowledgeSource source, CancellationToken ct)
    {
        if (source.DocumentKey is { } key) await DocumentStore.DeleteAsync(key, ct);
        if (source.PreviousDocumentKey is { } previous) await DocumentStore.DeleteAsync(previous, ct);
    }

    private async Task<KnowledgeLibrary> EditableLibraryAsync(Guid accountId, Guid libraryId, CancellationToken ct, bool allowAppend = false)
    {
        var library = await Owned(accountId).Include(x => x.Sources).SingleOrDefaultAsync(x => x.Id == libraryId, ct)
            ?? throw new KeyNotFoundException();
        if (library.State == "Deleting" || library.LeaseUntilUtc > Now
            || library.State == "Syncing" && !(allowAppend && library.SyncSourceId.HasValue))
            throw new KnowledgeInputException("Wait for the current library operation to finish.")
                { ReservationConflict = library.State != "Deleting" && library.LeaseUntilUtc > Now };
        return library;
    }

    private static KnowledgeSource FindDocument(KnowledgeLibrary library, Guid id) =>
        library.Sources.SingleOrDefault(x => x.Id == id && x.Kind == KnowledgeSource.Document) ?? throw new KeyNotFoundException();

    private void RequireUploadAccess(Guid accountId)
    {
        RequirePilot(accountId);
        _ = DocumentStore;
    }

    private KnowledgePublicSources PublicSources => publicSources
        ?? throw new KnowledgeInputException("Public source import is unavailable.");

    private IKnowledgeDocumentStore DocumentStore => options.DocumentsConfigured && documents is not null
        ? documents : throw new KnowledgeInputException("Document storage is unavailable.");

    private static bool IsStorageFailure(Exception error, CancellationToken ct) =>
        error is AmazonClientException or AmazonServiceException
        || error is OperationCanceledException && !ct.IsCancellationRequested;
}
