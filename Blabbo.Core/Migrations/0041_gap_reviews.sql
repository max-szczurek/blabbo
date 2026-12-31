-- Reviews expire and are deleted with the original diagnostic.
ALTER TABLE dbo.TurnDiagnostics ADD GapReview tinyint NULL
    CONSTRAINT CK_TurnDiagnostics_GapReview CHECK (GapReview IN (1,2));
GO
CREATE INDEX IX_TurnDiagnostics_Recent ON dbo.TurnDiagnostics(AccountId,AgentId,CreatedUtc DESC,Id DESC);
