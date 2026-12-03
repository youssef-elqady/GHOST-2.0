using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2I_ExpenseCoveredMonthsTreasurySource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ExpenseEntries_Source",
                table: "ExpenseEntries");

            migrationBuilder.AddColumn<int>(
                name: "CoveredMonths",
                table: "ExpenseEntries",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExpenseEntries_CoveredMonths",
                table: "ExpenseEntries",
                sql: "[CoveredMonths] BETWEEN 1 AND 36");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExpenseEntries_Source",
                table: "ExpenseEntries",
                sql: "[Source] IN (1, 2, 3)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ExpenseEntries_CoveredMonths",
                table: "ExpenseEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ExpenseEntries_Source",
                table: "ExpenseEntries");

            migrationBuilder.DropColumn(
                name: "CoveredMonths",
                table: "ExpenseEntries");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExpenseEntries_Source",
                table: "ExpenseEntries",
                sql: "[Source] IN (1, 2)");
        }
    }
}
