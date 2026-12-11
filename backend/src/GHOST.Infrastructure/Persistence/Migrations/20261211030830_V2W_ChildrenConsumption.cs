using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2W_ChildrenConsumption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "StaffUserId",
                table: "StaffConsumptions",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "ManualDebtId",
                table: "StaffConsumptions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StaffConsumptions_ManualDebtId",
                table: "StaffConsumptions",
                column: "ManualDebtId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StaffConsumptions_Person",
                table: "StaffConsumptions",
                sql: "([StaffUserId] IS NOT NULL AND [ManualDebtId] IS NULL) OR ([StaffUserId] IS NULL AND [ManualDebtId] IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_StaffConsumptions_ManualDebts_ManualDebtId",
                table: "StaffConsumptions",
                column: "ManualDebtId",
                principalTable: "ManualDebts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StaffConsumptions_ManualDebts_ManualDebtId",
                table: "StaffConsumptions");

            migrationBuilder.DropIndex(
                name: "IX_StaffConsumptions_ManualDebtId",
                table: "StaffConsumptions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StaffConsumptions_Person",
                table: "StaffConsumptions");

            migrationBuilder.DropColumn(
                name: "ManualDebtId",
                table: "StaffConsumptions");

            migrationBuilder.AlterColumn<Guid>(
                name: "StaffUserId",
                table: "StaffConsumptions",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
