using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCycleCountTransitSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "BookQuantityBoxes",
                table: "CycleCountCards",
                type: "decimal(14,3)",
                precision: 14,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "GitInBoxes",
                table: "CycleCountCards",
                type: "decimal(14,3)",
                precision: 14,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "GitOutBoxes",
                table: "CycleCountCards",
                type: "decimal(14,3)",
                precision: 14,
                scale: 3,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BookQuantityBoxes",
                table: "CycleCountCards");

            migrationBuilder.DropColumn(
                name: "GitInBoxes",
                table: "CycleCountCards");

            migrationBuilder.DropColumn(
                name: "GitOutBoxes",
                table: "CycleCountCards");
        }
    }
}
