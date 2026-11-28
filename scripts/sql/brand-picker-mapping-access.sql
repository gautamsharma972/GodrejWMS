-- Brand Code to Picker mapping (Consolidated Pick-list "My List"): who may assign brands to pickers. Idempotent; safe to run more than once.
-- Pickers need nothing new: they see "My List" automatically once at least one brand is mapped to them.
-- Review the role matrix afterwards (Role & Permission Management), key Pullout.AssignBrandPickers.
--
--   Assign brand mappings:   Head Supervisor, Superadmin

INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted)
SELECT r.RoleName, 'Pullout.AssignBrandPickers', 1
FROM (SELECT 'Head Supervisor' AS RoleName UNION ALL SELECT 'Superadmin') r
WHERE EXISTS (SELECT 1 FROM AspNetRoles ar WHERE ar.Name = r.RoleName)
ON DUPLICATE KEY UPDATE IsGranted = 1;

SELECT RoleName, PermissionKey, IsGranted FROM RolePermissions
WHERE PermissionKey = 'Pullout.AssignBrandPickers'
ORDER BY RoleName;
