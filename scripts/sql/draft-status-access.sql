-- Draft status (Pending Inward / Pending Pull-out) and the Refresh Pick / Refresh Put-away buttons: new permission rows.
-- Run once after deploying the build with migration AddOrderStatusDraft (migration seeding is switched off in production).
-- Idempotent: only rows that do not exist yet are added, so an admin's later changes in the role master are kept.
-- Defaults follow who does that work today:
--   View Pending Inward                       -> roles that work put-aways (Inward.AssignPkm or Inward.Confirm)
--   View Pending Pull-out                     -> roles that work picks (Pullout.Pick or Pullout.Confirm)
--   Initiate Unloading / Initiate Loading     -> Floor Supervisor only (as decided on 24 Dec 2026); an admin can tick it for others
--   Refresh Pick                              -> roles that could refresh picks before (Pullout.Edit)
--   Refresh Put-away                          -> roles that could refresh put-aways before (Inward.Edit / Putaway / Reallocate)
--                                                plus Supervisor, Floor Supervisor and Pickers
-- Superadmin always gets every key.

INSERT INTO RolePermissions (RoleName, PermissionKey, IsGranted)
SELECT r.Name, k.PermissionKey,
       CASE WHEN r.Name = 'Superadmin' OR EXISTS (
                SELECT 1 FROM RolePermissions g
                WHERE g.RoleName = r.Name AND g.IsGranted = 1 AND FIND_IN_SET(g.PermissionKey, k.GrantedIf) > 0)
            OR FIND_IN_SET(r.Name, k.AlsoRoles) > 0
            THEN 1 ELSE 0 END
FROM AspNetRoles r
CROSS JOIN (
    SELECT 'Inward.ViewPending' AS PermissionKey, 'Inward.AssignPkm,Inward.Confirm' AS GrantedIf, '' AS AlsoRoles
    UNION ALL SELECT 'Inward.InitiateUnloading', '', 'Floor Supervisor'
    UNION ALL SELECT 'Inward.RefreshPutaway', 'Inward.Edit,Inward.Putaway,Inward.Reallocate', 'Supervisor,Floor Supervisor,Pickers'
    UNION ALL SELECT 'Pullout.ViewPending', 'Pullout.Pick,Pullout.Confirm', ''
    UNION ALL SELECT 'Pullout.InitiateLoading', '', 'Floor Supervisor'
    UNION ALL SELECT 'Pullout.RefreshPick', 'Pullout.Edit', ''
) k
WHERE NOT EXISTS (SELECT 1 FROM RolePermissions p WHERE p.RoleName = r.Name AND p.PermissionKey = k.PermissionKey);

SELECT PermissionKey, GROUP_CONCAT(CASE WHEN IsGranted = 1 THEN RoleName END ORDER BY RoleName) AS GrantedTo
FROM RolePermissions
WHERE PermissionKey IN ('Inward.ViewPending','Inward.InitiateUnloading','Inward.RefreshPutaway','Pullout.ViewPending','Pullout.InitiateLoading','Pullout.RefreshPick')
GROUP BY PermissionKey;
