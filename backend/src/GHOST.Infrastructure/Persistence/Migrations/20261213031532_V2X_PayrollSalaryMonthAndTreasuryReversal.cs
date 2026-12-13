using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2X_PayrollSalaryMonthAndTreasuryReversal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns");

            migrationBuilder.AddColumn<DateOnly>(
                name: "SalaryMonth",
                table: "ExpenseEntries",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StaffSalaryMonths",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StaffUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    ApprovedAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffSalaryMonths", x => x.Id);
                    table.CheckConstraint("CK_StaffSalaryMonths_Amount", "[ApprovedAmount] >= 0");
                    table.CheckConstraint("CK_StaffSalaryMonths_Month", "DAY([Month]) = 1");
                    table.ForeignKey(
                        name: "FK_StaffSalaryMonths_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StaffSalaryMonths_Users_StaffUserId",
                        column: x => x.StaffUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns",
                sql: "[Purpose] IN (1, 2, 3)");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_StaffUserId_SalaryMonth",
                table: "ExpenseEntries",
                columns: new[] { "StaffUserId", "SalaryMonth" },
                filter: "[SalaryMonth] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StaffSalaryMonths_CreatedById",
                table: "StaffSalaryMonths",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "UX_StaffSalaryMonths_StaffUserId_Month",
                table: "StaffSalaryMonths",
                columns: new[] { "StaffUserId", "Month" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StaffSalaryMonths");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseEntries_StaffUserId_SalaryMonth",
                table: "ExpenseEntries");

            migrationBuilder.DropColumn(
                name: "SalaryMonth",
                table: "ExpenseEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns",
                sql: "[Purpose] IN (1, 2)");
        }
    }
}
