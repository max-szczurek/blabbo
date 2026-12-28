using System.Text;
using System.Xml.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Blabbo.Core.Knowledge;

namespace Blabbo.Web.Services;

public sealed class HelpManualWorker(IServiceScopeFactory scopes, IConfiguration config, IHttpClientFactory clients,
    ILogger<HelpManualWorker> log) : BackgroundService
{
    // The published download and the indexed document must have exactly the same digest.
    // Policy articles are static HTML shared with the public pages, never a network fetch.
    private static readonly Lazy<byte[]> Manual = new(BuildManual);
    public static Stream OpenManual() => new MemoryStream(Manual.Value, writable: false);

    private static byte[] BuildManual()
    {
        static Stream Resource(string name) => typeof(Program).Assembly.GetManifestResourceStream("Blabbo." + name)!;
        using var reader = new StreamReader(Resource("UserManual.md"));
        var text = new StringBuilder(reader.ReadToEnd().TrimEnd());
        foreach (var name in new[] { "Privacy", "Terms" })
        {
            using var stream = Resource(name + ".html");
            var article = XElement.Load(stream);
            // Make interior sections searchable even when the index splits the article.
            var title = article.Element("h1")!.Value;
            foreach (var block in article.Elements())
            {
                text.Append("\n\n").Append(block.Name.LocalName switch
                {
                    "h1" => "# ", "h2" => $"## {title} — ", "p" => "",
                    _ => throw new InvalidDataException("Unsupported policy block")
                });
                foreach (var link in block.Elements("a").ToArray())
                    link.ReplaceWith(new XText($"[{link.Value}]({link.Attribute("href")!.Value})"));
                text.Append(block.Value);
            }
        }
        return Encoding.UTF8.GetBytes(text.Append('\n').ToString());
    }
    public string State { get; private set; } = config["Blabbo:Help:ManualSlots"] == null ? "disabled" : "pending";
    public bool? PreviousVerified { get; private set; }
    public string? Digest { get; private set; }

    private static ManualSlot? Parse(string setting)
    {
        var parts = setting.Split(':');
        return parts.Length == 3 && Guid.TryParse(parts[0], out var source) && source != Guid.Empty
            && Guid.TryParseExact(parts[1], "N", out var original) && original != Guid.Empty
            && int.TryParse(parts[2], out var version) && version >= 0 ? new(source, original, version) : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var slots = config["Blabbo:Help:ManualSlots"]?.Split(',');
        if (slots == null) return;
        State = "blocked";
        var revision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!bool.TryParse(config["Blabbo:Help:Enabled"], out var enabled) || !enabled || slots.Length != 2 || Parse(slots[0]) is not { } a || Parse(slots[1]) is not { } b
            || a.SourceId == b.SourceId || !Guid.TryParse(config["Blabbo:Help:AgentId"], out var agent)
            || revision is not { Length: 40 })
        {
            log.LogError("Invalid Help manual slots, agent or release revision.");
            return;
        }

        using var resource = OpenManual();
        using var buffer = new MemoryStream();
        await resource.CopyToAsync(buffer, stoppingToken);
        var bytes = buffer.ToArray();
        Digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        State = "pending";
        var target = new ManualTarget(agent, a, b);
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(15);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<KnowledgeLibraries>();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                var result = await service.SyncManualAsync(target, bytes, Live, timeout.Token);
                var state = result.ToString().ToLowerInvariant();
                if (state != State) log.LogInformation("Help manual {Digest} sync state {State}", Digest, state);
                State = state;
                if (result is ManualState.Published or ManualState.Current) return;
                if (result == ManualState.Indexing && PreviousVerified == null)
                    PreviousVerified = await service.ProbeActiveManualAsync(target, timeout.Token);
                if (result is ManualState.Failed or ManualState.Blocked) delay = TimeSpan.FromMinutes(2);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                State = "retrying";
                log.LogWarning("Help manual sync will retry after {ErrorType}", ex.GetType().Name);
                delay = TimeSpan.FromMinutes(2);
            }
            await Task.Delay(delay, stoppingToken);
        }

        async Task<bool> Live(CancellationToken ct)
        {
            using var client = clients.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(12);
            var health = await client.GetFromJsonAsync<Health>("https://blabbo.dev/health", ct);
            return health?.Revision == revision && health.Status == "ok";
        }
    }

    private sealed record Health(string Status, string Revision);
}
