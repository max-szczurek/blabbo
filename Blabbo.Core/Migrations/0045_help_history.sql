CREATE TABLE dbo.HelpHistoryConsent (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    UserId nvarchar(450) NOT NULL,
    CONSTRAINT UQ_HelpHistoryConsent_Account UNIQUE (AccountId)
);
CREATE TABLE dbo.HelpThread (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    ConsentId uniqueidentifier NOT NULL REFERENCES dbo.HelpHistoryConsent(Id) ON DELETE CASCADE,
    AgentId uniqueidentifier NOT NULL REFERENCES dbo.Agent(Id),
    UpdatedUtc datetime2 NOT NULL,
    ExpiresUtc datetime2 NOT NULL,
    Version uniqueidentifier NOT NULL,
    ProtectedTurns nvarchar(max) NOT NULL
);
CREATE INDEX IX_HelpThread_Recent ON dbo.HelpThread(ConsentId, UpdatedUtc DESC);
CREATE INDEX IX_HelpThread_Expiry ON dbo.HelpThread(ExpiresUtc);
CREATE INDEX IX_HelpThread_Agent ON dbo.HelpThread(AgentId);
