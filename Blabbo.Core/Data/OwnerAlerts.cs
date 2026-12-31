namespace Blabbo.Core.Data;

public sealed class OwnerAlertPreference
{
    public Guid AgentId { get; set; }
    public Guid AccountId { get; set; }
    public Guid Revision { get; set; }
    public string RecipientHash { get; set; } = "";
    public string Resources { get; set; } = "";
    public DateTime ChangedUtc { get; set; }
    public DateTime? LastTestUtc { get; set; }
    public bool Muted { get; set; }
}

public sealed class OwnerAlertDelivery
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public Guid AccountId { get; set; }
    public Guid Revision { get; set; }
    public string Resource { get; set; } = "";
    public int Level { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime DueUtc { get; set; }
    public string Status { get; set; } = "Queued";
    public int Attempts { get; set; }
    public byte[] Stamp { get; set; } = [];
}
