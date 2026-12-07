using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GHOST.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2T_WorkerDayRateEnd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "EndsOn",
                table: "WorkerDayRates",
                type: "date",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkerDayRates_End",
                table: "WorkerDayRates",
                sql: "[EndsOn] IS NULL OR [EndsOn] >= [EffectiveFrom]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkerDayRates_End",
                table: "WorkerDayRates");

            migrationBuilder.DropColumn(
                name: "EndsOn",
                table: "WorkerDayRates");
        }
    }
}
