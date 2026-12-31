namespace Blabbo.Core.Data;

// One bounded state per agent and signal type. No visitor or conversation identifiers.
public sealed class AgentAlertState
{
    public Guid AgentId { get; set; }
    public required string Resource { get; set; }
    public Guid Revision { get; set; }
    public DateTime LastUtc { get; set; }
    public int Level { get; set; }
    public string Events { get; set; } = "[]";
}
