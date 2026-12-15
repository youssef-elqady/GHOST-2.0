using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2X_StockPurchaseReversalPurpose : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A rejected treasury-paid stock receipt returns the money to the safe under its own purpose, so the fixed
            // list the owner set (11 Dec 2026) gains a fourth name: 4 = StockPurchaseReversal (owner, 13 Dec 2026).
            migrationBuilder.DropCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns",
                sql: "[Purpose] IN (1, 2, 3, 4)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Back to the three names of the payroll batch. This fails, by design, while a StockPurchaseReversal row
            // exists: undoing the schema is not a way to erase a movement the venue really made.
            migrationBuilder.DropCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TreasuryCashIns_Purpose",
                table: "TreasuryCashIns",
                sql: "[Purpose] IN (1, 2, 3)");
        }
    }
}
