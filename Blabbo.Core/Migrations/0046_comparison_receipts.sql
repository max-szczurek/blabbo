-- One-time approvals across replicas. Never store the question, answer or signed ticket.
CREATE TABLE dbo.ComparisonReceipt (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ComparisonReceipt_Created ON dbo.ComparisonReceipt(CreatedUtc);
