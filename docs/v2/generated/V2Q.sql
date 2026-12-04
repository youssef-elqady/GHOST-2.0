-- V2Q: one shift records one day of attendance per person (owner, 4 Dec 2026).
-- A shift open from the evening used to answer the evening's day at 05:50 and a second day at 06:10, and paid two days
-- for one night's work. The answer now belongs to the shift it was recorded in, and a shift cannot record a second day
-- for the same person. Nothing is deleted and no money is rewritten: existing rows keep their day and their status.
-- Run this once on the venue database. It only adds one nullable column, a foreign key and a filtered unique index.

IF COL_LENGTH(N'dbo.WorkerAttendance', N'ShiftId') IS NULL
BEGIN
    ALTER TABLE [dbo].[WorkerAttendance] ADD [ShiftId] UNIQUEIDENTIFIER NULL;

    -- Backfill: the shift that was open at the moment the answer was recorded. Where a shift had already recorded more
    -- than one day for the same person, only the earliest of them is bound; the rest are left unbound on purpose, so the
    -- unique index can be created and the history stays exactly as it was.
    ;WITH matched AS (
        SELECT a.[Id] AS AttendanceId, s.[ShiftId],
               ROW_NUMBER() OVER (PARTITION BY a.[WorkerId], s.[ShiftId] ORDER BY a.[CreatedAt], a.[Id]) AS rn
        FROM [dbo].[WorkerAttendance] a
        OUTER APPLY (
            SELECT TOP (1) sh.[Id] AS ShiftId
            FROM [dbo].[Shifts] sh
            WHERE sh.[OpenedAt] <= a.[CreatedAt]
              AND (sh.[ClosedAt] IS NULL OR a.[CreatedAt] <= sh.[ClosedAt])
            ORDER BY sh.[OpenedAt] DESC
        ) s
        WHERE s.[ShiftId] IS NOT NULL
    )
    UPDATE a
    SET a.[ShiftId] = m.[ShiftId]
    FROM [dbo].[WorkerAttendance] a
    JOIN matched m ON m.[AttendanceId] = a.[Id]
    WHERE m.rn = 1;

    ALTER TABLE [dbo].[WorkerAttendance]
        ADD CONSTRAINT [FK_WorkerAttendance_Shifts_ShiftId]
        FOREIGN KEY ([ShiftId]) REFERENCES [dbo].[Shifts] ([Id]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'UX_WorkerAttendance_Worker_Shift' AND [object_id] = OBJECT_ID(N'dbo.WorkerAttendance'))
    CREATE UNIQUE INDEX [UX_WorkerAttendance_Worker_Shift]
        ON [dbo].[WorkerAttendance] ([WorkerId], [ShiftId])
        WHERE [ShiftId] IS NOT NULL;
GO

-- What to look at afterwards: rows left unbound, because that shift had already recorded more than one day for the same
-- person before this change. Nothing is changed on them; they are the nights that were paid twice.
SELECT [WorkerId], [Day], [Status], [CreatedAt]
FROM [dbo].[WorkerAttendance]
WHERE [ShiftId] IS NULL
ORDER BY [CreatedAt];
