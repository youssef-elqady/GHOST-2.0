using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Owner's request of 4 Dec 2026: a worker can be paid a fixed rate for a working day (Mahmoud Sabry, 70 EGP), and
    /// every day a shift is open the screen asks whether he came. Present counts that day at the rate in force that day;
    /// absent is recorded and adds nothing. Two tables: WorkerDayRates keeps the rate history (a new rate starts on a date
    /// and never rewrites an earned day), WorkerAttendance keeps one row per worker per day.
    /// </summary>
    public partial class V2P_WorkerAttendance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WorkerDayRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DailyRate = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerDayRates", x => x.Id);
                    table.CheckConstraint("CK_WorkerDayRates_Rate", "[DailyRate] > 0");
                    table.ForeignKey(
                        name: "FK_WorkerDayRates_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkerDayRates_Workers_WorkerId",
                        column: x => x.WorkerId,
                        principalTable: "Workers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkerAttendance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RecordedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerAttendance", x => x.Id);
                    table.CheckConstraint("CK_WorkerAttendance_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_WorkerAttendance_Users_RecordedById",
                        column: x => x.RecordedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkerAttendance_Workers_WorkerId",
                        column: x => x.WorkerId,
                        principalTable: "Workers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkerDayRates_CreatedById",
                table: "WorkerDayRates",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "UX_WorkerDayRates_Worker_From",
                table: "WorkerDayRates",
                columns: new[] { "WorkerId", "EffectiveFrom" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkerAttendance_Day",
                table: "WorkerAttendance",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_WorkerAttendance_RecordedById",
                table: "WorkerAttendance",
                column: "RecordedById");

            migrationBuilder.CreateIndex(
                name: "UX_WorkerAttendance_Worker_Day",
                table: "WorkerAttendance",
                columns: new[] { "WorkerId", "Day" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "WorkerAttendance");
            migrationBuilder.DropTable(name: "WorkerDayRates");
        }
    }
}
