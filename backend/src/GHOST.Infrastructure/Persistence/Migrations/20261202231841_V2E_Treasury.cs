using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2E_Treasury : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TreasuryDraws",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    CollectedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TreasuryDraws", x => x.Id);
                    table.CheckConstraint("CK_TreasuryDraws_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_TreasuryDraws_Users_CollectedById",
                        column: x => x.CollectedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TreasuryDrawParts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DrawId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ShiftWasOpen = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TreasuryDrawParts", x => x.Id);
                    table.CheckConstraint("CK_TreasuryDrawParts_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_TreasuryDrawParts_Shifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "Shifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TreasuryDrawParts_TreasuryDraws_DrawId",
                        column: x => x.DrawId,
                        principalTable: "TreasuryDraws",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryDrawParts_DrawId",
                table: "TreasuryDrawParts",
                column: "DrawId");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryDrawParts_ShiftId",
                table: "TreasuryDrawParts",
                column: "ShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryDraws_CollectedById",
                table: "TreasuryDraws",
                column: "CollectedById");

            migrationBuilder.CreateIndex(
                name: "UX_TreasuryDraws_IdempotencyKey",
                table: "TreasuryDraws",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TreasuryDrawParts");

            migrationBuilder.DropTable(
                name: "TreasuryDraws");
        }
    }
}
