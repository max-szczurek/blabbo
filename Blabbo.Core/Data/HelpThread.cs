namespace Blabbo.Core.Data;

// Re-enabling history creates a new consent. In-flight work cannot reuse an old one.
public sealed class HelpHistoryConsent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string UserId { get; set; } = "";
}

public sealed class HelpThread
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ConsentId { get; set; }
    public Guid AgentId { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public DateTime UpdatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string ProtectedTurns { get; set; } = "";
}
