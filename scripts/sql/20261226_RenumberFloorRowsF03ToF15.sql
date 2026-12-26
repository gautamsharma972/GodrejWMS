-- Floor rows north of the racks, after 20261226_MergeFloorAreaF03IntoF02.sql. The client numbers each floor row as ONE floor area,
-- counting rows from the racks northwards (F01 south of the racks, F02 the first row north of them), each row numbered from the left
-- with the cross gangway after its 30th location:
--
--   row (MapRow) | was (left + right) | becomes            | was (right) F04-01-01 ... becomes F03-31-01 ...
--   21           | F06 (30) + F04 (35) | F03-01-01 .. 65    |
--   20           | F07 + F05           | F04                |
--   18           | F10 + F08           | F05                |
--   17           | F11 + F09           | F06                |
--   15           | F14 + F12           | F07                |
--   14           | F15 + F13           | F08                |
--   12           | F18 + F16           | F09                |
--   11           | F19 + F17           | F10                |
--    9           | F21 + F20           | F11                |
--    7           | F24 + F22           | F12                |
--    6           | F25 + F23           | F13                |
--    4           | F26 (30, only)      | F14 (renamed only) |
--    3           | F27 (30, only)      | F15 (renamed only) |
--
-- The locations keep their ids, so stock, put-aways, picks, history and AOP ranges stay with the same physical places; only code,
-- column, rack and distance priority change. Each row keeps the right-hand area's rack record (as F02 did); the emptied left-hand rack
-- records and the old, already switched-off F03 record are deleted (nothing but locations refers to a rack). The small gangway blocks
-- between the two areas of a row are switched off: the row now carries the gangway itself.
--
-- Safe to run once: it changes nothing unless every area above is found with the expected number of locations (30 / 35, level 1)
-- and the old F03 holds no locations. Take a backup first. Relabel all floor locations in these rows afterwards (their codes change).

START TRANSACTION;

SET @wh := (SELECT WarehouseId FROM Racks WHERE Code = 'F02' AND IsActive = 1 LIMIT 1);

DROP TEMPORARY TABLE IF EXISTS floor_rows;
CREATE TEMPORARY TABLE floor_rows (new_code VARCHAR(20), left_code VARCHAR(20), right_code VARCHAR(20), left_id INT NULL, right_id INT NULL, left_cols INT NULL);
INSERT INTO floor_rows (new_code, left_code, right_code) VALUES
  ('F03', 'F06', 'F04'), ('F04', 'F07', 'F05'), ('F05', 'F10', 'F08'), ('F06', 'F11', 'F09'), ('F07', 'F14', 'F12'), ('F08', 'F15', 'F13'),
  ('F09', 'F18', 'F16'), ('F10', 'F19', 'F17'), ('F11', 'F21', 'F20'), ('F12', 'F24', 'F22'), ('F13', 'F25', 'F23'),
  ('F14', 'F26', NULL), ('F15', 'F27', NULL);
UPDATE floor_rows f JOIN Racks r ON r.WarehouseId = @wh AND r.Code = f.left_code AND r.IsActive = 1 SET f.left_id = r.Id;
UPDATE floor_rows f JOIN Racks r ON r.WarehouseId = @wh AND r.Code = f.right_code AND r.IsActive = 1 SET f.right_id = r.Id;
UPDATE floor_rows f SET f.left_cols = (SELECT COUNT(*) FROM PalletPositions p WHERE p.RackId = f.left_id AND p.Level = 1 AND p.`Column` BETWEEN 1 AND 30);

SET @old_f03 := (SELECT Id FROM Racks WHERE WarehouseId = @wh AND Code = 'F03' AND IsActive = 0);
-- (MySQL cannot open a temporary table twice in one statement, so the checks are separate.)
SET @lefts_ok := (SELECT COUNT(*) FROM floor_rows WHERE left_id IS NOT NULL AND left_cols = 30
    AND (SELECT COUNT(*) FROM PalletPositions p WHERE p.RackId = left_id) = 30) = 13;
SET @rights_ok := (SELECT COUNT(*) FROM floor_rows WHERE right_code IS NOT NULL AND right_id IS NOT NULL
    AND (SELECT COUNT(*) FROM PalletPositions p WHERE p.RackId = right_id AND p.Level = 1 AND p.`Column` BETWEEN 1 AND 35) = 35
    AND (SELECT COUNT(*) FROM PalletPositions p WHERE p.RackId = right_id) = 35) = 11;
