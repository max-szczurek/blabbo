ALTER TABLE dbo.RegressionCases ADD
    ProtectedEvidence nvarchar(max) NULL,
    EvidenceExpiresUtc datetime2 NULL;
GO
CREATE INDEX IX_RegressionCases_EvidenceExpiry ON dbo.RegressionCases(EvidenceExpiresUtc)
    WHERE EvidenceExpiresUtc IS NOT NULL;
