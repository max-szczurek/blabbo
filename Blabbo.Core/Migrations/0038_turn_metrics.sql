-- The receipt and aggregate commit together. Never store event bodies.
CREATE TABLE dbo.TurnMetricReceipt (
    RequestId uniqueidentifier NOT NULL PRIMARY KEY,
    AccountId uniqueidentifier NOT NULL,
    RootId uniqueidentifier NOT NULL,
    StartedUtc datetime2 NOT NULL,
    FOREIGN KEY (AccountId, RootId) REFERENCES dbo.Agent(AccountId, Id) ON DELETE CASCADE
);
CREATE INDEX IX_TurnMetricReceipt_Expiry ON dbo.TurnMetricReceipt(StartedUtc);
CREATE INDEX IX_TurnMetricReceipt_Owner ON dbo.TurnMetricReceipt(AccountId, RootId);

CREATE TABLE dbo.TurnMetricDaily (
    AccountId uniqueidentifier NOT NULL, RootId uniqueidentifier NOT NULL, AgentId uniqueidentifier NOT NULL,
    DateUtc date NOT NULL, Revision varchar(32) NOT NULL, Surface varchar(12) NOT NULL,
    Traffic varchar(20) NOT NULL, Outcome varchar(48) NOT NULL, FirstBucket int NOT NULL, TotalBucket int NOT NULL,
    FirstSeenUtc datetime2 NOT NULL, Requests bigint NOT NULL, Accepted bigint NOT NULL,
    QuotaRejected bigint NOT NULL, Calls bigint NOT NULL, Retries bigint NOT NULL,
    InputTokens bigint NOT NULL, OutputTokens bigint NOT NULL,
    PRIMARY KEY (AccountId,RootId,DateUtc,AgentId,Revision,Surface,Traffic,Outcome,FirstBucket,TotalBucket),
    FOREIGN KEY (AccountId, RootId) REFERENCES dbo.Agent(AccountId, Id) ON DELETE CASCADE
);
CREATE INDEX IX_TurnMetricDaily_Expiry ON dbo.TurnMetricDaily(DateUtc);
GO
CREATE PROCEDURE dbo.WriteTurnMetrics @batch nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    BEGIN TRANSACTION;
    -- Serialize only the small metric batches, never quota reservations.
    DECLARE @lock int;
    EXEC @lock = sys.sp_getapplock @Resource='Blabbo.TurnMetrics', @LockMode='Exclusive',
        @LockOwner='Transaction', @LockTimeout=3000;
    IF @lock < 0 THROW 51000, 'Metric batch lock timed out', 1;

    SELECT j.* INTO #fresh
    FROM OPENJSON(@batch) WITH (
        RequestId uniqueidentifier, AccountId uniqueidentifier, RootId uniqueidentifier, AgentId uniqueidentifier,
        StartedUtc datetime2, DateUtc date, Revision varchar(32), Surface varchar(12), Traffic varchar(20),
        Outcome varchar(48), FirstBucket int, TotalBucket int, Accepted int, QuotaRejected int,
        Calls int, Retries int, InputTokens bigint, OutputTokens bigint
    ) j
    JOIN dbo.Agent a ON a.AccountId=j.AccountId AND a.Id=j.AgentId AND ISNULL(a.DraftOfId,a.Id)=j.RootId
    JOIN dbo.Agent root WITH (HOLDLOCK) ON root.AccountId=j.AccountId AND root.Id=j.RootId
    WHERE root.DeletedUtc IS NULL AND j.StartedUtc >= DATEADD(hour,-48,SYSUTCDATETIME())
        AND NOT EXISTS (SELECT 1 FROM dbo.TurnMetricReceipt r WHERE r.RequestId=j.RequestId);

    INSERT dbo.TurnMetricReceipt(RequestId,AccountId,RootId,StartedUtc)
        SELECT RequestId,AccountId,RootId,StartedUtc FROM #fresh;

    MERGE dbo.TurnMetricDaily AS d
    USING (
        SELECT AccountId,RootId,AgentId,DateUtc,Revision,Surface,Traffic,Outcome,FirstBucket,TotalBucket,
            MIN(StartedUtc) FirstSeenUtc,COUNT_BIG(*) Requests,SUM(Accepted) Accepted,SUM(QuotaRejected) QuotaRejected,
            SUM(Calls) Calls,SUM(Retries) Retries,SUM(InputTokens) InputTokens,SUM(OutputTokens) OutputTokens
        FROM #fresh GROUP BY AccountId,RootId,AgentId,DateUtc,Revision,Surface,Traffic,Outcome,FirstBucket,TotalBucket
    ) s ON d.AccountId=s.AccountId AND d.RootId=s.RootId AND d.AgentId=s.AgentId AND d.DateUtc=s.DateUtc
        AND d.Revision=s.Revision AND d.Surface=s.Surface AND d.Traffic=s.Traffic AND d.Outcome=s.Outcome
        AND d.FirstBucket=s.FirstBucket AND d.TotalBucket=s.TotalBucket
    WHEN MATCHED THEN UPDATE SET
        FirstSeenUtc=CASE WHEN s.FirstSeenUtc<d.FirstSeenUtc THEN s.FirstSeenUtc ELSE d.FirstSeenUtc END,
        Requests=d.Requests+s.Requests, Accepted=d.Accepted+s.Accepted, QuotaRejected=d.QuotaRejected+s.QuotaRejected,
        Calls=d.Calls+s.Calls, Retries=d.Retries+s.Retries, InputTokens=d.InputTokens+s.InputTokens,
        OutputTokens=d.OutputTokens+s.OutputTokens
    WHEN NOT MATCHED THEN INSERT (AccountId,RootId,AgentId,DateUtc,Revision,Surface,Traffic,Outcome,FirstBucket,
        TotalBucket,FirstSeenUtc,Requests,Accepted,QuotaRejected,Calls,Retries,InputTokens,OutputTokens)
        VALUES(s.AccountId,s.RootId,s.AgentId,s.DateUtc,s.Revision,s.Surface,s.Traffic,s.Outcome,s.FirstBucket,
        s.TotalBucket,s.FirstSeenUtc,s.Requests,s.Accepted,s.QuotaRejected,s.Calls,s.Retries,s.InputTokens,s.OutputTokens);
    COMMIT;
