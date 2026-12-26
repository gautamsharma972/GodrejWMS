using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPerWarehouseLayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MapAnnexBelowArea",
                table: "Warehouses",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "MapGangwayAfterColumn",
                table: "Warehouses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MapGangwayCells",
                table: "Warehouses",
                type: "int",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "MapGangwayAfter",
                table: "Racks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HoldsRackCodes",
                table: "FloorLayoutBlocks",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "Section",
                table: "FloorLayoutBlocks",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "StartColumn",
                table: "FloorLayoutBlocks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Vertical",
                table: "FloorLayoutBlocks",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "WarehouseEquipment",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    WarehouseId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Model = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "varchar(450)", maxLength: 450, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    UpdatedByUserId = table.Column<string>(type: "varchar(450)", maxLength: 450, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseEquipment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarehouseEquipment_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseEquipment_WarehouseId_SortOrder",
                table: "WarehouseEquipment",
                columns: new[] { "WarehouseId", "SortOrder" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WarehouseEquipment");

            migrationBuilder.DropColumn(
                name: "MapAnnexBelowArea",
                table: "Warehouses");

            migrationBuilder.DropColumn(
                name: "MapGangwayAfterColumn",
                table: "Warehouses");

            migrationBuilder.DropColumn(
                name: "MapGangwayCells",
                table: "Warehouses");

            migrationBuilder.DropColumn(
                name: "MapGangwayAfter",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "HoldsRackCodes",
                table: "FloorLayoutBlocks");

            migrationBuilder.DropColumn(
                name: "Section",
                table: "FloorLayoutBlocks");

            migrationBuilder.DropColumn(
                name: "StartColumn",
                table: "FloorLayoutBlocks");

            migrationBuilder.DropColumn(
                name: "Vertical",
                table: "FloorLayoutBlocks");
        }
    }
}
