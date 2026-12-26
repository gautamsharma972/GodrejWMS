-- Floor row north of the racks: the client numbers the whole row as one floor area, F02, from the left:
-- F02-01-01 .. F02-30-01 (was F03-01-01 .. F03-30-01), then the cross gangway, then F02-31-01 .. F02-65-01 (was F02-01-01 .. F02-35-01).
--
-- The locations keep their ids, so stock, put-aways, picks, history and AOP ranges stay attached to the same physical places;
-- only the code, column, rack and distance priority change. Rack F03 is switched off (not deleted) once it holds no locations.
-- The small gangway block between the two areas in that row is switched off: F02 itself now carries the gangway after F02-30.
--
-- Safe to run once. It stops (no changes) if it does not find F03 with 30 locations and F02 with 35 in the expected columns.
-- Take a backup first. Relabel the 65 floor locations afterwards (the printed codes change).

START TRANSACTION;

SET @wh := (SELECT WarehouseId FROM Racks WHERE Code = 'F02' AND IsActive = 1 LIMIT 1);
SET @f02 := (SELECT Id FROM Racks WHERE Code = 'F02' AND WarehouseId = @wh);
SET @f03 := (SELECT Id FROM Racks WHERE Code = 'F03' AND WarehouseId = @wh);
SET @ok := (SELECT
    (SELECT COUNT(*) FROM PalletPositions WHERE RackId = @f03 AND `Column` BETWEEN 1 AND 30 AND Level = 1) = 30
    AND (SELECT COUNT(*) FROM PalletPositions WHERE RackId = @f03) = 30
    AND (SELECT COUNT(*) FROM PalletPositions WHERE RackId = @f02 AND `Column` BETWEEN 1 AND 35 AND Level = 1) = 35
    AND (SELECT COUNT(*) FROM PalletPositions WHERE RackId = @f02) = 35);
SELECT IF(@ok, 'F03 (30) and F02 (35) found: merging', 'NOT as expected: nothing changed') AS check_result;

-- 1. Existing F02 locations move to columns 31..65 (via a temporary code so the unique indexes never clash).
UPDATE PalletPositions SET `Column` = `Column` + 1000, LocationCode = CONCAT('TMP-F02-', Id)
WHERE @ok AND RackId = @f02;
-- (MySQL applies SET left to right, so the code and distance are worked out before the column changes.)
UPDATE PalletPositions SET LocationCode = CONCAT('F02-', LPAD(`Column` - 1000 + 30, 2, '0'), '-01'), DistancePriority = `Column` - 1000 + 30,
       `Column` = `Column` - 1000 + 30, UpdatedAt = UTC_TIMESTAMP(6)
WHERE @ok AND RackId = @f02;

-- 2. F03 locations join F02 as columns 1..30.
UPDATE PalletPositions SET RackId = @f02, LocationCode = CONCAT('F02-', LPAD(`Column`, 2, '0'), '-01'), DistancePriority = `Column`,
       UpdatedAt = UTC_TIMESTAMP(6)
WHERE @ok AND RackId = @f03;

-- 3. F02 is now the whole row (65 columns, first on the row); F03 is switched off.
UPDATE Racks SET Columns = 65, FromColumn = 1, MapOrder = 1, UpdatedAt = UTC_TIMESTAMP(6) WHERE @ok AND Id = @f02;
UPDATE Racks SET IsActive = 0, MapRow = NULL, MapOrder = NULL, UpdatedAt = UTC_TIMESTAMP(6) WHERE @ok AND Id = @f03;

-- 4. The gangway block that sat between F03 and F02 in that row.
UPDATE FloorLayoutBlocks SET IsActive = 0
WHERE @ok AND WarehouseId = @wh AND Kind = 0 AND MapRow = (SELECT MapRow FROM Racks WHERE Id = @f02) AND Cells > 0;

COMMIT;

SELECT r.Code, r.Columns, r.IsActive, COUNT(p.Id) AS locations, MIN(p.LocationCode) AS first_code, MAX(p.LocationCode) AS last_code
FROM Racks r LEFT JOIN PalletPositions p ON p.RackId = r.Id
WHERE r.Id IN (@f02, @f03) GROUP BY r.Id, r.Code, r.Columns, r.IsActive;
