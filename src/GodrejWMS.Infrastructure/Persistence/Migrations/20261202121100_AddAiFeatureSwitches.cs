using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiFeatureSwitches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AiChatEnabled",
                table: "OrganizationSettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AiImportsEnabled",
                table: "OrganizationSettings",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // Once a Platform Admin switches AI Chat on, every existing role can use it unless the Superadmin later
            // removes it. INSERT IGNORE: an existing row (an earlier explicit choice) is left as it is.
            migrationBuilder.Sql(
                "INSERT IGNORE INTO RolePermissions (RoleName, PermissionKey, IsGranted) " +
                "SELECT r.Name, 'Ai.Chat', 1 FROM AspNetRoles r;");

            // AI Imports starts with the roles that can already create inward, pullout or master data on the portal -
            // the chat only ever does what the user could do there.
            migrationBuilder.Sql(
                "INSERT IGNORE INTO RolePermissions (RoleName, PermissionKey, IsGranted) " +
                "SELECT DISTINCT RoleName, 'Ai.Imports', 1 FROM RolePermissions " +
                "WHERE IsGranted = 1 AND PermissionKey IN ('Inward.Create', 'Pullout.Create', 'Masters.Create');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM RolePermissions WHERE PermissionKey IN ('Ai.Chat', 'Ai.Imports');");

            migrationBuilder.DropColumn(
                name: "AiChatEnabled",
                table: "OrganizationSettings");

            migrationBuilder.DropColumn(
                name: "AiImportsEnabled",
                table: "OrganizationSettings");
        }
    }
}
