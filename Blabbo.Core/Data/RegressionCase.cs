namespace Blabbo.Core.Data;

public sealed class RegressionCase
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string ProtectedDefinition { get; set; } = "";
    public string? ProtectedEvidence { get; set; }
    public DateTime? EvidenceExpiresUtc { get; set; }
    public string? ProtectedResult { get; set; }
}
