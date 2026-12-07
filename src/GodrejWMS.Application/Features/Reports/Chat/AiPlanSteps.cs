using System.Globalization;
using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.AopDescriptions.Commands;
using GodrejWMS.Application.Features.Brands.Commands;
using GodrejWMS.Application.Features.DesignTypes.Commands;
using GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Commands;
using GodrejWMS.Application.Features.CycleCount.Commands;
using GodrejWMS.Application.Features.Cities.Commands;
using GodrejWMS.Application.Features.Pullout.BrandPickers;
using GodrejWMS.Application.Features.InventoryAdjustments.Commands;
using GodrejWMS.Application.Features.InventoryMovement.Commands;
using GodrejWMS.Application.Features.InventoryMovement.Dtos;
using GodrejWMS.Application.Features.LocationSubtypes.Commands;
using GodrejWMS.Application.Features.LocationTypes.Commands;
using GodrejWMS.Application.Features.PlantTypes.Commands;
using GodrejWMS.Application.Features.Plants.Commands;
using GodrejWMS.Application.Features.Regions.Commands;
using GodrejWMS.Application.Features.States.Commands;
using GodrejWMS.Application.Features.WarehouseCategories.Commands;
using GodrejWMS.Application.Features.ZoneTypes.Commands;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Materials.Commands;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Application.Features.Reports.Core;
using GodrejWMS.Application.Features.Seasons.Commands;
using GodrejWMS.Application.Features.SkuMovementTypes.Commands;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>One argument of a plan step. <see cref="Type"/> is string, integer, number or boolean.</summary>
public sealed record AiStepField(string Name, string Type, string Description = "", bool Required = false, bool AllowZero = false);

public sealed record AiStepContext(ISender Mediator, IApplicationDbContext Db, IPermissionService? Permissions = null, ICurrentUserService? User = null,
    IDateTimeProvider? Clock = null, IAiScheduleClock? Zone = null, IUserManagementService? Users = null);

/// <summary>One kind of change the chat can plan. <see cref="Run"/> executes the portal's OWN command(s) - so every validation and permission rule of the
/// screens applies - and returns a short label of what was done. <see cref="AnyOfPermissions"/> decides who is offered the step at all.</summary>
public sealed record AiStepDef(string Type, string Description, int Rank, string[] AnyOfPermissions, IReadOnlyList<AiStepField> Fields,
    string Verb, string Past, Func<AiStepContext, JsonElement, CancellationToken, Task<string>> Run,
    bool SharedMaster = false, bool ChangesStock = false, bool Destructive = false);

/// <summary>The catalog of plan steps. Adding a capability to the chat = adding one entry here (and nothing else).</summary>
public static class AiPlanSteps
{
    private static async Task<(int Id, string BatchNumber)> CountBatchAsync(AiStepContext c, JsonElement a, CancellationToken ct)
    {
        var number = S(a, "batch_number")!.Trim();
        var found = await c.Db.CycleCountBatches.AsNoTracking().Where(b => b.BatchNumber == number).Select(b => new { b.Id, b.BatchNumber }).FirstOrDefaultAsync(ct)
            ?? throw new ArgumentException($"Cycle count '{number}' was not found (check the CycleCountBatches report for the batch number).");
        return (found.Id, found.BatchNumber);
    }

    private static DateTimeOffset OrgTime(AiStepContext c, JsonElement a, string key)
    {
        var zone = c.Zone?.Zone ?? TimeZoneInfo.Utc;
        if (!DateTime.TryParse(S(a, key), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) throw new ArgumentException($"'{key}' must look like 2026-12-05 09:00.");
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static readonly AiStepField Code = new("code", "string", "Unique code", true);
    private static readonly AiStepField Desc = new("description", "string");

    public static IReadOnlyList<AiStepDef> All { get; } =
    [
        // ---- create (shared master data first, then what uses it) ----
        new("create_brand", "Create a brand.", 0, [PermissionKeys.Masters.Create], [Code, Desc], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateBrandCommand(S(a, "code")!, S(a, "description")), ct); return $"brand '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_aop", "Create an AOP code.", 1, [PermissionKeys.Masters.Create], [Code, Desc], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateAopDescriptionCommand(S(a, "code")!, S(a, "description")), ct); return $"AOP code '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_design_type", "Create a design type.", 2, [PermissionKeys.Masters.Create], [Code, Desc, new("requires_ground_floor", "boolean")], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateDesignTypeCommand(S(a, "code")!, S(a, "description"), B(a, "requires_ground_floor") ?? false), ct); return $"design type '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_season", "Create a season.", 2, [PermissionKeys.Masters.Create],
            [Code, new("display_name", "string", "", true), Desc, new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateSeasonCommand(S(a, "code")!, S(a, "display_name")!, S(a, "description"), (int)(L(a, "sort_order") ?? 0)), ct); return $"season '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_movement_type", "Create an SKU movement type.", 2, [PermissionKeys.Masters.Create],
            [Code, new("display_name", "string", "", true), Desc, new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateSkuMovementTypeCommand(S(a, "code")!, S(a, "display_name")!, S(a, "description"), (int)(L(a, "sort_order") ?? 0)), ct); return $"movement type '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_material", "Create a material (all fields needed).", 3, [PermissionKeys.Masters.Create], MaterialFields(create: true), "create", "Created", CreateMaterialAsync),