SET @ok := (SELECT @lefts_ok AND @rights_ok
    AND (@old_f03 IS NULL OR (SELECT COUNT(*) FROM PalletPositions WHERE RackId = @old_f03) = 0)
    AND (SELECT COUNT(*) FROM Racks WHERE WarehouseId = @wh AND Code = 'F03' AND IsActive = 1) = 0);
SELECT IF(@ok, 'All 24 floor areas found as expected: renumbering', 'NOT as expected: nothing changed') AS check_result;

-- 0. The old F03 (merged into F02 earlier, switched off, empty) gives its code back.
DELETE FROM Racks WHERE @ok AND Id = @old_f03;

-- 1. Temporary codes everywhere, so no unique index (location code, rack + column + level, rack code) can clash on the way.
UPDATE PalletPositions p JOIN floor_rows f ON p.RackId = f.right_id SET p.`Column` = p.`Column` + 1000, p.LocationCode = CONCAT('TMP-', p.Id) WHERE @ok;
UPDATE PalletPositions p JOIN floor_rows f ON p.RackId = f.left_id SET p.LocationCode = CONCAT('TMP-', p.Id) WHERE @ok;
UPDATE Racks r JOIN floor_rows f ON r.Id IN (f.left_id, f.right_id) SET r.Code = CONCAT('TMP', r.Id) WHERE @ok;

-- 2. Right-hand areas: columns 31.. of the row (code and distance first, then the column: multi-table SET has no fixed order).
UPDATE PalletPositions p JOIN floor_rows f ON p.RackId = f.right_id
SET p.LocationCode = CONCAT(f.new_code, '-', LPAD(p.`Column` - 1000 + f.left_cols, 2, '0'), '-01'),
    p.DistancePriority = p.`Column` - 1000 + f.left_cols, p.UpdatedAt = UTC_TIMESTAMP(6)
WHERE @ok AND p.`Column` > 1000;
UPDATE PalletPositions p JOIN floor_rows f ON p.RackId = f.right_id SET p.`Column` = p.DistancePriority WHERE @ok AND p.`Column` > 1000;

-- 3. Left-hand areas: columns 1..30 of the row, moved onto the row's (right-hand) rack record where the row has two areas.
UPDATE PalletPositions p JOIN floor_rows f ON p.RackId = f.left_id
SET p.LocationCode = CONCAT(f.new_code, '-', LPAD(p.`Column`, 2, '0'), '-01'), p.DistancePriority = p.`Column`,
    p.RackId = COALESCE(f.right_id, f.left_id), p.UpdatedAt = UTC_TIMESTAMP(6)
WHERE @ok;

-- 4. Rack records: each row's record takes the new code and the whole row; emptied left-hand records go.
UPDATE Racks r JOIN floor_rows f ON r.Id = COALESCE(f.right_id, f.left_id)
SET r.Code = f.new_code, r.Name = f.new_code, r.FromColumn = 1, r.MapOrder = 1,
    r.Columns = (SELECT COUNT(*) FROM PalletPositions p WHERE p.RackId = r.Id), r.UpdatedAt = UTC_TIMESTAMP(6)
WHERE @ok;
DELETE r FROM Racks r JOIN floor_rows f ON r.Id = f.left_id
WHERE @ok AND f.right_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM PalletPositions p WHERE p.RackId = r.Id);

-- 5. The small gangway blocks between the two areas of a row (full-width gangway rows have Cells = 0 and stay).
UPDATE FloorLayoutBlocks SET IsActive = 0
WHERE @ok AND WarehouseId = @wh AND Kind = 0 AND Cells > 0 AND MapRow BETWEEN 6 AND 21;

COMMIT;

SELECT r.Code, r.Columns, r.MapRow, COUNT(p.Id) AS locations, MIN(p.LocationCode) AS first_code, MAX(p.LocationCode) AS last_code
FROM Racks r LEFT JOIN PalletPositions p ON p.RackId = r.Id
WHERE r.WarehouseId = @wh AND r.Code REGEXP '^F[0-9]{2}$' GROUP BY r.Id, r.Code, r.Columns, r.MapRow ORDER BY r.Code;
DROP TEMPORARY TABLE IF EXISTS floor_rows;
