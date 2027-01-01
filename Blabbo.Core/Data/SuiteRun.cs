namespace Blabbo.Core.Data;

public sealed class SuiteRun
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public bool Active { get; set; } = true;
    public bool CancelRequested { get; set; }
    public string State { get; set; } = "Queued";
    public string Snapshot { get; set; } = "";
    public string Progress { get; set; } = "[]";
    public string? ProtectedClient { get; set; }
    [System.ComponentModel.DataAnnotations.Timestamp]
    public byte[] Version { get; set; } = [];
}
