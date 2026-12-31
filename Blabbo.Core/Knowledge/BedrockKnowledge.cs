using Amazon;
using Amazon.BedrockAgent;
using Amazon.BedrockAgent.Model;
using Amazon.BedrockAgentRuntime;
using Amazon.BedrockAgentRuntime.Model;
using Amazon.Runtime;
using Amazon.Runtime.Documents;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Blabbo.Core.Data;

namespace Blabbo.Core.Knowledge;

public sealed class KnowledgeOptions
{
    public string AwsAccountId { get; set; } = "";
    public string Region { get; set; } = "us-east-1";
    public string ServiceRoleArn { get; set; } = "";
    public string RetrievalRoleArn { get; set; } = "";
    public string AzureFederationScope { get; set; } = "";
    public string WorkloadRoleArn { get; set; } = "";
    public bool UsesAzureFederation => AzureFederationScope.Length != 0 || WorkloadRoleArn.Length != 0;
    public int MaxDailyRetrievals { get; set; } = 100;
    public bool ConversationMemory { get; set; } = true;
    public Guid[] PilotAccounts { get; set; } = [];
    public string[] AllowedHosts { get; set; } = [];
    public bool AllowPublicWebsites { get; set; }
    public string DocumentBucket { get; set; } = "";
    public string DocumentScannerPath { get; set; } = "";
    public bool DocumentsConfigured => Configured && DocumentBucket == $"blabbo-knowledge-{AwsAccountId}-{Region}-an";
    public bool Configured => AwsAccountId.Length == 12 && AwsAccountId.All(char.IsAsciiDigit)
        && Region == "us-east-1" && MaxDailyRetrievals is >= 1 and <= 1000
        && ServiceRoleArn.StartsWith($"arn:aws:iam::{AwsAccountId}:role/", StringComparison.Ordinal)
        && RetrievalRoleArn.StartsWith($"arn:aws:iam::{AwsAccountId}:role/", StringComparison.Ordinal)
        && ServiceRoleArn != RetrievalRoleArn
        && (!UsesAzureFederation || (AzureFederationScope.StartsWith("api://", StringComparison.Ordinal)
            && AzureFederationScope.EndsWith("/.default", StringComparison.Ordinal)
            && WorkloadRoleArn.StartsWith($"arn:aws:iam::{AwsAccountId}:role/", StringComparison.Ordinal)
            && WorkloadRoleArn != RetrievalRoleArn && WorkloadRoleArn != ServiceRoleArn));
    public bool Allows(Guid accountId) => Configured && PilotAccounts.Contains(accountId);
}

public sealed record KnowledgeHit(string Text, string SourceUrl, Guid? DocumentId = null, string? DocumentName = null,
    Guid? SourceId = null)
{
    // Private preview attribution must never become a visitor access credential.
    internal KnowledgeRead? PreviewSource { get; init; }
    internal KnowledgeRead? Read { get; init; }
}
public sealed record KnowledgeSync(string State, long Indexed, long Failed);

public interface IKnowledgeProvider
{
    Task<string> CreateLibraryAsync(KnowledgeLibrary library, CancellationToken ct);
    Task<string?> FindLibraryAsync(KnowledgeLibrary library, CancellationToken ct);
    Task<string?> LibraryStateAsync(string id, CancellationToken ct);
    Task<string> CreateSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct);
    Task<string> SourceStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct);
    Task<string> StartAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct);
    Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct);
    Task<bool> HasIndexedDocumentAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => Task.FromResult(false);
    Task DeleteAsync(string id, CancellationToken ct);
    Task DeleteSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct);
    Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agentId, Guid revisionId, string query, CancellationToken ct, bool forVisitors = false);
}

