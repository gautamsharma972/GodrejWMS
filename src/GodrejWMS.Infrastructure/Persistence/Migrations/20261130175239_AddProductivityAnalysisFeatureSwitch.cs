using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductivityAnalysisFeatureSwitch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ProductivityAnalysisEnabled",
                table: "OrganizationSettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // Superadmin is the one role that can use the feature once a Platform Admin switches it on, so
            // make sure its grant exists. Idempotent; other roles' existing grants are left as they are.
            migrationBuilder.Sql(
                "INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted) " +
                "SELECT 'Superadmin', 'Reports.Productivity', 1 " +
                "WHERE EXISTS (SELECT 1 FROM AspNetRoles WHERE Name = 'Superadmin') " +
                "ON DUPLICATE KEY UPDATE IsGranted = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProductivityAnalysisEnabled",
                table: "OrganizationSettings");
        }
    }
}
