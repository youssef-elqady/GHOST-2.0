using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2J_SupplierPaymentsTreasurySource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierPayments_Source",
                table: "SupplierPayments");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierPayments_Source",
                table: "SupplierPayments",
                sql: "[Source] IN (1, 2, 3)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierPayments_Source",
                table: "SupplierPayments");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierPayments_Source",
                table: "SupplierPayments",
                sql: "[Source] IN (1, 2)");
        }
    }
}