public sealed class BedrockKnowledge(KnowledgeOptions options, Func<IAmazonBedrockAgent> provider,
    Func<IAmazonSecurityTokenService> sts) : IKnowledgeProvider
{
    private static string Name(KnowledgeLibrary library) => $"blabbo-{library.Id:N}";

    public async Task<string> CreateLibraryAsync(KnowledgeLibrary library, CancellationToken ct) =>
        (await provider().CreateKnowledgeBaseAsync(new CreateKnowledgeBaseRequest
        {
            Name = Name(library),
            ClientToken = $"blabbo-library-{library.Id:N}",
            RoleArn = options.ServiceRoleArn,
            KnowledgeBaseConfiguration = new()
            {
                Type = KnowledgeBaseType.MANAGED,
                ManagedKnowledgeBaseConfiguration = new() { EmbeddingModelType = "MANAGED" }
            }
        }, ct)).KnowledgeBase.KnowledgeBaseId;

    public async Task<string?> FindLibraryAsync(KnowledgeLibrary library, CancellationToken ct)
    {
        string? token = null;
        do
        {
            var response = await provider().ListKnowledgeBasesAsync(new() { NextToken = token }, ct);
            var match = response.KnowledgeBaseSummaries?.SingleOrDefault(x => x.Name == Name(library));
            if (match is not null) return match.KnowledgeBaseId;
            token = response.NextToken;
        }
        while (!string.IsNullOrEmpty(token));
        return null;
    }

    public async Task<string?> LibraryStateAsync(string id, CancellationToken ct)
    {
        try
        {
            var response = await provider().GetKnowledgeBaseAsync(new() { KnowledgeBaseId = id }, ct);
            return response.KnowledgeBase.Status.Value;
        }
        catch (Amazon.BedrockAgent.Model.ResourceNotFoundException) { return null; }
    }

    public async Task<string> CreateSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        var website = source.Kind == KnowledgeSource.Website;
        var name = website
            ? (source.Id == library.Id ? "public-website" : $"website-{source.Id:N}")
            : $"document-{source.Id:N}";
        var configuration = website ? WebsiteConfiguration(source) : DocumentConfiguration(source);
        return (await provider().CreateDataSourceAsync(new CreateDataSourceRequest
        {
            KnowledgeBaseId = library.KnowledgeBaseId,
            Name = name,
            ClientToken = website ? $"blabbo-website-{source.Id:N}" : $"blabbo-document-{source.Id:N}",
            DataDeletionPolicy = DataDeletionPolicy.DELETE,
            DataSourceConfiguration = new()
            {
                Type = DataSourceType.MANAGED_KNOWLEDGE_BASE_CONNECTOR,
                ManagedKnowledgeBaseConnectorConfiguration = new() { ConnectorParameters = configuration }
            }
        }, ct)).DataSource.DataSourceId;
    }

    private Dictionary<string, Document> DocumentConfiguration(KnowledgeSource source)
    {
        if (source.Kind != KnowledgeSource.Document || !options.DocumentsConfigured)
            throw new KnowledgeInputException("Document storage is unavailable.");
        return new()
        {
            ["type"] = "S3",
            ["version"] = "1",
            ["connectionConfiguration"] = new Dictionary<string, Document>
            {
                ["bucketName"] = options.DocumentBucket,
                ["bucketOwnerAccountId"] = options.AwsAccountId
            },
            ["filterConfiguration"] = new Dictionary<string, Document>
            {
                ["inclusionPrefixes"] = new Document(new List<Document> { KnowledgeDocuments.Prefix(source) }),
                ["maxFileSizeInMegaBytes"] = "10"
            }
        };
    }

    private static Dictionary<string, Document> WebsiteConfiguration(KnowledgeSource source)
    {
        var seed = new Uri(source.SeedUrl);
        var scope = source.CrawlHost ? seed.GetLeftPart(UriPartial.Authority) : seed.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var prefix = System.Text.RegularExpressions.Regex.Escape(scope);
        var filter = source.CrawlDepth == 0 ? $"^{prefix}/?$" : $"^{prefix}(?:/[^?#]*)?$";
        return new()
        {
            ["type"] = "WEB",
            ["version"] = "1",
            ["connectionConfiguration"] = new Dictionary<string, Document>
            {
                ["seedUrls"] = new Document(new List<Document> { source.SeedUrl }),
                ["authType"] = "NO_AUTH"
            },
            ["crawlConfiguration"] = new Dictionary<string, Document>
            {
                ["crawlDepth"] = source.CrawlDepth,
                ["maxLinksPerUrl"] = 8,
                ["maxCrawledUrlsPerMinute"] = 12,
                ["syncScope"] = source.CrawlHost ? "DOMAINS_ONLY" : "PATH_SPECIFIC",
                ["crawlAttachments"] = false
            },
            ["filterConfiguration"] = new Dictionary<string, Document>
            {
                ["inclusionPatterns"] = new Document(new List<Document> { filter }),
                ["maxFileSizeInMegaBytes"] = "1"
            }
        };
    }

    public async Task<string> SourceStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        try
        {
            return (await provider().GetDataSourceAsync(new()
            {
                KnowledgeBaseId = library.KnowledgeBaseId, DataSourceId = source.DataSourceId
            }, ct)).DataSource.Status.Value;
        }
        catch (Amazon.BedrockAgent.Model.ResourceNotFoundException) { return "ABSENT"; }
    }

    public async Task DeleteSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        try
        {
            await provider().DeleteDataSourceAsync(new()
            {
                KnowledgeBaseId = library.KnowledgeBaseId, DataSourceId = source.DataSourceId
            }, ct);
        }
        catch (Amazon.BedrockAgent.Model.ResourceNotFoundException) { }
    }

    public async Task<string> StartAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
        (await provider().StartIngestionJobAsync(new()
        {
            KnowledgeBaseId = library.KnowledgeBaseId, DataSourceId = source.DataSourceId,
            ClientToken = source.Id == library.Id
                ? $"blabbo-ingestion-{library.SyncRequestId:N}"
                : $"blabbo-ingestion-{library.SyncRequestId:N}-{source.Id:N}"
        }, ct)).IngestionJob.IngestionJobId;

    public async Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        var job = (await provider().GetIngestionJobAsync(new()
        {
            KnowledgeBaseId = library.KnowledgeBaseId, DataSourceId = source.DataSourceId,
            IngestionJobId = source.IngestionJobId
        }, ct)).IngestionJob;
        return new(job.Status.Value, (job.Statistics?.NumberOfNewDocumentsIndexed ?? 0)
            + (job.Statistics?.NumberOfModifiedDocumentsIndexed ?? 0), job.Statistics?.NumberOfDocumentsFailed ?? 0);
    }

    public async Task<bool> HasIndexedDocumentAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
    {
        if (!options.DocumentsConfigured || library.SyncRequestId is not { } syncId
            || source.AccountId != library.AccountId || source.LibraryId != library.Id
            || source.DataSourceId is not { } sourceId || source.DocumentKey is not { } key)
            return false;

        var uri = $"s3://{options.DocumentBucket}/{key}";
        if (!KnowledgeDocuments.HasCurrentObject(source, options.DocumentBucket, uri)) return false;

        var locations = new RetrievalFilter
        {
            OrAll =
            [
                EqualTo("_source_uri", uri),
                EqualTo("_source_uri", $"https://{options.DocumentBucket}.s3.amazonaws.com/{key}"),
                EqualTo("_source_uri", $"https://{options.DocumentBucket}.s3.{options.Region}.amazonaws.com/{key}")
            ]
        };
        var filter = new RetrievalFilter { AndAll = [EqualTo("_data_source_id", sourceId), locations] };
        // This worker operation is scoped to the library and its sync request. It returns no passages to callers.
        var results = await RetrieveAsync(library, library.Id, syncId, source.DocumentName ?? "Document", filter, 1, "NONE", ct);
        return results.Any(result => !string.IsNullOrWhiteSpace(result.Content?.Text) && DataSourceId(result) == sourceId
            && result.Location?.S3Location?.Uri is { } indexedUri
            && KnowledgeDocuments.HasCurrentObject(source, options.DocumentBucket, indexedUri));
    }

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        try { await provider().DeleteKnowledgeBaseAsync(new() { KnowledgeBaseId = id }, ct); }
        catch (Amazon.BedrockAgent.Model.ResourceNotFoundException) { }
    }

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agentId, Guid revisionId, string query, CancellationToken ct, bool forVisitors = false)
    {
        RetrievalFilter? filter = null;
        if (forVisitors)
        {
            var allowed = library.Sources.Select(s => s.DataSourceId).Where(id => id is not null)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (allowed.Length == 0) return [];
            var matches = allowed.Select(id => EqualTo("_data_source_id", id!)).ToList();
            filter = matches.Count == 1 ? matches[0] : new() { OrAll = matches };
        }

        var deferExcerpts = forVisitors && options.ConversationMemory;
        var results = await RetrieveAsync(library, agentId, revisionId, query, filter,
            deferExcerpts ? KnowledgeExcerpt.FetchCount : 10, "MANAGED", ct);
        var hits = new List<KnowledgeHit>();
        foreach (var result in results)
        {
            if (string.IsNullOrWhiteSpace(result.Content?.Text)) continue;
            var text = deferExcerpts ? result.Content.Text : KnowledgeExcerpt.ForQuery(result.Content.Text, query);
            var location = result.Location;
            // AWS reserves this metadata key. Matching a URL alone cannot establish provenance for overlapping crawls.
            var providerId = DataSourceId(result);
            if (forVisitors && providerId is null) continue;
            var sources = providerId is null
                ? library.Sources.AsEnumerable()
                : library.Sources.Where(s => s.DataSourceId == providerId);
            if (location?.WebLocation?.Url is { } url
                && sources.FirstOrDefault(source => KnowledgeWebsite.IsInScope(source, url)) is { } website)
                hits.Add(new(text, url, SourceId: providerId == null &&
                    sources.Count(s => KnowledgeWebsite.IsInScope(s, url)) > 1 ? null : website.Id));
            else if (options.DocumentsConfigured && location?.S3Location?.Uri is { } uri
                && sources.FirstOrDefault(source => KnowledgeDocuments.HasCurrentObject(source, options.DocumentBucket, uri)) is { } document)
                hits.Add(new(text, "", document.Id, document.DocumentName, document.Id));
            if (!deferExcerpts && hits.Count == 5) break;
        }
        return hits;
    }

    private static RetrievalFilter EqualTo(string key, string value) => new() { Equals = new() { Key = key, Value = value } };

    private static string? DataSourceId(KnowledgeBaseRetrievalResult result) =>
        result.Metadata?.TryGetValue("_data_source_id", out var value) == true && value.IsString() ? value.AsString() : null;

    private async Task<List<KnowledgeBaseRetrievalResult>> RetrieveAsync(KnowledgeLibrary library, Guid scopeId, Guid revisionId,
        string query, RetrievalFilter? filter, int resultCount, string reranking, CancellationToken ct)
    {
        var arn = $"arn:aws:bedrock:{options.Region}:{options.AwsAccountId}:knowledge-base/{library.KnowledgeBaseId}";
        var policy = KnowledgeScope.CreateRetrievePolicy(library.AccountId, scopeId, revisionId,
            options.AwsAccountId, options.Region, [new(library.AccountId, scopeId, revisionId, arn)]);
        var issued = await sts().AssumeRoleAsync(new()
        {
            RoleArn = options.RetrievalRoleArn, RoleSessionName = $"blabbo-{scopeId:N}",
            DurationSeconds = 900, Policy = policy
        }, ct);
        var c = issued.Credentials;
        using var runtime = new AmazonBedrockAgentRuntimeClient(
            new SessionAWSCredentials(c.AccessKeyId, c.SecretAccessKey, c.SessionToken),
            new AmazonBedrockAgentRuntimeConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region), MaxErrorRetry = 0 });
        var response = await runtime.RetrieveAsync(new()
        {
            KnowledgeBaseId = library.KnowledgeBaseId,
            RetrievalQuery = new() { Text = query },
            RetrievalConfiguration = new()
            {
                ManagedSearchConfiguration = new() { NumberOfResults = resultCount, RerankingModelType = reranking, Filter = filter }
            }
        }, ct);
        return response.RetrievalResults ?? [];
    }
}
