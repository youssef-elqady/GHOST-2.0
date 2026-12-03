using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Owner's ruling of 3 Dec 22:46: every ingredient is measured in its own base unit (grams, millilitres or pieces) and
    /// may carry a pack (a carton of one litre, a pack of 250 g, a jar of 500 g). The stock, the cost and the recipe
    /// quantities of that ingredient are all in that one base unit.
    /// </summary>
    public partial class V2N_IngredientUnitKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "UnitKind",
                table: "Products",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UnitKind",
                table: "Products");
        }
    }
}