END
GO
-- Include days where every sample was lost or collection was disabled.
CREATE VIEW dbo.TurnMetricCoverage AS
WITH measured AS (
    SELECT AccountId,RootId,AgentId,DateUtc,MIN(FirstSeenUtc) FirstSeenUtc,
        SUM(Accepted) Accepted,SUM(QuotaRejected) QuotaRejected,SUM(InputTokens) InputTokens,SUM(OutputTokens) OutputTokens
    FROM dbo.TurnMetricDaily GROUP BY AccountId,RootId,AgentId,DateUtc
)
SELECT a.AccountId,ISNULL(a.DraftOfId,a.Id) RootId,a.Id AgentId,COALESCE(u.DateUtc,m.DateUtc) DateUtc,
    m.FirstSeenUtc,ISNULL(u.Turns,0)-ISNULL(m.Accepted,0) TurnGap,
    ISNULL(u.RejectedRequests,0)-ISNULL(m.QuotaRejected,0) RejectionGap,
    ISNULL(u.InputTokens,0)-ISNULL(m.InputTokens,0) InputGap,
    ISNULL(u.OutputTokens,0)-ISNULL(m.OutputTokens,0) OutputGap
FROM dbo.UsageDaily u FULL JOIN measured m ON m.AccountId=u.AccountId AND m.AgentId=u.AgentId AND m.DateUtc=u.DateUtc
JOIN dbo.Agent a ON a.Id=COALESCE(u.AgentId,m.AgentId) AND a.AccountId=COALESCE(u.AccountId,m.AccountId)
JOIN dbo.Agent parent ON parent.Id=ISNULL(a.DraftOfId,a.Id) AND parent.AccountId=a.AccountId
WHERE parent.DeletedUtc IS NULL;
