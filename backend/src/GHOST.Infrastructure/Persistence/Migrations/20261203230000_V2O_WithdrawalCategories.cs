using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Owner's request of 3 Dec 22:32: the admin defines the labels money is taken out of the drawer under (كهربا،
    /// إيجار، أولادي...), so the monthly report can total what was taken under each label. A label is disabled, never
    /// deleted, because withdrawals already recorded under it must keep their name.
    /// </summary>
    public partial class V2O_WithdrawalCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WithdrawalCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WithdrawalCategories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WithdrawalCategories_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WithdrawalCategories_CreatedById",
                table: "WithdrawalCategories",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "UX_WithdrawalCategories_Name",
                table: "WithdrawalCategories",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WithdrawalCategories");
        }
    }
}
