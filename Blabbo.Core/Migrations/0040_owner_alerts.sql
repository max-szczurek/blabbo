CREATE TABLE dbo.OwnerAlertPreference (
    AgentId uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    Revision uniqueidentifier NOT NULL,
    RecipientHash varchar(64) NOT NULL,
    Resources varchar(200) NOT NULL,
    ChangedUtc datetime2 NOT NULL,
    LastTestUtc datetime2 NULL,
    Muted bit NOT NULL,
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
GO
-- An incident ID doubles as the durable deduplication key. Tests get a fresh ID.
CREATE TABLE dbo.OwnerAlertDelivery (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AgentId uniqueidentifier NOT NULL,
    AccountId uniqueidentifier NOT NULL,
    Revision uniqueidentifier NOT NULL,
    Resource varchar(48) NOT NULL,
    Level int NOT NULL,
    CreatedUtc datetime2 NOT NULL,
    DueUtc datetime2 NOT NULL,
    Status varchar(24) NOT NULL,
    Attempts int NOT NULL,
    Stamp rowversion,
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
CREATE INDEX IX_OwnerAlertDelivery_Due ON dbo.OwnerAlertDelivery(Status,DueUtc);
CREATE INDEX IX_OwnerAlertDelivery_Agent ON dbo.OwnerAlertDelivery(AccountId,AgentId,CreatedUtc DESC);
CREATE INDEX IX_OwnerAlertDelivery_Expiry ON dbo.OwnerAlertDelivery(CreatedUtc);
