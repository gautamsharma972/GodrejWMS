-- Adds the missing Cycle Count rows to the role-permission matrix so they can be ticked and saved
-- on the Role & Permission Management screen. Safe to re-run: existing rows are never touched,
-- and every new row starts NOT granted (nobody gains access until you tick it on the screen).
-- Run against the application schema (e.g. USE GodrejWMS;) after taking a backup.
INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted)
SELECT r.Name, k.PermissionKey, 0
FROM AspNetRoles r
CROSS JOIN (
    SELECT 'Menu.ViewCycleCount'      AS PermissionKey UNION ALL
    SELECT 'CycleCount.Schedule'      UNION ALL
    SELECT 'CycleCount.ManageSchedule' UNION ALL
    SELECT 'CycleCount.Perform'       UNION ALL
    SELECT 'CycleCount.Submit'        UNION ALL
    SELECT 'CycleCount.Review'        UNION ALL
    SELECT 'CycleCount.Reports'
) k
WHERE r.Name NOT IN ('Superadmin', 'Platform Admin')
  AND NOT EXISTS (SELECT 1 FROM RolePermissions p WHERE p.RoleName = r.Name AND p.PermissionKey = k.PermissionKey);
