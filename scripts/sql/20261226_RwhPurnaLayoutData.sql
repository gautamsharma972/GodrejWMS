-- RWH-PURNA (warehouse code GCPL): its plan layout as warehouse data, so the Warehouse Heatmap, Floor Map and Warehouse 3D show
-- exactly the layout they showed before the layout moved out of the code (migration 20261226134125_AddPerWarehouseLayout).
-- Run once after that migration. Idempotent: the warehouse settings are set again (same values), and blocks / equipment are only
-- added when the warehouse has none of them yet. Only warehouse GCPL is touched.

SET @wh := (SELECT Id FROM Warehouses WHERE Code = 'GCPL');

-- The one cross gangway: after rack column 27, 2 cells wide. The south section lines up under floor area F01.
UPDATE Warehouses SET MapGangwayAfterColumn = 27, MapGangwayCells = 2, MapAnnexBelowArea = 'F01' WHERE Id = @wh;

-- Floor areas F01 to F13 are crossed by that gangway after their 30th location (F14, F15 are not).
UPDATE Racks SET MapGangwayAfter = 30
WHERE WarehouseId = @wh AND Code REGEXP '^F-?(0[1-9]|1[0-3])$';

-- South of F01 (Section 1 = Annex). StartColumn = the F01 location the block starts at (0 / -1 = inner / outer half of the west
-- staging strip), Cells = width in F01 locations (0 = to the end of the row), MapRow = row below F01 (1 = right below it).
-- Kind: 0 Gangway, 2 Cage, 3 Office, 4 Exit, 5 Charging, 6 Canteen, 7 Washroom.
INSERT INTO FloorLayoutBlocks (WarehouseId, Kind, Label, MapRow, MapOrder, Cells, RowSpan, IsActive, Section, StartColumn, HoldsRackCodes, Vertical, CreatedAt)
SELECT @wh, v.Kind, v.Label, v.MapRow, v.MapOrder, v.Cells, v.RowSpan, 1, 1, v.StartColumn, v.Holds, v.Vertical, UTC_TIMESTAMP(6)
FROM (
    SELECT 0 AS Kind, 'Gangway' AS Label, 1 AS MapRow, 1 AS MapOrder, 0 AS Cells, 1 AS RowSpan, 1 AS StartColumn, NULL AS Holds, 0 AS Vertical
    UNION ALL SELECT 4, 'Emergency Exit', 2, 1, 1, 1, 48, NULL, 0                                   -- opposite F01-48
    UNION ALL SELECT 2, 'Aerosol Cage Area', 3, 1, 13, 3, 19, 'ACB1,ACB2,ACB3', 1                    -- F01-19 to F01-31
    UNION ALL SELECT 0, 'Gangway', 3, 2, 3, 3, 16, NULL, 0                                           -- F01-16 to F01-18
    UNION ALL SELECT 2, 'Aerosol Cage Area', 3, 3, 3, 3, 13, 'ACS1,ACS2', 1                          -- F01-13 to F01-15
    UNION ALL SELECT 5, 'Reach Truck & Fork Lift Charging Area', 3, 4, 6, 3, 7, NULL, 0              -- F01-7 to F01-12
    UNION ALL SELECT 6, 'Men Canteen', 3, 5, 4, 3, 3, NULL, 0                                        -- F01-3 to F01-6
    UNION ALL SELECT 3, 'Floor Office', 3, 6, 3, 1, 0, NULL, 0                                       -- staging strip to F01-2
    UNION ALL SELECT 6, 'Women Canteen', 4, 1, 3, 1, 0, NULL, 0
    UNION ALL SELECT 7, 'Washroom Area', 5, 1, 4, 1, -1, NULL, 0                                     -- west edge to F01-2
    UNION ALL SELECT 4, 'Emergency Exit', 6, 1, 3, 1, 16, NULL, 0                                    -- south wall, end of that gangway
) v
WHERE @wh IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM FloorLayoutBlocks b WHERE b.WarehouseId = @wh AND b.Section = 1);

-- The machines parked in the charging area, north to south.
INSERT INTO WarehouseEquipment (WarehouseId, Name, Model, SortOrder, IsActive, CreatedAt)
SELECT @wh, v.Name, v.Model, v.SortOrder, 1, UTC_TIMESTAMP(6)
FROM (
    SELECT 'Reach Truck' AS Name, 'reach' AS Model, 1 AS SortOrder
    UNION ALL SELECT 'Electric Pallet Truck', 'walkie', 2
    UNION ALL SELECT 'Rider Pallet Truck', 'rider', 3
    UNION ALL SELECT 'Hand Pallet Truck', 'hand', 4
) v
WHERE @wh IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM WarehouseEquipment e WHERE e.WarehouseId = @wh);

-- Emergency exit in the west wall at the loading bay, exactly in front of F02-01: in F02's plan row, over the whole west staging
-- strip (StartColumn -1 = its outer half, 2 cells = both halves). Section 0 = Plan, Kind 4 = Exit.
INSERT INTO FloorLayoutBlocks (WarehouseId, Kind, Label, MapRow, MapOrder, Cells, RowSpan, IsActive, Section, StartColumn, HoldsRackCodes, Vertical, CreatedAt)
SELECT @wh, 4, 'Emergency Exit', r.MapRow, NULL, 2, 1, 1, 0, -1, NULL, 0, UTC_TIMESTAMP(6)
FROM Racks r
WHERE r.WarehouseId = @wh AND r.Code = 'F02' AND r.MapRow IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM FloorLayoutBlocks b WHERE b.WarehouseId = @wh AND b.Section = 0 AND b.Kind = 4 AND b.StartColumn <= 0);

-- A second "Staging · loading / unloading" label on the west strip, in front of racks I and J (I-01-01 / J-01-01).
-- Kind 8 = StripLabel: written on the strip beside the rack rows named in HoldsRackCodes; it takes no plan row (MapRow unused).
INSERT INTO FloorLayoutBlocks (WarehouseId, Kind, Label, MapRow, MapOrder, Cells, RowSpan, IsActive, Section, StartColumn, HoldsRackCodes, Vertical, CreatedAt)
SELECT @wh, 8, 'Staging · loading / unloading', 0, NULL, 2, 1, 1, 0, -1, 'I,J', 0, UTC_TIMESTAMP(6)
FROM DUAL
WHERE @wh IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM FloorLayoutBlocks b WHERE b.WarehouseId = @wh AND b.Kind = 8);
