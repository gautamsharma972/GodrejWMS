using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <summary>Data-only migration: adds the Menu.ViewWarehouse3D permission (the Warehouse 3D view on the web and in the app).
    /// Until now the 3D view used Menu.ViewRacks, so every role starts with the same grant it has for Menu.ViewRacks and nobody
    /// gains or loses access on the day it is deployed; the Superadmin can then change it on Role &amp; Permission Management.
    /// Idempotent (NOT EXISTS guard), so a row an admin already set is kept and re-running is harmless.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261226120000_AddWarehouse3DPermission")]
    public partial class AddWarehouse3DPermission : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted)
                SELECT r.RoleName, 'Menu.ViewWarehouse3D', r.IsGranted
                FROM RolePermissions r
                WHERE r.PermissionKey = 'Menu.ViewRacks'
                  AND NOT EXISTS (SELECT 1 FROM RolePermissions p WHERE p.RoleName = r.RoleName AND p.PermissionKey = 'Menu.ViewWarehouse3D');
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM RolePermissions WHERE PermissionKey = 'Menu.ViewWarehouse3D';");
        }
    }
}