        // ---- edit existing records (only the fields given change) ----
        new("update_brand", "Change a brand: code = the current code; new_code, description, is_active are optional changes.", 3, [PermissionKeys.Masters.Edit],
            [Code, new("new_code", "string"), Desc, new("is_active", "boolean")], "update", "Updated",
            async (c, a, ct) =>
            {
                var b = await c.Db.Brands.AsNoTracking().FirstOrDefaultAsync(x => x.Code.ToLower() == S(a, "code")!.ToLower(), ct) ?? throw new ArgumentException($"Brand '{S(a, "code")}' does not exist.");
                await c.Mediator.Send(new UpdateBrandCommand(b.Id, S(a, "new_code") ?? b.Code, S(a, "description") ?? b.Description, B(a, "is_active") ?? b.IsActive), ct);
                return $"brand '{b.Code}'" + Changes(Ch("code", b.Code, S(a, "new_code")), Ch("description", b.Description, S(a, "description")), Ch("active", b.IsActive, B(a, "is_active")));
            }, SharedMaster: true),
        new("update_aop", "Change an AOP code: code = the current code; new_code, description, is_active are optional changes.", 3, [PermissionKeys.Masters.Edit],
            [Code, new("new_code", "string"), Desc, new("is_active", "boolean")], "update", "Updated",
            async (c, a, ct) =>
            {
                var x = await c.Db.AopDescriptions.AsNoTracking().FirstOrDefaultAsync(y => y.Code.ToLower() == S(a, "code")!.ToLower(), ct) ?? throw new ArgumentException($"AOP code '{S(a, "code")}' does not exist.");
                await c.Mediator.Send(new UpdateAopDescriptionCommand(x.Id, S(a, "new_code") ?? x.Code, S(a, "description") ?? x.Description, B(a, "is_active") ?? x.IsActive), ct);
                return $"AOP code '{x.Code}'" + Changes(Ch("code", x.Code, S(a, "new_code")), Ch("description", x.Description, S(a, "description")), Ch("active", x.IsActive, B(a, "is_active")));
            }, SharedMaster: true),
        new("update_design_type", "Change a design type: code = the current code; new_code, description, is_active, requires_ground_floor are optional changes.", 3, [PermissionKeys.Masters.Edit],
            [Code, new("new_code", "string"), Desc, new("is_active", "boolean"), new("requires_ground_floor", "boolean")], "update", "Updated",
            async (c, a, ct) =>
            {
                var x = await c.Db.DesignTypes.AsNoTracking().FirstOrDefaultAsync(y => y.Code.ToLower() == S(a, "code")!.ToLower(), ct) ?? throw new ArgumentException($"Design type '{S(a, "code")}' does not exist.");
                await c.Mediator.Send(new UpdateDesignTypeCommand(x.Id, S(a, "new_code") ?? x.Code, S(a, "description") ?? x.Description, B(a, "is_active") ?? x.IsActive, B(a, "requires_ground_floor") ?? x.RequiresGroundFloor), ct);
                return $"design type '{x.Code}'" + Changes(Ch("code", x.Code, S(a, "new_code")), Ch("description", x.Description, S(a, "description")), Ch("active", x.IsActive, B(a, "is_active")), Ch("ground floor", x.RequiresGroundFloor, B(a, "requires_ground_floor")));
            }, SharedMaster: true),
        new("update_material", "Change a material: material_number identifies it; give ONLY the fields that change.", 3, [PermissionKeys.Masters.Edit], MaterialFields(create: false), "update", "Updated", UpdateMaterialAsync),

