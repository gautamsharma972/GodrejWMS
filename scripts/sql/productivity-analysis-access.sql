-- Productivity Analysis (turnaround time dashboard): who may open it and change its shift / target settings. Idempotent; safe to run
-- more than once. Review the role matrix afterwards (Role & Permission Management), key Reports.Productivity.
--
--   Productivity Analysis:   Superadmin, Logistic Manager (a Logistic Manager sees only the assigned region(s) / warehouse(s))

INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted)
SELECT r.RoleName, 'Reports.Productivity', 1
FROM (SELECT 'Superadmin' AS RoleName UNION ALL SELECT 'Logistic Manager') r
WHERE EXISTS (SELECT 1 FROM AspNetRoles ar WHERE ar.Name = r.RoleName)
ON DUPLICATE KEY UPDATE IsGranted = 1;

SELECT RoleName, PermissionKey, IsGranted FROM RolePermissions
WHERE PermissionKey = 'Reports.Productivity'
ORDER BY RoleName;
