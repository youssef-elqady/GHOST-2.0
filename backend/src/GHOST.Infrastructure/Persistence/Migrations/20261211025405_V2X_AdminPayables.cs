using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2X_AdminPayables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AdminPayables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    SettledAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ExpenseEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IncurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminPayables", x => x.Id);
                    table.CheckConstraint("CK_AdminPayables_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_AdminPayables_Settled", "[SettledAmount] >= 0 AND [SettledAmount] <= [Amount]");
                    table.ForeignKey(
                        name: "FK_AdminPayables_ExpenseEntries_ExpenseEntryId",
                        column: x => x.ExpenseEntryId,
                        principalTable: "ExpenseEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdminPayables_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AdminPayableSettlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayableId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CashTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DrawId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PaidAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminPayableSettlements", x => x.Id);
                    table.CheckConstraint("CK_AdminPayableSettlements_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_AdminPayableSettlements_Cash", "([CashTransactionId] IS NOT NULL AND [DrawId] IS NULL) OR ([CashTransactionId] IS NULL AND [DrawId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_AdminPayableSettlements_AdminPayables_PayableId",
                        column: x => x.PayableId,
                        principalTable: "AdminPayables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdminPayableSettlements_CashTransactions_CashTransactionId",
                        column: x => x.CashTransactionId,
                        principalTable: "CashTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdminPayableSettlements_TreasuryDraws_DrawId",
                        column: x => x.DrawId,
                        principalTable: "TreasuryDraws",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdminPayables_CreatedById",
                table: "AdminPayables",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_AdminPayables_IncurredAt",
                table: "AdminPayables",
                column: "IncurredAt");

            migrationBuilder.CreateIndex(
                name: "UX_AdminPayables_ExpenseEntryId",
                table: "AdminPayables",
                column: "ExpenseEntryId",
                unique: true,
                filter: "[ExpenseEntryId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_AdminPayables_IdempotencyKey",
                table: "AdminPayables",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AdminPayableSettlements_CashTransactionId",
                table: "AdminPayableSettlements",
                column: "CashTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_AdminPayableSettlements_DrawId",
                table: "AdminPayableSettlements",
                column: "DrawId");

            migrationBuilder.CreateIndex(
                name: "IX_AdminPayableSettlements_PayableId",
                table: "AdminPayableSettlements",
                column: "PayableId");

            migrationBuilder.CreateIndex(
                name: "UX_AdminPayableSettlements_IdempotencyKey",
                table: "AdminPayableSettlements",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdminPayableSettlements");

            migrationBuilder.DropTable(
                name: "AdminPayables");
        }
    }
}
