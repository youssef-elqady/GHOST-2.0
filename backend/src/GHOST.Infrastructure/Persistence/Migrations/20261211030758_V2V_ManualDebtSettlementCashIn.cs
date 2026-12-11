using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2V_ManualDebtSettlementCashIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "ManualDebtSettlements",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "CashInId",
                table: "ManualDebtSettlements",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ManualDebtSettlements_CashInId",
                table: "ManualDebtSettlements",
                column: "CashInId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ManualDebtSettlements_Source",
                table: "ManualDebtSettlements",
                sql: "([ShiftId] IS NOT NULL AND [CashInId] IS NULL) OR ([ShiftId] IS NULL AND [CashInId] IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_ManualDebtSettlements_TreasuryCashIns_CashInId",
                table: "ManualDebtSettlements",
                column: "CashInId",
                principalTable: "TreasuryCashIns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ManualDebtSettlements_TreasuryCashIns_CashInId",
                table: "ManualDebtSettlements");

            migrationBuilder.DropIndex(
                name: "IX_ManualDebtSettlements_CashInId",
                table: "ManualDebtSettlements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ManualDebtSettlements_Source",
                table: "ManualDebtSettlements");

            migrationBuilder.DropColumn(
                name: "CashInId",
                table: "ManualDebtSettlements");

            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "ManualDebtSettlements",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
