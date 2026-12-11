using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2Y_BackupTimings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BackupDurationMs",
                table: "BackupRecords",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VerifyDurationMs",
                table: "BackupRecords",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BackupDurationMs",
                table: "BackupRecords");

            migrationBuilder.DropColumn(
                name: "VerifyDurationMs",
                table: "BackupRecords");
        }
    }
}
