namespace Blabbo.Core.Data;

public sealed class TurnDiagnostic
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public Guid? ConversationId { get; set; }
    public Guid? TurnId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public byte? GapReview { get; set; }
    public string? ProtectedKnowledge { get; set; }
    public string Payload { get; set; } = "";
}
