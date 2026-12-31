ALTER TABLE dbo.AgentAlertState ADD IncidentId uniqueidentifier NULL;
GO
CREATE TABLE dbo.AgentIncident (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL,
    Resource nvarchar(48) NOT NULL,
    Level int NOT NULL,
    Capacity bigint NOT NULL,
    Peak bigint NOT NULL,
    Occurrences bigint NOT NULL,
    FirstUtc datetime2 NOT NULL,
    LastUtc datetime2 NOT NULL,
    RecoveredUtc datetime2 NULL,
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
CREATE INDEX IX_AgentIncident_History ON dbo.AgentIncident(AccountId,AgentId,FirstUtc DESC);
CREATE INDEX IX_AgentIncident_Expiry ON dbo.AgentIncident(LastUtc);
