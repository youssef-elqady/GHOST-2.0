using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2S_RecipeDraftApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RecipeApprovedAtUtc",
                table: "Products",
                type: "datetimeoffset(7)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecipeApprovedById",
                table: "Products",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecipeStatus",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_RecipeStatus",
                table: "Products",
                sql: "[RecipeStatus] IN (0, 1, 2)");

            // Owner, 6 Dec 2026: the recipes that exist today load as DRAFTS - nothing deducts until each one is weighed,
            // tasted and approved in the venue. A product with at least one active recipe line is a draft; the rest stay None.
            migrationBuilder.Sql("UPDATE [Products] SET [RecipeStatus] = 1 WHERE [Id] IN (SELECT DISTINCT [ProductId] FROM [RecipeLines] WHERE [IsActive] = 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_RecipeStatus",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "RecipeApprovedAtUtc",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "RecipeApprovedById",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "RecipeStatus",
                table: "Products");
        }
    }
}
