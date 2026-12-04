using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2Q_AttendanceShift : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ShiftId",
                table: "WorkerAttendance",
                type: "uniqueidentifier",
                nullable: true);

            // Backfill: the shift that was open at the moment the answer was recorded. Where a shift had already recorded
            // more than one day for the same person, only the earliest of them is bound and the rest are left unbound on
            // purpose, so the filtered unique index can be created and the history stays exactly as it was.
            migrationBuilder.Sql(
                """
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
                    WHERE s.[ShiftId] IS NOT NULL AND a.[ShiftId] IS NULL
                )
                UPDATE a
                SET a.[ShiftId] = m.[ShiftId]
                FROM [dbo].[WorkerAttendance] a
                JOIN matched m ON m.[AttendanceId] = a.[Id]
                WHERE m.rn = 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_WorkerAttendance_ShiftId",
                table: "WorkerAttendance",
                column: "ShiftId");

            migrationBuilder.CreateIndex(
                name: "UX_WorkerAttendance_Worker_Shift",
                table: "WorkerAttendance",
                columns: new[] { "WorkerId", "ShiftId" },
                unique: true,
                filter: "[ShiftId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_WorkerAttendance_Shifts_ShiftId",
                table: "WorkerAttendance",
                column: "ShiftId",
                principalTable: "Shifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WorkerAttendance_Shifts_ShiftId",
                table: "WorkerAttendance");

            migrationBuilder.DropIndex(
                name: "IX_WorkerAttendance_ShiftId",
                table: "WorkerAttendance");

            migrationBuilder.DropIndex(
                name: "UX_WorkerAttendance_Worker_Shift",
                table: "WorkerAttendance");

            migrationBuilder.DropColumn(
                name: "ShiftId",
                table: "WorkerAttendance");
        }
    }
}
