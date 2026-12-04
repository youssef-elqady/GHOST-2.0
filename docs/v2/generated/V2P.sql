-- V2P: a worker paid a fixed rate for a working day, and the day-by-day attendance the screen asks for.
-- Run this once on the venue database. It only adds two tables; nothing existing is changed.

IF OBJECT_ID(N'[dbo].[WorkerDayRates]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[WorkerDayRates] (
        [Id]            UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_WorkerDayRates] PRIMARY KEY,
        [WorkerId]      UNIQUEIDENTIFIER NOT NULL,
        [DailyRate]     DECIMAL(18,2)    NOT NULL,
        [EffectiveFrom] DATE             NOT NULL,
        [CreatedById]   UNIQUEIDENTIFIER NOT NULL,
        [CreatedAt]     DATETIMEOFFSET   NOT NULL,
        [UpdatedAt]     DATETIMEOFFSET   NULL,
        CONSTRAINT [CK_WorkerDayRates_Rate] CHECK ([DailyRate] > 0),
        CONSTRAINT [FK_WorkerDayRates_Workers_WorkerId] FOREIGN KEY ([WorkerId]) REFERENCES [dbo].[Workers] ([Id]),
        CONSTRAINT [FK_WorkerDayRates_Users_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [dbo].[Users] ([Id])
    );
    CREATE UNIQUE INDEX [UX_WorkerDayRates_Worker_From] ON [dbo].[WorkerDayRates] ([WorkerId], [EffectiveFrom]);
    CREATE INDEX [IX_WorkerDayRates_CreatedById] ON [dbo].[WorkerDayRates] ([CreatedById]);
END;

IF OBJECT_ID(N'[dbo].[WorkerAttendance]', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[WorkerAttendance] (
        [Id]           UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_WorkerAttendance] PRIMARY KEY,
        [WorkerId]     UNIQUEIDENTIFIER NOT NULL,
        [Day]          DATE             NOT NULL,
        [Status]       INT              NOT NULL,
        [RecordedById] UNIQUEIDENTIFIER NOT NULL,
        [CreatedAt]    DATETIMEOFFSET   NOT NULL,
        [UpdatedAt]    DATETIMEOFFSET   NULL,
        CONSTRAINT [CK_WorkerAttendance_Status] CHECK ([Status] IN (1, 2)),
        CONSTRAINT [FK_WorkerAttendance_Workers_WorkerId] FOREIGN KEY ([WorkerId]) REFERENCES [dbo].[Workers] ([Id]),
        CONSTRAINT [FK_WorkerAttendance_Users_RecordedById] FOREIGN KEY ([RecordedById]) REFERENCES [dbo].[Users] ([Id])
    );
    CREATE UNIQUE INDEX [UX_WorkerAttendance_Worker_Day] ON [dbo].[WorkerAttendance] ([WorkerId], [Day]);
    CREATE INDEX [IX_WorkerAttendance_Day] ON [dbo].[WorkerAttendance] ([Day]);
    CREATE INDEX [IX_WorkerAttendance_RecordedById] ON [dbo].[WorkerAttendance] ([RecordedById]);
END;
