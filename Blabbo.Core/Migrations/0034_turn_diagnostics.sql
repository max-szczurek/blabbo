CREATE TABLE dbo.TurnDiagnostics (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    AgentId uniqueidentifier NOT NULL,
    ConversationId uniqueidentifier NULL,
    TurnId uniqueidentifier NULL,
    CreatedUtc datetime2 NOT NULL,
    Payload nvarchar(max) NOT NULL
);
CREATE INDEX IX_TurnDiagnostics_Conversation ON dbo.TurnDiagnostics(AccountId,AgentId,ConversationId,CreatedUtc DESC);
CREATE INDEX IX_TurnDiagnostics_Expiry ON dbo.TurnDiagnostics(CreatedUtc);
