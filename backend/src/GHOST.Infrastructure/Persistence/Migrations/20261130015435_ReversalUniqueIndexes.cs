using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReversalUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_ReversalOfId",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_StaffConsumptions_ReversalOfId",
                table: "StaffConsumptions");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseEntries_ReversalOfId",
                table: "ExpenseEntries");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_ReversalOfId",
                table: "SupplierPayments",
                column: "ReversalOfId",
                unique: true,
                filter: "[ReversalOfId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StaffConsumptions_ReversalOfId",
                table: "StaffConsumptions",
                column: "ReversalOfId",
                unique: true,
                filter: "[ReversalOfId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ReversalOfId",
                table: "ExpenseEntries",
                column: "ReversalOfId",
                unique: true,
                filter: "[ReversalOfId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_ReversalOfId",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_StaffConsumptions_ReversalOfId",
                table: "StaffConsumptions");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseEntries_ReversalOfId",
                table: "ExpenseEntries");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_ReversalOfId",
                table: "SupplierPayments",
                column: "ReversalOfId");

            migrationBuilder.CreateIndex(
                name: "IX_StaffConsumptions_ReversalOfId",
                table: "StaffConsumptions",
                column: "ReversalOfId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseEntries_ReversalOfId",
                table: "ExpenseEntries",
                column: "ReversalOfId");
        }
    }
}
