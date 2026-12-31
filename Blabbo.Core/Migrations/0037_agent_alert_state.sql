IF OBJECT_ID(N'dbo.AgentAlertState', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AgentAlertState (
        AgentId uniqueidentifier NOT NULL REFERENCES dbo.Agent(Id) ON DELETE CASCADE,
        Resource nvarchar(48) NOT NULL,
        Revision uniqueidentifier NOT NULL,
        LastUtc datetime2 NOT NULL,
        Level int NOT NULL,
        Events nvarchar(max) NOT NULL,
        CONSTRAINT PK_AgentAlertState PRIMARY KEY (AgentId, Resource)
    );
    CREATE INDEX IX_AgentAlertState_Active ON dbo.AgentAlertState(Resource, Level, LastUtc);
END;
