CREATE TABLE dbo.RegressionCases (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL REFERENCES dbo.Account(Id) ON DELETE CASCADE,
    AgentId uniqueidentifier NOT NULL,
    CreatedUtc datetime2 NOT NULL,
    ProtectedDefinition nvarchar(max) NOT NULL,
    ProtectedResult nvarchar(max) NULL
);
CREATE INDEX IX_RegressionCases_Agent ON dbo.RegressionCases(AccountId, AgentId, CreatedUtc DESC);
