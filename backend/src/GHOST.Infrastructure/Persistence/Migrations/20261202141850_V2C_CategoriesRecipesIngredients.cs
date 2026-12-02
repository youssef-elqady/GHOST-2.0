using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2C_CategoriesRecipesIngredients : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockMovements_BalanceAfter",
                table: "StockMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_StockQuantity",
                table: "Products");

            migrationBuilder.AddColumn<bool>(
                name: "IsIngredient",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ProductCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IconKey = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsHidden = table.Column<bool>(type: "bit", nullable: false),
                    BuiltInKey = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductCategories", x => x.Id);
                    table.CheckConstraint("CK_ProductCategories_Name", "LEN(LTRIM(RTRIM([Name]))) > 0");
                });

            migrationBuilder.CreateTable(
                name: "RecipeLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IngredientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeLines", x => x.Id);
                    table.CheckConstraint("CK_RecipeLines_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_RecipeLines_Products_IngredientId",
                        column: x => x.IngredientId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecipeLines_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "ProductCategories",
                columns: new[] { "Id", "BuiltInKey", "CreatedAt", "IconKey", "IsHidden", "Name", "NormalizedName", "SortOrder", "UpdatedAt" },
                values: new object[,]
                {
                    { new Guid("1230db8d-3435-516d-84dc-1a29c43ebf36"), "extras", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "plus", false, "إضافات", "اضافات", 10, null },
                    { new Guid("2352130f-62a5-57a2-bd47-bc20c3d992a2"), "shake", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "ice-cream", false, "ميلك شيك", "ميلك شيك", 4, null },
                    { new Guid("60c7c767-1999-5db7-b9d9-67116d369387"), "sweets", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "cake", false, "حلويات", "حلويات", 8, null },
                    { new Guid("69e7dea3-fc5f-55a4-bbe0-0cfdfa279276"), "ready", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "cup-soda", false, "مشروبات جاهزة", "مشروبات جاهزه", 7, null },
                    { new Guid("6e7cb8ec-7a95-5810-8806-cc9d8e278a1e"), "cold", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "snowflake", false, "مشروبات باردة", "مشروبات بارده", 5, null },
                    { new Guid("779d9397-945a-5e0b-9650-8a2128bb3d57"), "smoothie", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "blend", false, "سموزي", "سموزي", 2, null },
                    { new Guid("97a6c651-2c91-5a0f-90ef-5d81f45f2ecd"), "hot", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "coffee", false, "مشروبات ساخنة", "مشروبات ساخنه", 6, null },
                    { new Guid("9af60638-3be9-55ca-9522-1b19f93c70b7"), "snacks", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "cookie", false, "سناكس", "سناكس", 9, null },
                    { new Guid("9d154c2a-9f78-5a9f-b1a6-4355ee832857"), "mojito", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "martini", false, "موهيتو", "موهيتو", 3, null },
                    { new Guid("c4d298bf-a1ca-5188-83db-2f1466ffac39"), "fresh", new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "citrus", false, "فريش", "فريش", 1, null }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockMovements_BalanceAfter",
                table: "StockMovements",
                sql: "[BalanceAfter] >= 0 OR [Type] = 6");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_StockQuantity",
                table: "Products",
                sql: "[StockQuantity] >= 0 OR [IsIngredient] = 1");

            migrationBuilder.CreateIndex(
                name: "UX_ProductCategories_BuiltInKey",
                table: "ProductCategories",
                column: "BuiltInKey",
                unique: true,
                filter: "[BuiltInKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ProductCategories_NormalizedName",
                table: "ProductCategories",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecipeLines_IngredientId",
                table: "RecipeLines",
                column: "IngredientId");

            migrationBuilder.CreateIndex(
                name: "UX_RecipeLines_Product_Ingredient",
                table: "RecipeLines",
                columns: new[] { "ProductId", "IngredientId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductCategories");

            migrationBuilder.DropTable(
                name: "RecipeLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockMovements_BalanceAfter",
                table: "StockMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_StockQuantity",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "IsIngredient",
                table: "Products");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockMovements_BalanceAfter",
                table: "StockMovements",
                sql: "[BalanceAfter] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_StockQuantity",
                table: "Products",
                sql: "[StockQuantity] >= 0");
        }
    }
}
