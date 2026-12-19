using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFloorStorageRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MapOrder",
                table: "Racks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MapRow",
                table: "Racks",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRackLevel",
                table: "Materials",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StorageMode",
                table: "Materials",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AllowMixedMaterials",
                table: "LocationTypes",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AllowPkmMixing",
                table: "LocationTypes",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoPutaway",
                table: "LocationTypes",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "DefaultMaxPallets",
                table: "LocationTypes",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRackLevel",
                table: "AopDescriptions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StorageMode",
                table: "AopDescriptions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "AopDescriptionLocationPreferences",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "StoragePalletSizes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    AopDescriptionId = table.Column<int>(type: "int", nullable: true),
                    MaterialId = table.Column<int>(type: "int", nullable: true),
                    LocationTypeId = table.Column<int>(type: "int", nullable: false),
                    PalletCapacityBoxes = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "varchar(450)", maxLength: 450, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    UpdatedByUserId = table.Column<string>(type: "varchar(450)", maxLength: 450, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoragePalletSizes", x => x.Id);
                    table.CheckConstraint("CK_StoragePalletSizes_Owner", "(`AopDescriptionId` IS NULL AND `MaterialId` IS NOT NULL) OR (`AopDescriptionId` IS NOT NULL AND `MaterialId` IS NULL)");
                    table.ForeignKey(
                        name: "FK_StoragePalletSizes_AopDescriptions_AopDescriptionId",
                        column: x => x.AopDescriptionId,
                        principalTable: "AopDescriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StoragePalletSizes_LocationTypes_LocationTypeId",
                        column: x => x.LocationTypeId,
                        principalTable: "LocationTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoragePalletSizes_Materials_MaterialId",
                        column: x => x.MaterialId,
                        principalTable: "Materials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_StoragePalletSizes_AopDescriptionId_LocationTypeId",
                table: "StoragePalletSizes",
                columns: new[] { "AopDescriptionId", "LocationTypeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoragePalletSizes_LocationTypeId",
                table: "StoragePalletSizes",
                column: "LocationTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_StoragePalletSizes_MaterialId_LocationTypeId",
                table: "StoragePalletSizes",
                columns: new[] { "MaterialId", "LocationTypeId" },
                unique: true);

            // Behaviour switches for the location types that already exist, chosen so nothing changes on the day of deployment:
            // - PKM mixing moves from the warehouse to the type. Every type takes the warehouse value; with several warehouses the
            //   stricter one (off) wins. A database without warehouses keeps the historic default (on).
            // - Automatic put-away stays on for every type that already has physical locations (today all of them are candidates),
            //   and always for Rack.
            // - Floor becomes the mixed-material type (3 pallets), switched off until it is set up and switched on.
            migrationBuilder.Sql(@"
UPDATE LocationTypes lt
SET lt.AllowPkmMixing = COALESCE((SELECT MIN(w.AllowPkmMixing) FROM Warehouses w), 1),
    lt.AutoPutaway = CASE WHEN lt.Id = 1 OR EXISTS (
        SELECT 1 FROM PalletPositions p WHERE p.LocationType = lt.Id AND p.IsVirtual = 0 AND p.IsActive = 1) THEN 1 ELSE 0 END;");
            migrationBuilder.Sql(@"
UPDATE LocationTypes
SET AllowMixedMaterials = 1, AllowPkmMixing = 1, AutoPutaway = 0, DefaultMaxPallets = 3
WHERE Id = 3;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StoragePalletSizes");

            migrationBuilder.DropColumn(
                name: "MapOrder",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "MapRow",
                table: "Racks");

            migrationBuilder.DropColumn(
                name: "MaxRackLevel",
                table: "Materials");

            migrationBuilder.DropColumn(
                name: "StorageMode",
                table: "Materials");

            migrationBuilder.DropColumn(
                name: "AllowMixedMaterials",
                table: "LocationTypes");

            migrationBuilder.DropColumn(
                name: "AllowPkmMixing",
                table: "LocationTypes");

            migrationBuilder.DropColumn(
                name: "AutoPutaway",
                table: "LocationTypes");

            migrationBuilder.DropColumn(
                name: "DefaultMaxPallets",
                table: "LocationTypes");

            migrationBuilder.DropColumn(
                name: "MaxRackLevel",
                table: "AopDescriptions");

            migrationBuilder.DropColumn(
                name: "StorageMode",
                table: "AopDescriptions");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "AopDescriptionLocationPreferences");
        }
    }
}
