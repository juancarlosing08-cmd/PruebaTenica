IF DB_ID('TransactionalCore') IS NULL
BEGIN
    CREATE DATABASE TransactionalCore;
END
GO

USE TransactionalCore;
GO

IF OBJECT_ID('dbo.BusinessTransactions', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BusinessTransactions
    (
        Id          BIGINT IDENTITY(1,1) PRIMARY KEY,
        AccountId   NVARCHAR(64)    NOT NULL,
        Amount      DECIMAL(18,2)   NOT NULL,
        Type        NVARCHAR(32)    NOT NULL,
        CreatedAtUtc DATETIMEOFFSET NOT NULL
    );
END
GO

IF OBJECT_ID('dbo.AuditLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AuditLog
    (
        Id            BIGINT IDENTITY(1,1) PRIMARY KEY,
        EventId       UNIQUEIDENTIFIER NOT NULL,
        EntityType    NVARCHAR(64)     NOT NULL,
        EntityId      NVARCHAR(64)     NOT NULL,
        Action        NVARCHAR(64)     NOT NULL,
        Detail        NVARCHAR(MAX)    NULL,
        OccurredAtUtc DATETIMEOFFSET   NOT NULL
    );
    CREATE INDEX IX_AuditLog_OccurredAtUtc ON dbo.AuditLog (OccurredAtUtc);
END
GO

IF OBJECT_ID('dbo.Outbox', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Outbox
    (
        Id                BIGINT IDENTITY(1,1) PRIMARY KEY,
        EventId           UNIQUEIDENTIFIER NOT NULL,
        EventType         NVARCHAR(128)    NOT NULL,
        Payload           NVARCHAR(MAX)    NOT NULL,
        OccurredAtUtc     DATETIMEOFFSET   NOT NULL,
        Status            INT              NOT NULL DEFAULT 0, -- 0=Pending, 1=Processing, 2=Processed
        LeaseExpiresAtUtc DATETIMEOFFSET   NULL,
        Attempts          INT              NOT NULL DEFAULT 0
    );
    CREATE UNIQUE INDEX UX_Outbox_EventId ON dbo.Outbox (EventId);
    CREATE INDEX IX_Outbox_Status_Lease ON dbo.Outbox (Status, LeaseExpiresAtUtc);
END
GO
