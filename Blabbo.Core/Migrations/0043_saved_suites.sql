CREATE TABLE dbo.SuiteRuns (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    AgentId uniqueidentifier NOT NULL,
    CreatedUtc datetime2 NOT NULL,
    UpdatedUtc datetime2 NOT NULL,
    Active bit NOT NULL,
    CancelRequested bit NOT NULL,
    State nvarchar(32) NOT NULL,
    Snapshot varchar(64) NOT NULL,
    Progress nvarchar(max) NOT NULL,
    ProtectedClient nvarchar(max) NULL,
    Version rowversion NOT NULL,
    FOREIGN KEY (AccountId,AgentId) REFERENCES dbo.Agent(AccountId,Id) ON DELETE CASCADE
);
CREATE UNIQUE INDEX UX_SuiteAgent ON dbo.SuiteRuns(AgentId) WHERE Active = 1;
CREATE INDEX IX_SuiteQueue ON dbo.SuiteRuns(Active, State, CreatedUtc);
CREATE INDEX IX_SuiteHistory ON dbo.SuiteRuns(AccountId, AgentId, CreatedUtc DESC);
GO
