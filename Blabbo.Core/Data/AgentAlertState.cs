namespace Blabbo.Core.Data;

// One bounded state per agent and signal type. No visitor or conversation identifiers.
public sealed class AgentAlertState
{
    public Guid AgentId { get; set; }
    public required string Resource { get; set; }
    public Guid? IncidentId { get; set; }
    public Guid Revision { get; set; }
    public DateTime LastUtc { get; set; }
    public int Level { get; set; }
    public string Events { get; set; } = "[]";
}

public sealed class AgentIncident
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public required string Resource { get; set; }
    public int Level { get; set; }
    public long Capacity { get; set; }
    public long Peak { get; set; }
    public long Occurrences { get; set; }
    public DateTime FirstUtc { get; set; }
    public DateTime LastUtc { get; set; }
    public DateTime? RecoveredUtc { get; set; }
}
