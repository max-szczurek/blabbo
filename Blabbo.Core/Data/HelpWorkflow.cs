namespace Blabbo.Core.Data;

// Guid.Empty is the owner's New agent slot until a reviewed creation binds it.
public sealed class HelpWorkflow
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    public Guid AgentId { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public string Goal { get; set; } = "";
    public string? PreviousPlanJson { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public List<HelpWorkflowStep> Steps { get; set; } = [];
}

public sealed class HelpWorkflowStep
{
    public Guid WorkflowId { get; set; }
    public string Kind { get; set; } = "";
    public int Position { get; set; }
    public string State { get; set; } = "pending";
}

public sealed class HelpWorkflowEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid WorkflowId { get; set; }
    public string Action { get; set; } = "";
    public string? Kind { get; set; }
    public DateTime CreatedUtc { get; set; }
}