        // ---- more master data (geography, plant, zone and location setup) ----
        new("create_region", "Create a region.", 0, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), Desc], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateRegionCommand(S(a, "code")!, S(a, "name")!, S(a, "description")), ct); return $"region '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_state", "Create a state inside a region (region_code = its code).", 1, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), new("region_code", "string", "", true)], "create", "Created",
            async (c, a, ct) =>
            {
                var region = await c.Db.Regions.AsNoTracking().Where(r => r.Code.ToLower() == S(a, "region_code")!.ToLower()).Select(r => (int?)r.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"Region '{S(a, "region_code")}' does not exist (create it in the same plan).");
                await c.Mediator.Send(new CreateStateCommand(S(a, "code")!, S(a, "name")!, region), ct);
                return $"state '{S(a, "code")}' in {S(a, "region_code")}";
            }, SharedMaster: true),
        new("create_city", "Create a city inside a state (state_code = its code).", 2, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), new("state_code", "string", "", true)], "create", "Created",
            async (c, a, ct) =>
            {
                var state = await c.Db.States.AsNoTracking().Where(r => r.Code.ToLower() == S(a, "state_code")!.ToLower()).Select(r => (int?)r.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"State '{S(a, "state_code")}' does not exist (create it in the same plan).");
                await c.Mediator.Send(new CreateCityCommand(S(a, "code")!, S(a, "name")!, state), ct);
                return $"city '{S(a, "code")}' in {S(a, "state_code")}";
            }, SharedMaster: true),
        new("create_plant_type", "Create a plant type.", 0, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreatePlantTypeCommand(S(a, "code")!, S(a, "name")!, (int)(L(a, "sort_order") ?? 0)), ct); return $"plant type '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_plant", "Create a plant (plant_type_code optional).", 1, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), new("plant_type_code", "string"), Desc], "create", "Created",
            async (c, a, ct) =>
            {
                int? typeId = null;
                if (S(a, "plant_type_code") is { } tc)
                    typeId = await c.Db.PlantTypes.AsNoTracking().Where(r => r.Code.ToLower() == tc.ToLower()).Select(r => (int?)r.Id).FirstOrDefaultAsync(ct)
                        ?? throw new ArgumentException($"Plant type '{tc}' does not exist (create it in the same plan).");
                await c.Mediator.Send(new CreatePlantCommand(S(a, "code")!, S(a, "name")!, typeId, S(a, "description")), ct);
                return $"plant '{S(a, "code")}'";
            }, SharedMaster: true),
        new("create_warehouse_category", "Create a warehouse category.", 0, [PermissionKeys.Masters.Create], [Code, new("name", "string", "", true), Desc], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateWarehouseCategoryCommand(S(a, "code")!, S(a, "name")!, S(a, "description")), ct); return $"warehouse category '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_zone_type", "Create a zone type.", 0, [PermissionKeys.Masters.Create], [Code, new("display_name", "string", "", true), Desc, new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateZoneTypeCommand(S(a, "code")!, S(a, "display_name")!, S(a, "description"), (int)(L(a, "sort_order") ?? 0)), ct); return $"zone type '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_location_type", "Create a location type.", 0, [PermissionKeys.Masters.Create], [Code, new("display_name", "string", "", true), Desc, new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateLocationTypeCommand(S(a, "code")!, S(a, "display_name")!, S(a, "description"), (int)(L(a, "sort_order") ?? 0)), ct); return $"location type '{S(a, "code")}'"; }, SharedMaster: true),
        new("create_location_subtype", "Create a location subtype.", 0, [PermissionKeys.Masters.Create], [Code, new("display_name", "string", "", true), Desc, new("sort_order", "integer", "", false, true)], "create", "Created",
            async (c, a, ct) => { await c.Mediator.Send(new CreateLocationSubtypeCommand(S(a, "code")!, S(a, "display_name")!, S(a, "description"), (int)(L(a, "sort_order") ?? 0)), ct); return $"location subtype '{S(a, "code")}'"; }, SharedMaster: true),

        // ---- stock documents people handle every day ----
        new("create_inward", "Record an inward (GRN) with PKM. lines = 'material:boxes:PKM' pairs separated by ; e.g. '40063613:100:NOV|2026;40063700:50:NOV|2026'. warehouse = code or name (optional if the user has one).", 5, [PermissionKeys.Inward.Create],
            [new("lines", "string", "material:boxes:PKM;material:boxes:PKM", true), new("warehouse", "string"), new("vehicle_number", "string"), new("lr_number", "string"), new("received_from", "string")], "create", "Created",
            async (c, a, ct) =>
            {
                var lines = Lines(S(a, "lines") ?? "", 3).Select(p => new SubmitInwardLine(Mat(p[0]), Qty(p[1]), p[2])).ToList();
                var r = await c.Mediator.Send(new SubmitInwardCommand(lines, await WarehouseAsync(c, S(a, "warehouse"), ct), S(a, "vehicle_number"), S(a, "lr_number"), S(a, "received_from")), ct);
                return $"inward {r.ReferenceNumber} ({r.Lines.Count} line(s), {r.Lines.Sum(l => l.AllocatedQuantityBoxes):0.##} of {r.Lines.Sum(l => l.RequestedQuantityBoxes):0.##} boxes placed)";
            }, ChangesStock: true),
        new("create_inward_no_pkm", "Record an inward (GRN) WITHOUT PKM. lines = 'material:boxes' pairs separated by ; e.g. '40063613:100;40063700:50'.", 5, [PermissionKeys.Inward.Create],
            [new("lines", "string", "material:boxes;material:boxes", true), new("warehouse", "string"), new("vehicle_number", "string"), new("lr_number", "string"), new("received_from", "string")], "create", "Created",
            async (c, a, ct) =>
            {
                var lines = Lines(S(a, "lines") ?? "", 2).Select(p => new SubmitInwardWithoutPkmLine(Mat(p[0]), Qty(p[1]))).ToList();
                var r = await c.Mediator.Send(new SubmitInwardWithoutPkmCommand(lines, await WarehouseAsync(c, S(a, "warehouse"), ct), S(a, "vehicle_number"), S(a, "lr_number"), S(a, "received_from")), ct);
                return $"inward {r.ReferenceNumber} (no PKM; {r.Lines.Count} line(s), {r.Lines.Sum(l => l.AllocatedQuantityBoxes):0.##} of {r.Lines.Sum(l => l.RequestedQuantityBoxes):0.##} boxes placed)";
            }, ChangesStock: true),
        new("create_pullout", "Create a pullout (outward) order: the system picks stock (oldest PKM first) and reserves it; it is saved as pending until confirmed (confirm_pullout). lines = 'material:boxes' pairs separated by ; e.g. '40063613:100;40063700:50'.", 5, [PermissionKeys.Pullout.Create],
            [new("lines", "string", "material:boxes;material:boxes", true), new("warehouse", "string"), new("destination", "string", "Where it goes, e.g. Nagpur (the Destination column)"), new("vehicle_number", "string", "Exactly as typed"), new("driver_number", "string"), new("transport_name", "string"), new("client_indent_number", "string", "Only a real client indent number, never a destination or vehicle")], "create", "Created",
            async (c, a, ct) =>
            {
                var destination = S(a, "destination");
                var lines = Lines(S(a, "lines") ?? "", 2).Select(p => new SubmitPulloutLine(Mat(p[0]), Qty(p[1]), PlantName: destination)).ToList();
                var vehicle = S(a, "vehicle_number"); var driver = S(a, "driver_number"); var transport = S(a, "transport_name");
                var header = vehicle is null && driver is null && transport is null ? null : new PulloutLoadingSheetFieldsDto(TransportName: transport, VehicleNumber: vehicle, DriverNumber: driver);
                var r = await c.Mediator.Send(new SubmitPulloutCommand(lines, HeaderFields: header, WarehouseId: await WarehouseAsync(c, S(a, "warehouse"), ct), ClientIndentNumber: S(a, "client_indent_number")), ct);
                return $"pullout {r.ReferenceNumber} ({r.Lines.Count} line(s), pending confirmation)";
            }),
        new("reject_inward", "REJECT an inward (GRN): it is withdrawn and cannot be reopened.", 6, [PermissionKeys.Inward.Reject],
            [new("reference", "string", "GRN reference", true), new("reason", "string", "Why it is rejected", true)], "reject", "Rejected",
            async (c, a, ct) =>
            {
                var id = await c.Db.InwardTransactions.AsNoTracking().Where(t => t.ReferenceNumber == S(a, "reference")!).Select(t => (int?)t.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"GRN '{S(a, "reference")}' was not found.");
                await c.Mediator.Send(new RejectInwardCommand(id, S(a, "reason")!), ct);
                return $"inward {S(a, "reference")} (reason: {S(a, "reason")})";
            }, ChangesStock: true, Destructive: true),
        new("reject_pullout", "REJECT a pullout (outward): its reserved or posted stock is released and it cannot be reopened.", 6, [PermissionKeys.Pullout.Reject],
            [new("reference", "string", "Pullout reference", true), new("reason", "string", "Why it is rejected", true)], "reject", "Rejected",
            async (c, a, ct) => { await c.Mediator.Send(new RejectPulloutCommand(S(a, "reference")!, S(a, "reason")!), ct); return $"pullout {S(a, "reference")} (reason: {S(a, "reason")})"; },
            ChangesStock: true, Destructive: true),
        new("approve_inventory_adjustment", "Approve a pending stock adjustment (find ids with the InventoryAdjustments report): the counted quantity becomes the stock.", 6, [PermissionKeys.Inventory.ApproveAdjustment],
            [new("adjustment_id", "integer", "", true), new("comment", "string")], "approve", "Approved",
            async (c, a, ct) => { await c.Mediator.Send(new ApproveInventoryAdjustmentCommand((int)L(a, "adjustment_id")!.Value, S(a, "comment")), ct); return $"adjustment #{L(a, "adjustment_id")}"; }, ChangesStock: true),
        new("reject_inventory_adjustment", "Reject a pending stock adjustment (a comment is required).", 6, [PermissionKeys.Inventory.ApproveAdjustment],
            [new("adjustment_id", "integer", "", true), new("comment", "string", "Why", true)], "reject", "Rejected",
            async (c, a, ct) => { await c.Mediator.Send(new RejectInventoryAdjustmentCommand((int)L(a, "adjustment_id")!.Value, S(a, "comment")!), ct); return $"adjustment #{L(a, "adjustment_id")}"; }, Destructive: true),
        new("cancel_inventory_adjustment", "Cancel the user's own pending stock adjustment.", 6, [PermissionKeys.Inventory.Adjust],
            [new("adjustment_id", "integer", "", true)], "cancel", "Cancelled",
            async (c, a, ct) => { await c.Mediator.Send(new CancelInventoryAdjustmentCommand((int)L(a, "adjustment_id")!.Value), ct); return $"adjustment #{L(a, "adjustment_id")}"; }),
        new("change_putaway_location", "Change where one inward put-away will be stored: the GRN, material and CURRENT location identify it; new_location_code is the new place.", 5, [PermissionKeys.Inward.Edit],
            [new("grn_reference", "string", "", true), new("material_number", "integer", "", true), new("current_location_code", "string", "", true), new("new_location_code", "string", "", true),
             new("reason", "string")], "change", "Changed",
            async (c, a, ct) =>
            {
                var gr = S(a, "grn_reference")!; var number = L(a, "material_number")!.Value; var from = S(a, "current_location_code")!; var to = S(a, "new_location_code")!;
                var putaways = await c.Db.InwardPutaways.AsNoTracking().Where(p => !p.IsConfirmed && p.InwardTransactionLine.InwardTransaction.ReferenceNumber == gr
                    && p.InwardTransactionLine.Material.MaterialNumber == number && p.PalletPosition.LocationCode == from).Select(p => p.Id).ToListAsync(ct);
                if (putaways.Count != 1) throw new ArgumentException(putaways.Count == 0
                    ? $"No unconfirmed put-away of material {number} at {from} on {gr}."
                    : $"{putaways.Count} put-aways match - ask the user which one.");
                var target = await c.Db.PalletPositions.AsNoTracking().Where(p => p.LocationCode == to).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"Location '{to}' does not exist.");
                await c.Mediator.Send(new ChangeInwardPutawayLocationCommand(putaways[0], target, S(a, "reason")), ct);
                return $"put-away of {number} on {gr}: {from} -> {to}";
            }, ChangesStock: true),
        new("move_stock", "Move stock between two locations (inventory movement): material, PKM (yyyyMM), from and to location, boxes, and a reason (find_master_data movement_reason).", 5, [PermissionKeys.Inventory.Move],
            [new("material_number", "integer", "", true), new("pkm", "integer", "Manufacturing month yyyyMM", true), new("from_location", "string", "", true), new("to_location", "string", "", true),
             new("quantity_boxes", "integer", "", true), new("reason_code", "string", "Code from find_master_data (movement_reason)", true)], "move", "Moved",
            async (c, a, ct) =>
            {
                var number = L(a, "material_number")!.Value; var from = S(a, "from_location")!; var to = S(a, "to_location")!;
                var materialId = await c.Db.Materials.AsNoTracking().Where(m => m.MaterialNumber == number).Select(m => (int?)m.Id).FirstOrDefaultAsync(ct) ?? throw new ArgumentException($"Material {number} does not exist.");
                var src = await c.Db.PalletPositions.AsNoTracking().Where(p => p.LocationCode == from).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct) ?? throw new ArgumentException($"Location '{from}' does not exist.");
                var dst = await c.Db.PalletPositions.AsNoTracking().Where(p => p.LocationCode == to).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct) ?? throw new ArgumentException($"Location '{to}' does not exist.");
                var reason = await c.Db.MovementReasons.AsNoTracking().Where(r => r.IsActive && r.Code.ToLower() == S(a, "reason_code")!.ToLower()).Select(r => (int?)r.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"Movement reason '{S(a, "reason_code")}' was not found. Use find_master_data (movement_reason).");
                await c.Mediator.Send(new ConfirmInventoryMovementCommand([new InventoryMovementLineInput(materialId, (int)L(a, "pkm")!.Value, src, dst, L(a, "quantity_boxes")!.Value)], reason), ct);
                return $"{L(a, "quantity_boxes")} box(es) of material {number} (PKM {L(a, "pkm")}) from {from} to {to}";
            }, ChangesStock: true),

        // ---- assignments and scheduling ----
        new("set_picker_brands", "REPLACE the list of brands a picker works on (picker = their email; brand_codes = comma-separated brand codes, all of them - not only additions).", 5, [PermissionKeys.Pullout.AssignBrandPickers],
            [new("picker", "string", "Picker's email address", true), new("brand_codes", "string", "Comma-separated brand codes", true)], "set", "Set",
            async (c, a, ct) =>
            {
                var users = c.Users ?? throw new ArgumentException("User lookup is not available here.");
                var email = S(a, "picker")!;
                var picker = (await users.ListUsersAsync(ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase) || u.FullName.Equals(email, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"No user '{email}' was found.");
                var wanted = S(a, "brand_codes")!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var brands = await c.Db.Brands.AsNoTracking().Where(b => b.IsActive).Select(b => new { b.Id, b.Code }).ToListAsync(ct);
                var ids = new List<int>();
                foreach (var code in wanted)
                    ids.Add(brands.FirstOrDefault(b => b.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Id ?? throw new ArgumentException($"Brand '{code}' was not found among the active ones."));
                await c.Mediator.Send(new SetPickerBrandsCommand(picker.UserId, ids), ct);
                return $"brands of {picker.FullName}: {string.Join(", ", wanted)} (replaces the previous list)";
            }),
        new("schedule_cycle_count", "Schedule a cycle count: warehouse, racks (comma-separated rack codes), from and to (date-time in ORGANIZATION time, e.g. 2026-12-05 09:00; for the next 10 minutes use the current time from the message). A cycle count FREEZES inward and pullout for those racks while it runs.", 5, [PermissionKeys.CycleCount.Schedule],
            [new("warehouse", "string", "Code or name", true), new("racks", "string", "Comma-separated rack codes", true), new("from", "string", "yyyy-MM-dd HH:mm", true), new("to", "string", "yyyy-MM-dd HH:mm", true), new("remarks", "string"),
             new("acknowledge_warnings", "boolean", "true only AFTER the portal listed warnings (overlaps, freezes) and the user agreed to go ahead"),
             new("release_freeze_at_end", "boolean", "true to lift the inward / pullout freeze automatically when the schedule ends")], "schedule", "Scheduled",
            async (c, a, ct) =>
            {
                var zone = c.Zone?.Zone ?? TimeZoneInfo.Utc;
                DateTimeOffset At(string key)
                {
                    if (!DateTime.TryParse(S(a, key), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) throw new ArgumentException($"'{key}' must look like 2026-12-05 09:00.");
                    return new DateTimeOffset(local, zone.GetUtcOffset(local));
                }

                var racks = S(a, "racks")!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var batch = await c.Mediator.Send(new ScheduleCycleCountCommand(await WarehouseAsync(c, S(a, "warehouse"), ct), At("from"), At("to"), racks, S(a, "remarks"),
                    B(a, "acknowledge_warnings") ?? false, B(a, "release_freeze_at_end") ?? false), ct);
                return $"cycle count {batch.BatchNumber} for racks {string.Join(", ", racks)} ({TimeZoneInfo.ConvertTime(batch.ScheduleFrom, zone):dd MMM HH:mm} to {TimeZoneInfo.ConvertTime(batch.ScheduleTo, zone):dd MMM HH:mm})";
            }),
        new("close_cycle_count", "CLOSE a cycle count (find the batch number with the CycleCountBatches report): the count ends and the inward / pullout freeze on its racks is lifted.", 6, [PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "e.g. CC-20261202-000001", true), new("reason", "string", "Why it is closed", true)], "close", "Closed",
            async (c, a, ct) => { var b = await CountBatchAsync(c, a, ct); await c.Mediator.Send(new CloseCycleCountCommand(b.Id, S(a, "reason")), ct); return $"cycle count {b.BatchNumber}"; },
            Destructive: true),
        new("partially_close_cycle_count", "Partially close a started cycle count: racks already counted are kept, the rest are dropped from it.", 6, [PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "", true), new("reason", "string", "Why", true)], "close", "Partially closed",
            async (c, a, ct) => { var b = await CountBatchAsync(c, a, ct); await c.Mediator.Send(new PartiallyCloseCycleCountCommand(b.Id, S(a, "reason")!), ct); return $"cycle count {b.BatchNumber} (reason: {S(a, "reason")})"; },
            Destructive: true),
        new("drop_cycle_count", "DROP (cancel) a cycle count that has not been completed.", 6, [PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "", true), new("reason", "string", "Why", true)], "drop", "Dropped",
            async (c, a, ct) => { var b = await CountBatchAsync(c, a, ct); await c.Mediator.Send(new DropCycleCountCommand(b.Id, S(a, "reason")!), ct); return $"cycle count {b.BatchNumber} (reason: {S(a, "reason")})"; },
            Destructive: true),
        new("extend_cycle_count", "Extend a cycle count's end time (organization time).", 6, [PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "", true), new("new_end", "string", "yyyy-MM-dd HH:mm", true), new("reason", "string", "Why", true)], "extend", "Extended",
            async (c, a, ct) =>
            {
                var b = await CountBatchAsync(c, a, ct);
                await c.Mediator.Send(new ExtendCycleCountCommand(b.Id, OrgTime(c, a, "new_end"), S(a, "reason")!), ct);
                return $"cycle count {b.BatchNumber} now ends {S(a, "new_end")}";
            }),
        new("shorten_cycle_count", "Bring a cycle count's end time forward (organization time).", 6, [PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "", true), new("new_end", "string", "yyyy-MM-dd HH:mm", true), new("reason", "string", "Why", true),
             new("acknowledge_incomplete", "boolean", "true only after the portal said racks are still incomplete and the user agreed")], "shorten", "Shortened",
            async (c, a, ct) =>
            {
                var b = await CountBatchAsync(c, a, ct);
                await c.Mediator.Send(new ReduceCycleCountCommand(b.Id, OrgTime(c, a, "new_end"), S(a, "reason")!, B(a, "acknowledge_incomplete") ?? false), ct);
                return $"cycle count {b.BatchNumber} now ends {S(a, "new_end")}";
            }),
        new("start_cycle_count", "Start a scheduled cycle count now.", 6, [PermissionKeys.CycleCount.Perform, PermissionKeys.CycleCount.ManageSchedule],
            [new("batch_number", "string", "", true)], "start", "Started",
            async (c, a, ct) => { var b = await CountBatchAsync(c, a, ct); await c.Mediator.Send(new StartCycleCountCommand(b.Id), ct); return $"cycle count {b.BatchNumber}"; }),
        new("create_aop_location_preference", "Give an AOP code a preferred stretch of locations: aop_code, from_location and to_location (location codes, the range is inclusive).", 3, [PermissionKeys.Masters.Create],
            [new("aop_code", "string", "", true), new("from_location", "string", "", true), new("to_location", "string", "", true)], "create", "Created",
            async (c, a, ct) =>
            {
                var aop = await c.Db.AopDescriptions.AsNoTracking().Where(x => x.IsActive && x.Code.ToLower() == S(a, "aop_code")!.ToLower()).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"AOP code '{S(a, "aop_code")}' was not found among the active ones.");
                async Task<int> Loc(string key) => await c.Db.PalletPositions.AsNoTracking().Where(p => p.LocationCode == S(a, key)!).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct)
                    ?? throw new ArgumentException($"Location '{S(a, key)}' does not exist.");
                await c.Mediator.Send(new CreateAopDescriptionLocationPreferenceCommand(aop, await Loc("from_location"), await Loc("to_location")), ct);
                return $"location preference for AOP {S(a, "aop_code")}: {S(a, "from_location")} to {S(a, "to_location")}";
            }, SharedMaster: true),

        // ---- fix a failed inward row ----
        new("fix_inward_line", "Fix one row of an inward upload that could not be put away (find ids with the InwardUnsavedLines report): the corrected material and quantity are placed on the same GRN.", 4,
            [PermissionKeys.Inward.Create, PermissionKeys.Inward.Edit],
            [new("grn_reference", "string", "The GRN reference", true), new("unsaved_line_id", "integer", "Id from InwardUnsavedLines", true), new("material_number", "integer", "Corrected material number", true),
             new("quantity_boxes", "number", "Whole boxes", true), new("mfg_month", "string", "PKM like 2026-11 or NOV|2026, if the GRN needs one")], "fix", "Fixed",
            async (c, a, ct) =>
            {
                var r = await c.Mediator.Send(new FixInwardUnsavedLineCommand((int)L(a, "unsaved_line_id")!.Value, L(a, "material_number")!.Value, D(a, "quantity_boxes"), S(a, "mfg_month")), ct);
                if (!r.ReferenceNumber.Equals(S(a, "grn_reference"), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Line {L(a, "unsaved_line_id")} belongs to {r.ReferenceNumber}, not {S(a, "grn_reference")}.");
                return $"row {L(a, "unsaved_line_id")} on {r.ReferenceNumber}: material {L(a, "material_number")}, {r.PlacedBoxes:0.##} box(es) placed";
            }, ChangesStock: true),

        // ---- proactive: scheduled reports (run as the user, with their own permissions) ----
        new("schedule_report", "Schedule a report to run automatically for the user: report = a name from the run_report list, days = daily | weekdays | weekends | mon,wed,fri, time = HH:mm (organization time). The results appear in Scheduled reports and as a notification.", 6,
            [PermissionKeys.Ai.Chat],
            [new("title", "string", "A short name", true), new("report", "string", "Report name from run_report", true), new("days", "string", "daily | weekdays | weekends | mon,wed,fri", true),
             new("time", "string", "e.g. 08:00 or 5pm", true), new("search", "string", "Optional search text for the report"), new("range_days", "integer", "Optional: only the last N days at each run")],
            "schedule", "Scheduled", ScheduleReportAsync),
        new("cancel_scheduled_report", "Stop and remove one of the user's scheduled reports by its title.", 6, [PermissionKeys.Ai.Chat],
            [new("title", "string", "Title of the scheduled report", true)], "cancel", "Cancelled",
            async (c, a, ct) =>
            {
                var user = c.User?.UserId ?? throw new ArgumentException("No signed-in user.");
                var title = S(a, "title")!;
                var report = await c.Db.AiScheduledReports.FirstOrDefaultAsync(x => x.UserId == user && x.Title.ToLower() == title.ToLower(), ct)
                    ?? throw new ArgumentException($"You have no scheduled report called '{title}'.");
                c.Db.AiScheduledRuns.RemoveRange(c.Db.AiScheduledRuns.Where(r => r.AiScheduledReportId == report.Id));
                c.Db.AiScheduledReports.Remove(report);
                await c.Db.SaveChangesAsync(ct);
                return $"scheduled report '{report.Title}'";
            }),

        // ---- stock workflows (supervisors) ----
        new("add_stock_record", "ADD stock that is not on record: boxes of one material at one location with its PKM (the Inventory 'add stock record' screen). The boxes are ADDED to what the location already holds of that material and PKM; nothing is replaced. Use it when a count-based adjustment is impossible because that material/PKM has no stock at the location yet.", 5, [PermissionKeys.Inventory.Import],
            [new("location_code", "string", "e.g. I-07-01", true), new("material_number", "integer", "", true), new("pkm", "string", "Manufacturing month, e.g. NOV|2026 or 202611", true), new("boxes", "integer", "Boxes to add", true)], "add", "Added",
            async (c, a, ct) =>
            {
                var mfg = S(a, "pkm")!.Trim();
                // Accept 202611 as well as NOV|2026.
                if (mfg.Length == 6 && int.TryParse(mfg, out var yyyymm) && yyyymm % 100 is >= 1 and <= 12)
                    mfg = $"{System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(yyyymm % 100).ToUpperInvariant()}|{yyyymm / 100}";
                var r = await c.Mediator.Send(new GodrejWMS.Application.Features.StockMaster.Commands.AddStockRecordCommand(L(a, "material_number")!.Value, S(a, "location_code")!, mfg, L(a, "boxes")!.Value), ct);
                return $"stock record at {r.LocationCode}: material {r.MaterialNumber}, PKM {r.MfgMonthLabel}, +{r.AddedBoxes:0.##} boxes (now {r.NewQuantityBoxes:0.##})" + (r.Warning is null ? "" : $" - {r.Warning}");
            }, ChangesStock: true),
        new("submit_inventory_adjustment", "Submit a stock adjustment for ONE existing stock record (the Inventory adjustment screen): the location (plus material and PKM when it holds several) identifies the record on the system, counted_quantity is what was physically found. The screen also lets the person correct what the boxes really are: correct_material_number (physically found SKU), correct_pkm (right PKM) and correct_stock_type (good/damage); give only what differs, and leave counted_quantity out to keep the current boxes. If the user names a DIFFERENT material or PKM than the record at that location and a quantity, that is this kind of correction: do it in ONE step (system record -> what was physically found), never as two adjustments and never by saying it cannot be done. The portal's own approval rules apply.", 5,
            [PermissionKeys.Inventory.Adjust],
            [new("location_code", "string", "e.g. A-01-01", true),
             new("material_number", "integer", "The material the SYSTEM has at that location - leave out when the location holds a single stock record"),
             new("pkm", "integer", "The PKM the system has, yyyyMM - needed when the location holds several records of that material"),
             new("counted_quantity", "integer", "Boxes physically found (0 allowed). Leave out when only the SKU / PKM / stock type is corrected: the current quantity is kept.", false, true),
             new("correct_material_number", "integer", "The material physically found, when the system record has the wrong SKU"),
             new("correct_pkm", "integer", "The RIGHT manufacturing month yyyyMM, when the PKM on record is wrong"),
             new("correct_stock_type", "string", "good or damage - only when the boxes are of a different stock type than the record"),
             new("reason_code", "string", "Use find_master_data (adjustment_reason)", true), new("reason_text", "string")], "submit", "Submitted",
            async (c, a, ct) =>
            {
                var location = S(a, "location_code")!;
                var number = L(a, "material_number");
                var pkm = (int?)L(a, "pkm");
                var batches = await c.Db.StockBatches.AsNoTracking()
                    .Where(b => b.PalletPosition.LocationCode == location && (number == null || b.Material.MaterialNumber == number) && (pkm == null || b.MfgMonth == pkm))
                    .Select(b => new { b.Id, b.QuantityBoxes, b.MfgMonth, Material = b.Material.MaterialNumber }).ToListAsync(ct);
                if (batches.Count == 0) throw new ArgumentException($"No stock record at {location}" + (number is null ? "" : $" for material {number}") + (pkm is null ? "." : $" and PKM {pkm}."));
                if (batches.Count > 1) throw new ArgumentException($"{location} holds {batches.Count} stock records ({string.Join("; ", batches.Select(b => $"{b.Material} PKM {b.MfgMonth}"))}) - ask which one the system has wrong.");
                var batch = batches[0];

                var correctPkm = (int?)L(a, "correct_pkm");
                var correctMaterial = L(a, "correct_material_number");
                var typeText = S(a, "correct_stock_type")?.Trim().ToLowerInvariant();
                int? correctType = typeText switch { null or "" => null, "good" => GodrejWMS.Domain.Entities.LocationSubtypeIds.Good, "damage" or "damaged" => GodrejWMS.Domain.Entities.LocationSubtypeIds.Damage, _ => throw new ArgumentException("correct_stock_type must be good or damage.") };
                if (L(a, "counted_quantity") is null && correctPkm is null && correctMaterial is null && correctType is null)
                    throw new ArgumentException("Give counted_quantity, or correct_material_number / correct_pkm / correct_stock_type to fix what the record says.");
                if (correctPkm is not null && correctPkm == batch.MfgMonth) correctPkm = null;
                if (correctMaterial is not null && correctMaterial == batch.Material) correctMaterial = null;
                int? physicalMaterialId = null;
                if (correctMaterial is not null)
                {
                    physicalMaterialId = await c.Db.Materials.AsNoTracking().Where(m => m.MaterialNumber == correctMaterial).Select(m => (int?)m.Id).FirstOrDefaultAsync(ct)
                        ?? throw new ArgumentException($"Material {correctMaterial} was not found in the Material Master.");
                }

                // Fixing only SKU / PKM / type keeps the boxes that are there now.
                var counted = L(a, "counted_quantity") is { } q ? (int)q : (int)Math.Round(batch.QuantityBoxes);
                await c.Mediator.Send(new SubmitInventoryAdjustmentCommand(batch.Id, counted, S(a, "reason_code")!, S(a, "reason_text"),
                    PhysicalMaterialId: physicalMaterialId, PhysicalMfgMonth: correctPkm, PhysicalStockSubtypeId: correctType), ct);
                var found = new List<string>();
                if (correctMaterial is not null) found.Add($"material {batch.Material} -> {correctMaterial}");
                if (correctPkm is not null) found.Add($"PKM {batch.MfgMonth} -> {correctPkm}");
                if (correctType is not null) found.Add($"stock type -> {typeText}");
                return $"adjustment at {location}: material {batch.Material}, PKM {batch.MfgMonth}: system {batch.QuantityBoxes:0.##} -> {counted} boxes"
                    + (found.Count > 0 ? " (" + string.Join(", ", found) + ")" : "") + $" ({S(a, "reason_code")})";
            }, ChangesStock: true),
        new("confirm_inward_putaway", "Confirm the put-away of an inward (GRN) - this posts the stock to its locations.", 5, [PermissionKeys.Inward.Confirm],
            [new("reference", "string", "GRN reference", true)], "confirm", "Confirmed",
            async (c, a, ct) =>
            {
                var r = await c.Mediator.Send(new ConfirmInwardPutawayCommand(S(a, "reference")!), ct);
                return $"put-away of {r.ReferenceNumber} ({r.Lines.Count} line(s), {r.Lines.Sum(l => l.AllocatedQuantityBoxes):0.##} boxes)";
            }, ChangesStock: true),
        new("confirm_pullout", "Confirm a pullout (outward) - this deducts the stock from its locations.", 5, [PermissionKeys.Pullout.Confirm],
            [new("reference", "string", "Pullout reference", true)], "confirm", "Confirmed",
            async (c, a, ct) =>
            {
                var r = await c.Mediator.Send(new ConfirmPulloutCommand(S(a, "reference")!), ct);
                return $"pullout {r.ReferenceNumber} ({r.Lines.Count} line(s))";
            }, ChangesStock: true),
    ];

    public static AiStepDef? Find(string? type) => All.FirstOrDefault(d => d.Type == type);

    /// <summary>Missing or blank required values. A required number must be given and above zero unless the field allows zero - so a model that
    /// fills unknown numbers with 0 can never slip a default into real data.</summary>
    public static List<string> Missing(AiStepDef def, JsonElement args)
    {
        var missing = new List<string>();
        foreach (var f in def.Fields.Where(f => f.Required))
        {
            var ok = f.Type switch
            {
                "string" => S(args, f.Name) is not null,
                "boolean" => B(args, f.Name) is not null,
                "integer" => f.AllowZero ? L(args, f.Name) is not null : L(args, f.Name) is > 0,
                _ => args.TryGetProperty(f.Name, out var v) && v.ValueKind == JsonValueKind.Number && (f.AllowZero || (v.TryGetDecimal(out var d) && d > 0)),
            };
            if (!ok) missing.Add(f.Name);
        }

        return missing;
    }

    // ---- helpers for document steps ----
    private static long Mat(string text) => long.TryParse(text.Trim(), out var n) && n > 0 ? n : throw new ArgumentException($"'{text}' is not a material number.");

    private static decimal Qty(string text) => decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var q) && q > 0 && q == decimal.Truncate(q)
        ? q : throw new ArgumentException($"'{text}' is not a whole number of boxes above zero.");

    /// <summary>"a:b:c;a:b:c" (or one per line) into rows of exactly <paramref name="parts"/> trimmed pieces; at most 50 rows.</summary>
    private static List<string[]> Lines(string text, int parts)
    {
        var rows = text.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(':', StringSplitOptions.TrimEntries)).ToList();
        if (rows.Count is 0 or > 50) throw new ArgumentException("lines must have 1 to 50 entries.");
        var bad = rows.FirstOrDefault(r => r.Length != parts || r.Any(string.IsNullOrWhiteSpace));
        if (bad is not null) throw new ArgumentException($"Each line must look like {(parts == 3 ? "material:boxes:PKM" : "material:boxes")} - got '{string.Join(":", bad)}'.");
        return rows;
    }

    /// <summary>The warehouse named by the user (code, name or id), or their only one. Only warehouses this user can access are visible.</summary>
    private static async Task<int> WarehouseAsync(AiStepContext c, string? text, CancellationToken ct)
    {
        var mine = await c.Db.Warehouses.AsNoTracking().Select(w => new { w.Id, w.Code, w.Name }).ToListAsync(ct);
        string Mine() => string.Join(", ", mine.Select(w => $"{w.Code} ({w.Name})"));
        if (text is not null)
        {
            var match = mine.FirstOrDefault(w => w.Code.Equals(text, StringComparison.OrdinalIgnoreCase) || w.Name.Equals(text, StringComparison.OrdinalIgnoreCase) || w.Id.ToString() == text)
                ?? throw new ArgumentException($"Warehouse '{text}' was not found among yours: {Mine()}.");
            return match.Id;
        }

        return mine.Count == 1 ? mine[0].Id : throw new ArgumentException($"Which warehouse? Yours: {Mine()}.");
    }

    // ---- material helpers ----
    private static List<AiStepField> MaterialFields(bool create) =>
    [
        new("material_number", "integer", "Material number", true), new("description", "string", "", create),
        new("brand_code", "string", "", create), new("aop_code", "string", "", create), new("design_type", "string", "Design type code", create),
        new("characteristic_value", "string"), new("pack_size", "integer", "Pieces per box", create),
        new("mrp_price", "number", "", create, true), new("length_mm", "number", "", create), new("width_mm", "number", "", create), new("height_mm", "number", "", create),
        new("net_weight_kg", "number", "", create, true), new("gross_weight_kg", "number", "", create), new("pallet_capacity_boxes", "integer", "Boxes per pallet", create),
        new("movement_type_code", "string", "", create), new("season_code", "string", "", create), new("is_active", "boolean"),
    ];

    private static async Task<string> CreateMaterialAsync(AiStepContext c, JsonElement a, CancellationToken ct)
    {
        var (brandId, aopId, movementId, seasonId) = await ResolveAsync(c.Db, S(a, "brand_code")!, S(a, "aop_code")!, S(a, "movement_type_code")!, S(a, "season_code")!, ct);
        await c.Mediator.Send(new CreateMaterialCommand(L(a, "material_number")!.Value, S(a, "description")!, brandId, aopId, S(a, "design_type")!, S(a, "characteristic_value"),
            (int)L(a, "pack_size")!.Value, D(a, "mrp_price"), D(a, "length_mm"), D(a, "width_mm"), D(a, "height_mm"), D(a, "net_weight_kg"), D(a, "gross_weight_kg"),
            (int)L(a, "pallet_capacity_boxes")!.Value, movementId, seasonId), ct);
        return $"material {L(a, "material_number")} - {S(a, "description")}";
    }

    private const int MaxSchedulesPerUser = 10;

    private static async Task<string> ScheduleReportAsync(AiStepContext c, JsonElement a, CancellationToken ct)
    {
        if (c.Permissions is null || c.User?.UserId is not { } userId || c.Clock is null || c.Zone is null) throw new ArgumentException("Scheduling is not available here.");
        var allowed = await AiReportRunner.AllowedTargetsAsync(c.Permissions, ct);
        var target = allowed.FirstOrDefault(t => t.Name.Equals(S(a, "report"), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"The report '{S(a, "report")}' is not available to you.");
        var days = AiSchedule.ParseDays(S(a, "days")) ?? throw new ArgumentException("days must be daily, weekdays, weekends or a list like mon,wed,fri.");
        var time = AiSchedule.ParseTime(S(a, "time")) ?? throw new ArgumentException("time must look like 08:00 or 5pm.");
        var range = (int?)L(a, "range_days");
        if (range is <= 0 or > 366) throw new ArgumentException("range_days must be between 1 and 366.");
        if (await c.Db.AiScheduledReports.CountAsync(x => x.UserId == userId && x.IsActive, ct) >= MaxSchedulesPerUser)
            throw new ArgumentException($"You already have {MaxSchedulesPerUser} active scheduled reports. Cancel one first.");
        var title = S(a, "title")!;
        if (await c.Db.AiScheduledReports.AnyAsync(x => x.UserId == userId && x.Title.ToLower() == title.ToLower(), ct))
            throw new ArgumentException($"You already have a scheduled report called '{title}'.");

        var now = c.Clock.UtcNow;
        var next = AiSchedule.NextRun(now, days, time, c.Zone.Zone);
        c.Db.AiScheduledReports.Add(new Domain.Entities.AiScheduledReport
        {
            UserId = userId, UserName = c.User.UserName, Title = title.Length > 120 ? title[..120] : title, Target = target.Name, Search = S(a, "search"), RangeDays = range,
            DaysMask = days, TimeMinutes = time, IsActive = true, CreatedAt = now, NextRunAt = next,
        });
        await c.Db.SaveChangesAsync(ct);
        return $"report '{title}' ({target.Name}) {AiSchedule.DescribeDays(days)} at {AiSchedule.DescribeTime(time)}, first run {TimeZoneInfo.ConvertTime(next, c.Zone.Zone):ddd dd MMM HH:mm}";
    }

    private static async Task<string> UpdateMaterialAsync(AiStepContext c, JsonElement a, CancellationToken ct)
    {
        var number = L(a, "material_number")!.Value;
        var m = await c.Db.Materials.AsNoTracking().FirstOrDefaultAsync(x => x.MaterialNumber == number, ct) ?? throw new ArgumentException($"Material {number} does not exist.");
        var brandId = S(a, "brand_code") is { } bc ? (await ResolveAsync(c.Db, bc, null, null, null, ct)).Brand : m.BrandId ?? 0;
        var aopId = S(a, "aop_code") is { } ac ? (await ResolveAsync(c.Db, null, ac, null, null, ct)).Aop : m.AopDescriptionId ?? 0;
        var movementId = S(a, "movement_type_code") is { } mc ? (await ResolveAsync(c.Db, null, null, mc, null, ct)).Movement : m.MovementTypeId;
        var seasonId = S(a, "season_code") is { } sc ? (await ResolveAsync(c.Db, null, null, null, sc, ct)).Season : m.SeasonId;
        decimal Num(string key, decimal current) => a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : current;

        await c.Mediator.Send(new UpdateMaterialCommand(m.Id, m.MaterialNumber, S(a, "description") ?? m.Description, brandId, aopId, S(a, "design_type") ?? m.DesignType,
            S(a, "characteristic_value") ?? m.CharacteristicValue, (int)(L(a, "pack_size") ?? m.PackSize), Num("mrp_price", m.MrpPrice), Num("length_mm", m.LengthMm),
            Num("width_mm", m.WidthMm), Num("height_mm", m.HeightMm), Num("net_weight_kg", m.NetWeightKg), Num("gross_weight_kg", m.GrossWeightKg),
            (int)(L(a, "pallet_capacity_boxes") ?? m.PalletCapacityBoxes), movementId, seasonId, B(a, "is_active") ?? m.IsActive, m.PreferredZoneTypeId, m.RequirePreferredZone), ct);

        return $"material {number}" + Changes(
            Ch("description", m.Description, S(a, "description")), Ch("MRP", m.MrpPrice, a.TryGetProperty("mrp_price", out _) ? Num("mrp_price", m.MrpPrice) : null),
            Ch("pack size", m.PackSize, L(a, "pack_size")), Ch("length", m.LengthMm, a.TryGetProperty("length_mm", out _) ? Num("length_mm", m.LengthMm) : null),
            Ch("width", m.WidthMm, a.TryGetProperty("width_mm", out _) ? Num("width_mm", m.WidthMm) : null), Ch("height", m.HeightMm, a.TryGetProperty("height_mm", out _) ? Num("height_mm", m.HeightMm) : null),
            Ch("net weight", m.NetWeightKg, a.TryGetProperty("net_weight_kg", out _) ? Num("net_weight_kg", m.NetWeightKg) : null),
            Ch("gross weight", m.GrossWeightKg, a.TryGetProperty("gross_weight_kg", out _) ? Num("gross_weight_kg", m.GrossWeightKg) : null),
            Ch("boxes per pallet", m.PalletCapacityBoxes, L(a, "pallet_capacity_boxes")), Ch("design type", m.DesignType, S(a, "design_type")),
            S(a, "brand_code") is { } b2 ? $"brand -> {b2}" : null, S(a, "aop_code") is { } a2 ? $"AOP -> {a2}" : null,
            S(a, "movement_type_code") is { } m2 ? $"movement type -> {m2}" : null, S(a, "season_code") is { } s2 ? $"season -> {s2}" : null, Ch("active", m.IsActive, B(a, "is_active")));
    }

    private static async Task<(int Brand, int Aop, int Movement, int Season)> ResolveAsync(IApplicationDbContext db, string? brand, string? aop, string? movement, string? season, CancellationToken ct)
    {
        async Task<int> Pick(IQueryable<int?> q, string what, string value, string how) =>
            await q.FirstOrDefaultAsync(ct) ?? throw new ArgumentException($"{what} '{value}' was not found among the active ones. {how}");

        var b = brand is null ? 0 : await Pick(db.Brands.AsNoTracking().Where(x => x.IsActive && x.Code.ToLower() == brand.Trim().ToLower()).Select(x => (int?)x.Id), "Brand code", brand, "Use find_master_data (brand) to list them.");
        var o = aop is null ? 0 : await Pick(db.AopDescriptions.AsNoTracking().Where(x => x.IsActive && x.Code.ToLower() == aop.Trim().ToLower()).Select(x => (int?)x.Id), "AOP code", aop, "Use find_master_data (aop) to list them.");
        var m = movement is null ? 0 : await Pick(db.SkuMovementTypes.AsNoTracking().Where(x => x.IsActive && (x.Code.ToLower() == movement.Trim().ToLower() || x.DisplayName.ToLower() == movement.Trim().ToLower())).Select(x => (int?)x.Id), "Movement type", movement, "Use find_master_data (movement_type) to list them.");
        var s = season is null ? 0 : await Pick(db.Seasons.AsNoTracking().Where(x => x.IsActive && (x.Code.ToLower() == season.Trim().ToLower() || x.DisplayName.ToLower() == season.Trim().ToLower())).Select(x => (int?)x.Id), "Season", season, "Use find_master_data (season) to list them.");
        return (b, o, m, s);
    }

    // ---- argument reading ----
    public static string? S(JsonElement a, string key) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    public static long? L(JsonElement a, string key) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    public static decimal D(JsonElement a, string key) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : 0m;

    public static bool? B(JsonElement a, string key) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private static string? Ch<T>(string name, T? current, T? next) where T : struct =>
        next is null || EqualityComparer<T>.Default.Equals(current!.Value, next.Value) ? null : $"{name}: {Fmt(current)} -> {Fmt(next)}";

    private static string? Ch(string name, string? current, string? next) =>
        next is null || string.Equals(current, next, StringComparison.Ordinal) ? null : $"{name}: '{current}' -> '{next}'";

    private static string? Ch<T>(string name, T current, T? next) where T : struct =>
        next is null || EqualityComparer<T>.Default.Equals(current, next.Value) ? null : $"{name}: {Fmt(current)} -> {Fmt(next)}";

    private static string Fmt(object? v) => v switch { null => "-", bool b => b ? "yes" : "no", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "-" };

    private static string Changes(params string?[] items) => items.Where(i => i is not null).ToList() is { Count: > 0 } l ? " (" + string.Join("; ", l) + ")" : " (no change)";
}
