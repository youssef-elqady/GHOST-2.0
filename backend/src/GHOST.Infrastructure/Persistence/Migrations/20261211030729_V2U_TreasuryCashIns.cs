using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2U_TreasuryCashIns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "TreasuryDrawParts",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "CashInId",
                table: "TreasuryDrawParts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "Refunds",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "CashInId",
                table: "Refunds",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TreasuryCashIns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Purpose = table.Column<int>(type: "int", nullable: false),
                    SourceType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EnteredById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TreasuryCashIns", x => x.Id);
                    table.CheckConstraint("CK_TreasuryCashIns_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_TreasuryCashIns_Purpose", "[Purpose] IN (1, 2)");
                    table.CheckConstraint("CK_TreasuryCashIns_Source", "([SourceType] IS NULL AND [SourceId] IS NULL) OR ([SourceType] IS NOT NULL AND [SourceId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_TreasuryCashIns_Users_EnteredById",
                        column: x => x.EnteredById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryDrawParts_CashInId",
                table: "TreasuryDrawParts",
                column: "CashInId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TreasuryDrawParts_Source",
                table: "TreasuryDrawParts",
                sql: "([ShiftId] IS NOT NULL AND [CashInId] IS NULL) OR ([ShiftId] IS NULL AND [CashInId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Refunds_CashInId",
                table: "Refunds",
                column: "CashInId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Refunds_Source",
                table: "Refunds",
                sql: "[ShiftId] IS NOT NULL OR [CashInId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryCashIns_CreatedAt",
                table: "TreasuryCashIns",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryCashIns_EnteredById",
                table: "TreasuryCashIns",
                column: "EnteredById");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryCashIns_Source",
                table: "TreasuryCashIns",
                columns: new[] { "SourceType", "SourceId" });

            migrationBuilder.CreateIndex(
                name: "UX_TreasuryCashIns_IdempotencyKey",
                table: "TreasuryCashIns",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Refunds_TreasuryCashIns_CashInId",
                table: "Refunds",
                column: "CashInId",
                principalTable: "TreasuryCashIns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TreasuryDrawParts_TreasuryCashIns_CashInId",
                table: "TreasuryDrawParts",
                column: "CashInId",
                principalTable: "TreasuryCashIns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Refunds_TreasuryCashIns_CashInId",
                table: "Refunds");

            migrationBuilder.DropForeignKey(
                name: "FK_TreasuryDrawParts_TreasuryCashIns_CashInId",
                table: "TreasuryDrawParts");

            migrationBuilder.DropTable(
                name: "TreasuryCashIns");

            migrationBuilder.DropIndex(
                name: "IX_TreasuryDrawParts_CashInId",
                table: "TreasuryDrawParts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TreasuryDrawParts_Source",
                table: "TreasuryDrawParts");

            migrationBuilder.DropIndex(
                name: "IX_Refunds_CashInId",
                table: "Refunds");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Refunds_Source",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "CashInId",
                table: "TreasuryDrawParts");

            migrationBuilder.DropColumn(
                name: "CashInId",
                table: "Refunds");

            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "TreasuryDrawParts",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "ShiftId",
                table: "Refunds",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
