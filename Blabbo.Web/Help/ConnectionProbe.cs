using System.Security.Cryptography;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.Outbound;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// The model only selects a named connection and operation. Bind approval to the saved
// request, including credentials, without storing header values in the Help session.
internal sealed record ConnectionProbe(string Action, string Name)
{
    private static async Task<Connection?> FindAsync(BlabboDbContext db, Guid owner, string name, CancellationToken ct) =>
        await db.Connections.SingleOrDefaultAsync(c => c.AccountId == owner && c.DeletedUtc == null && c.Name == name, ct);

    private string Stamp(Connection c) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Action, c.AccountId, c.Id, c.Name, c.Kind, c.BaseUrl, c.AuthType, c.AuthHeaderName,
        c.SecretId, c.StaticHeadersJson, c.TimeoutSeconds, c.UpdatedUtc
    })));

    internal async Task<DraftProposal?> PrepareAsync(Guid owner, JsonElement input, IServiceProvider services,
        DateTimeOffset now, CancellationToken ct)
    {
        if (Action is not ("test" or "discover") || string.IsNullOrWhiteSpace(Name)) return null;
        var c = await FindAsync(services.GetRequiredService<BlabboDbContext>(), owner, Name, ct);
        var discover = Action == "discover";
        if (c == null || c.Kind is not ("Mcp" or "Http") || discover && c.Kind != "Mcp" ||
            !Uri.TryCreate(c.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            OutboundUrlValidator.Validate(uri, services.GetRequiredService<OutboundOptions>()) != null) return null;

        DraftProposal.Change[] details = [
            new("Destination", "", uri.AbsoluteUri),
            new("Requests", "", c.Kind == "Http" ? "HTTP GET" : "MCP initialization and tools/list"),
            new("Authentication", "", c.AuthType == "None" ? "None" : "Send saved credentials"),
            new("Custom headers", "", c.StaticHeadersJson is null or "" or "{}" ? "None" : "Send saved headers"),
            new("Timeout", "", $"{c.TimeoutSeconds} seconds"),
            new("Effect", "", discover ? "Update status and refresh the saved tool catalog. Changed tools may need review." :
                "Update connection status only. Keep the saved tool catalog.")
        ];
        return new(owner, "", default, new(Guid.NewGuid(), SharedProposal.Picker,
            $"{(discover ? "Discover MCP tools" : "Test connection")} · {c.Name}", now.AddMinutes(10), details, Action),
            Shared: new("shared_probe", input, Stamp(c), this));
    }

    internal async Task<IResult> RunAsync(DraftProposal proposal, BlabboDbContext db, IConnectionService connections,
        string user, TimeProvider clock, CancellationToken ct)
    {
        var owner = proposal.Owner;
        // Use the same scoped, tracked connection as ConnectionService. Do not hold
        // a database transaction over the network or retry an approved operation.
        var c = await FindAsync(db, owner, Name, ct);
        if (c == null || proposal.Shared?.Stamp != Stamp(c) || proposal.Card.Action != Action ||
            proposal.Card.Expires <= clock.GetUtcNow()) return Results.StatusCode(412);

        db.ManagementEvents.Add(new ManagementEvent { AccountId = owner, ActorId = user, ResourceId = c.Id,
            CreatedUtc = clock.GetUtcNow().UtcDateTime, Operation = $"help.connection.{Action}", RequestId = proposal.Card.Id });
        await db.SaveChangesAsync(ct);
        TestResult? result;
        IReadOnlyList<McpToolSnapshot> tools = [];
        if (Action == "discover") (result, tools) = await connections.DiscoverAsync(owner, c.Id, ct);
        else result = await connections.TestAsync(owner, c.Id, ct);
        if (result == null) return Results.Conflict();
        return Results.Ok(new { saved = true, resourceId = c.Id, page = "Connections", result.Ok,
            result.Message, tools = tools.Where(_ => result.Ok).Take(20).Select(t => new {
                name = t.ToolName, description = t.Description.Length > 240 ? t.Description[..240] + "…" : t.Description
            }).ToArray() });
    }
}
