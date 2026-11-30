using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductivitySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductivitySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    ShiftStartMinutes = table.Column<int>(type: "int", nullable: false),
                    ShiftEndMinutes = table.Column<int>(type: "int", nullable: false),
                    WeeklyOffMask = table.Column<int>(type: "int", nullable: false),
                    TimeZoneId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    InwardTargetMinutes = table.Column<int>(type: "int", nullable: false),
                    OutwardTargetMinutes = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                    UpdatedByUserName = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductivitySettings", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ActivityLogs_EntityName_Action_OccurredAt",
                table: "ActivityLogs",
                columns: new[] { "EntityName", "Action", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductivitySettings");

            migrationBuilder.DropIndex(
                name: "IX_ActivityLogs_EntityName_Action_OccurredAt",
                table: "ActivityLogs");
        }
    }
}
