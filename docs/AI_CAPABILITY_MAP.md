# AI Chat capability map

Generated from the portal's own command and query list (130 commands, 105 queries, 35 feature areas). The chat never writes data itself: every change is previewed (rolled-back dry run) and saved only when the user presses Confirm, through the same command and permission checks as the screens.

## What is done today

- **Reads:** 43 report, analytics and lookup targets, role-filtered, with tables, charts and Excel/CSV export. New lookups: one GRN, one pullout, one material search, one location, dashboard numbers, audit trail, and the unsaved rows of an inward upload.
- **Excel uploads with preview + Confirm:** inward (with / without PKM), material master, pullout.
- **Action plans with ONE Confirm (all-or-nothing, previewed in a rolled-back transaction):**
  - create brand, AOP code, design type, season, movement type, material;
  - edit brand, AOP code, design type, material (only the fields that change);
  - fix one failed row of an inward upload;
  - confirm an inward put-away; confirm a pullout (both change stock, with an explicit warning on the card).
- Each step is offered only if the user has the portal's own permission for it, and the real command checks again when it runs.

## Tier A - master data and simple records (create / edit): safe for chat with preview + Confirm
39 commands

- **AopDescriptionLocationPreferences:** CopyAopDescriptionLocationPreferences, CreateAopDescriptionLocationPreference, UpdateAopDescriptionLocationPreference
- **AopDescriptions:** CreateAopDescription, UpdateAopDescription
- **Brands:** CreateBrand, UpdateBrand
- **Cities:** CreateCity, UpdateCities
- **DesignTypes:** CreateDesignType, UpdateDesignType
- **LocationSubtypes:** CreateLocationSubtype, UpdateLocationSubtypes
- **LocationTypes:** CreateLocationType, UpdateLocationTypes
- **Locations:** ImportLocationsFromExcel
- **Materials:** CreateMaterial, ImportMaterialsFromExcel, UpdateMaterial
- **PlantTypes:** CreatePlantType, UpdatePlantTypes
- **Plants:** CreatePlant, UpdatePlants
- **Racks:** CreateRack, UpdatePalletPositionLabel, UpdateRack
- **Regions:** CreateRegion, UpdateRegions
- **SeasonMapping:** UpdateSeasonMonthMap
- **Seasons:** CreateSeason, UpdateSeasons
- **SkuMovementTypes:** CreateSkuMovementType, UpdateSkuMovementTypes
- **States:** CreateState, UpdateStates
- **WarehouseCategories:** CreateWarehouseCategory, UpdateWarehouseCategories
- **ZoneTypes:** CreateZoneType, UpdateZoneTypes

## Tier B - stock-moving workflows (inward, pullout, putaway, adjustments, cycle count, movement): chat with strong Confirm, role-limited
46 commands

- **CycleCount:** AddCycleCountFoundStock, CorrectCycleCountCard, EnableCycleCountDamageCounting, ExtendCycleCount, MarkCycleCountReviewed, ScheduleCycleCount, StartCycleCount, SubmitCycleCountRack, VerifyCycleCountCard
- **InventoryAdjustments:** ApproveInventoryAdjustment, SubmitInventoryAdjustment
- **InventoryMovement:** ConfirmInventoryMovement
- **Inward:** AssignInwardPutawayPkm, ChangeInwardPutawayAllocations, ChangeInwardPutawayLocation, ChangeInwardPutawayRack, ConfirmInwardPutaway, ConfirmPickerPutaway, ConfirmSingleInwardPutaway, ImportInwardFromExcel, ImportInwardPutawayLocations, ImportInwardWorkbook, ImportInwardWorkbookWithoutPkm, PickerPlaceInwardPutaway, ReallocateInward, RecordExcessMaterial, RecordInwardVariance, RefreshInwardPutaway, RefreshPostedInwardPutaway, RetryInwardUnsavedLines, SubmitInward, SubmitInwardWithoutPkm
- **MaterialConversions:** ApproveMaterialConversion, SubmitMaterialConversion
- **Pullout:** AddPulloutPick, ChangePulloutPickLocation, ConfirmPullout, ConfirmPulloutPick, ConfirmPulloutPicklist, ImportPulloutFromExcel, ImportPulloutFromPaste, ImportPulloutWorkbook, RefreshPulloutPicks, SubmitPullout
- **StockMaster:** AddStockRecord, ImportStockMasterFromExcel

## Tier C - deletes, rejects, cancels, closes: chat only prepares; extra warning; off by default
24 commands

- **AopDescriptionLocationPreferences:** DeleteAopDescriptionLocationPreference
- **Cities:** DeleteCity
- **CycleCount:** CloseCycleCount, DropCycleCount, PartiallyCloseCycleCount, ReduceCycleCount
- **InventoryAdjustments:** CancelInventoryAdjustment, RejectInventoryAdjustment
- **Inward:** RejectInward, ReleaseInactiveMaterialPutaway, RemoveInwardVariance
- **LocationSubtypes:** DeleteLocationSubtype
- **LocationTypes:** DeleteLocationType
- **MaterialConversions:** CancelMaterialConversion, RejectMaterialConversion
- **PlantTypes:** DeletePlantType
- **Plants:** DeletePlant
- **Pullout:** RejectPullout
- **Regions:** DeleteRegion
- **Seasons:** DeleteSeason
- **SkuMovementTypes:** DeleteSkuMovementType
- **States:** DeleteState
- **WarehouseCategories:** DeleteWarehouseCategory
- **ZoneTypes:** DeleteZoneType

## Tier D - users, roles, permissions, warehouses, organisation and platform settings: never from chat
21 commands

- **OrganizationSettings:** UpdateOrganizationFeatures, UpdateOrganizationSettings
- **PlatformAdmin:** CreateVendorAdmin, UpdateWarehouseGeofence
- **Reports:** CancelAiAction, ConfirmAiAction
- **RolePermissions:** UpdateRolePermissions
- **Roles:** CreateRole, DeleteRole
- **UserScope:** AssignUserRegions, AssignUserWarehouse
- **Users:** CreateUser, DeleteUser, ResetUserPassword, SetUserActive, SetUserRole, UpdateUser
- **Warehouses:** CreateWarehouse, DeleteWarehouse, UpdateWarehouse, UpdateWarehousePkmMixing

## Roadmap (what is NOT done yet)

1. **More Group A records:** geography (region, state, city, plant), warehouse categories, zone / location types, racks.
2. **More lookups:** cycle count status and results, productivity analysis.
3. **More stock workflows, one at a time:** change a put-away location, confirm individual picks, submit an inventory adjustment, cycle-count actions.
4. **Group C** (rejects, cancels, deletes) only if wanted, with an extra typed confirmation.
5. **Mobile:** attach files and Confirm cards.

## Patterns real users follow (from live chats)

- Dependent creates ("create X and whatever it needs") - handled by plans.
- Natural names instead of codes; the assistant looks codes up and suggests.
- Delegating a choice ("you suggest") - the card repeats every choice the AI made.
- Mid-flow corrections - the preview is simply re-run.
- Unit and format slips (cm vs mm, leading zeros) - the assistant states what it normalised.
- Several items in one message, look-up-then-act, cancelling, mixed Hindi / Marathi / Hinglish.
