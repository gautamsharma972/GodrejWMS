using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.AopDescriptions.Commands;
using GodrejWMS.Application.Features.Brands.Commands;
using GodrejWMS.Application.Features.DesignTypes.Commands;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Application.Features.Materials.Commands;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>The uploads the chat can run. Each maps to an existing import command, so every validation and permission rule
/// of the portal's own import screens applies unchanged.</summary>
public enum AiImportKind { InwardPkm, InwardNoPkm, Materials, Pullout, Plan }

/// <summary>One step of an action plan: <see cref="Type"/> is an entry of <see cref="AiPlanSteps"/> and <see cref="Args"/> its arguments. A plan is
/// previewed and saved as ONE unit: if any step fails, none of it is saved.</summary>
public sealed record AiPlanStepDto(string Type, System.Text.Json.JsonElement Args);

public sealed record PlanItem(string Verb, string Past, string Label);

/// <summary>What a plan did (or would do), one item per step, plus warnings (shared master data, stock changes).</summary>
public sealed record PlanResult(IReadOnlyList<PlanItem> Items, IReadOnlyList<string> Warnings);

/// <summary>What an import did (or, for a preview, would do). <see cref="Lines"/> are plain-language, one per sheet / problem.</summary>
public sealed record AiImportPreview(string Title, IReadOnlyList<string> Lines, int Problems, bool CanConfirm);

public interface IAiImportService
{
    /// <summary>Runs the real import inside a database transaction that is always rolled back: nothing is saved, but the
    /// result is exactly what the real run would produce right now.</summary>
    Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken cancellationToken);

    /// <summary>Runs the real import and saves it. Only reached from the user's Confirm.</summary>
    Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken cancellationToken);

    /// <summary>Active master entries (code - description) the user can pick from when describing a new material.
    /// <paramref name="kind"/> is brand, aop, design_type, season or movement_type.</summary>
    Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken cancellationToken);
}

public sealed record AiUpload(string FileName, byte[] Bytes);

/// <summary>Short-lived storage for files a user attached in the chat. The AI never receives the contents.</summary>
public interface IAiUploadStore
{
    string Put(string userId, string fileName, byte[] bytes);

    AiUpload? Get(string userId, string id);
}

public sealed record AiPendingAction(AiImportKind Kind, string UploadId, int? WarehouseId, string Title);

/// <summary>An import the user has previewed and may confirm. One-time and short-lived; only the user who previewed it can take it.</summary>
public interface IAiActionStore
{
    string Create(string userId, AiPendingAction action);

    /// <summary>Returns the action and removes it, so a confirmation can never run twice.</summary>
    AiPendingAction? Take(string userId, string id);

    void Discard(string userId, string id);
}

public sealed class AiImportService(ISender mediator, IUnitOfWork unitOfWork, IApplicationDbContext db, IPermissionService? permissions = null,
    ICurrentUserService? currentUser = null, IDateTimeProvider? clock = null, IAiScheduleClock? scheduleZone = null, IUserManagementService? users = null, IExcelService? excel = null) : IAiImportService
{
    private sealed class DryRunDone(object result) : Exception("dry run complete")
    {
        public object Result { get; } = result;
    }

    public async Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken cancellationToken)
    {
        try
        {
            // Throwing at the end makes the unit of work roll everything back, including numbering and stock allocation.
            await unitOfWork.ExecuteInTransactionAsync(
                (Func<CancellationToken, Task>)(async ct => throw new DryRunDone(await SendAsync(kind, file, warehouseId, ct))),
                cancellationToken);
        }
        catch (DryRunDone done)
        {
            return Format(kind, done.Result, preview: true);
        }

        throw new InvalidOperationException("The dry run did not complete.");
    }

    public async Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken cancellationToken) =>
        // A plan has several steps that must all save or none: run it in one transaction. Imports manage their own per-sheet saves.
        kind == AiImportKind.Plan
            ? Format(kind, await unitOfWork.ExecuteInTransactionAsync(ct => SendAsync(kind, file, warehouseId, ct), cancellationToken), preview: false)
            : Format(kind, await SendAsync(kind, file, warehouseId, cancellationToken), preview: false);

    private async Task<object> SendAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct)
    {
        // The Platform Admin may have switched this kind of change off after the preview was made.
        if (AiOperations.OfImport(kind) is { } disabledKind && (await AiOperations.DisabledAsync(db, ct)).Contains(disabledKind))
            throw new InvalidOperationException("This kind of change is switched off for your organization.");
        // Cells pasted into the chat are kept as plain text (an .xlsx file is a zip and starts with "PK"). They go through the same commands as a file.
        var pasted = kind != AiImportKind.Plan && kind != AiImportKind.Materials && !IsWorkbook(file) ? System.Text.Encoding.UTF8.GetString(file) : null;
        if (pasted is not null && kind == AiImportKind.Pullout)
        {
            return await mediator.Send(new ImportPulloutFromPasteCommand(pasted, Warehouse(warehouseId)), ct);
        }

        if (pasted is not null)
        {
            if (excel is null) throw new InvalidOperationException("Pasted data cannot be read here.");
            file = excel.BuildInwardWorkbookFromPaste(pasted).File;
        }

        using var stream = new MemoryStream(file);
        return kind switch
        {
            AiImportKind.InwardPkm => await mediator.Send(new ImportInwardWorkbookCommand(stream, Warehouse(warehouseId)), ct),
            AiImportKind.InwardNoPkm => await mediator.Send(new ImportInwardWorkbookWithoutPkmCommand(stream, Warehouse(warehouseId)), ct),
            AiImportKind.Materials => await mediator.Send(new ImportMaterialsFromExcelCommand(stream), ct),
            AiImportKind.Pullout => await mediator.Send(new ImportPulloutWorkbookCommand(stream, Warehouse(warehouseId)), ct),
            AiImportKind.Plan => await ExecutePlanAsync(file, ct),
            _ => throw new ArgumentException("Unknown import type."),
        };
    }

    private static bool IsWorkbook(byte[] file) => file.Length > 1 && file[0] == (byte)'P' && file[1] == (byte)'K';

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>Runs the steps in dependency order (shared master data first, stock workflows last). Each step is the portal's own command, so its
    /// validation and permission checks apply; a failure names the step and stops the whole plan.</summary>
    private async Task<object> ExecutePlanAsync(byte[] file, CancellationToken ct)
    {
        var steps = System.Text.Json.JsonSerializer.Deserialize<List<AiPlanStepDto>>(file, Json) ?? throw new ArgumentException("The plan could not be read.");
        var context = new AiStepContext(mediator, db, permissions, currentUser, clock, scheduleZone, users);
        var items = new List<PlanItem>();
        var sharedMasters = 0;
        var stock = false;
        var destructive = false;

        var ordered = steps.Select((x, i) => (x, i, def: AiPlanSteps.Find(x.Type) ?? throw new ArgumentException($"Unknown step '{x.Type}'.")))
            .OrderBy(t => t.def.Rank).ThenBy(t => t.i).ToList();
        var switchedOff = await AiOperations.DisabledAsync(db, ct);
        foreach (var (step, _, def) in ordered)
        {
            if (AiOperations.OfStep(def.Type) is { } op && switchedOff.Contains(op))
                throw new InvalidOperationException($"'{def.Type}' is switched off for your organization.");
            string label;
            try
            {
                label = await def.Run(context, step.Args, ct);
            }
            catch (ValidationException ex)
            {
                throw new ArgumentException($"Cannot {def.Verb} ({def.Type}): {string.Join("; ", ex.Errors.SelectMany(e => e.Value))}");
            }

            if (def.SharedMaster) sharedMasters++;
            stock |= def.ChangesStock;
            destructive |= def.Destructive;
            items.Add(new PlanItem(def.Verb, def.Past, label));
        }

        var warnings = new List<string>();
        if (sharedMasters > 0) warnings.Add($"This changes {sharedMasters} shared master list entr{(sharedMasters == 1 ? "y" : "ies")} that everyone will see.");
        if (stock) warnings.Add("This changes STOCK levels and cannot be undone from the chat.");
        if (destructive) warnings.Add("This is IRREVERSIBLE: a rejected or discarded record cannot be reopened.");
        return new PlanResult(items, warnings);
    }

    public async Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken cancellationToken)
    {
        var s = search?.Trim().ToLower();
        bool Match(string? code, string? text) => string.IsNullOrEmpty(s) || (code ?? "").ToLower().Contains(s) || (text ?? "").ToLower().Contains(s);
        switch (kind)
        {
            case "brand":
                return [.. (await db.Brands.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Code).Select(x => new { x.Code, x.Description }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.Description)).Take(30).Select(x => $"{x.Code} - {x.Description}")];
            case "aop":
                return [.. (await db.AopDescriptions.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Code).Select(x => new { x.Code, x.Description }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.Description)).Take(30).Select(x => $"{x.Code} - {x.Description}")];
            case "design_type":
                return [.. (await db.DesignTypes.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Code).Select(x => new { x.Code, x.Description }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.Description)).Take(30).Select(x => $"{x.Code} - {x.Description}")];
            case "season":
                return [.. (await db.Seasons.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder).Select(x => new { x.Code, x.DisplayName }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.DisplayName)).Select(x => $"{x.Code} - {x.DisplayName}")];
            case "movement_type":
                return [.. (await db.SkuMovementTypes.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder).Select(x => new { x.Code, x.DisplayName }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.DisplayName)).Select(x => $"{x.Code} - {x.DisplayName}")];
            case "movement_reason":
                return [.. (await db.MovementReasons.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.SortOrder).Select(x => new { x.Code, x.DisplayName }).ToListAsync(cancellationToken))
                    .Where(x => Match(x.Code, x.DisplayName)).Select(x => $"{x.Code} - {x.DisplayName}")];
            case "adjustment_reason":
                return [.. GodrejWMS.Domain.Entities.InventoryAdjustmentReasonCodes.All.Where(x => Match(x.Key, x.Value)).Select(x => $"{x.Key} - {x.Value}")];
            default:
                throw new ArgumentException("kind must be brand, aop, design_type, season, movement_type, adjustment_reason or movement_reason.");
        }
    }

    private static int Warehouse(int? id) => id ?? throw new ArgumentException("A warehouse is required for this upload.");

    internal static AiImportPreview Format(AiImportKind kind, object result, bool preview)
    {
        var lines = new List<string>();
        var problems = 0;
        var confirmable = false;
        var title = kind switch
        {
            AiImportKind.InwardPkm => "Inward upload",
            AiImportKind.InwardNoPkm => "Inward upload (without PKM)",
            AiImportKind.Materials => "Material master upload",
            AiImportKind.Plan => "Create new records",
            _ => "Pullout upload",
        };

        switch (result)
        {
            case IReadOnlyList<InwardSheetImportOutcome> inward:
                foreach (var o in inward)
                {
                    var created = o.Status == InwardSheetImportStatus.Created;
                    confirmable |= created;
                    if (!created) problems++;
                    lines.Add(created
                        ? $"{o.SheetName}: {(preview ? "will create" : "created")} {o.ReferenceNumber} - {o.Message}"
                        : $"{o.SheetName}: skipped ({o.Status}) - {o.Message}");
                    foreach (var s in (o.SkippedLines ?? []).Take(8))
                    {
                        problems++;
                        lines.Add($"   material {s.MaterialNumber} {s.MfgMonthLabel}: asked {s.RequestedQuantityBoxes:0.##}, placed {s.AllocatedQuantityBoxes:0.##} - {s.Reason}");
                    }
                }

                break;

            case IReadOnlyList<PulloutSheetImportOutcome> pullout:
                foreach (var o in pullout)
                {
                    var created = o.Status == PulloutSheetImportStatus.Created;
                    confirmable |= created;
                    if (!created) problems++;
                    lines.Add(created
                        ? $"{o.SheetName}: {(preview ? "will create" : "created")} {o.ReferenceNumber} - {o.Message}"
                        : $"{o.SheetName}: skipped ({o.Status}) - {o.Message}");
                }

                break;

            case PulloutResultDto pasted:
                confirmable = pasted.Lines.Count > 0;
                lines.Add($"{(preview ? "Will create" : "Created")} pullout {pasted.ReferenceNumber} with {pasted.Lines.Count} line(s).");
                foreach (var l in pasted.Lines)
                {
                    var ok = l.Status == GodrejWMS.Domain.Enums.AllocationStatus.Fulfilled;
                    if (!ok) problems++;
                    lines.Add($"   material {l.MaterialNumber}: asked {l.RequestedQuantityBoxes:0.##}, can pick {l.PickedQuantityBoxes:0.##}{(ok ? "" : $" ({l.Status}{(string.IsNullOrWhiteSpace(l.Remarks) ? "" : " - " + l.Remarks)})")}");
                }

                break;

            case PlanResult plan:
                confirmable = plan.Items.Count > 0;
                lines.AddRange(plan.Warnings.Select(w => "Note: " + w));
                lines.AddRange(plan.Items.Select(i => preview ? $"Will {i.Verb} {i.Label}." : $"{i.Past} {i.Label}."));
                break;

            case ImportMaterialsResult materials:
                confirmable = materials.Created + materials.Updated > 0;
                problems = materials.Errors.Count;
                lines.Add($"{(preview ? "Would add" : "Added")} {materials.Created} and {(preview ? "update" : "updated")} {materials.Updated} material(s).");
                lines.AddRange(materials.Errors.Take(15));
                if (materials.Errors.Count > 15) lines.Add($"...and {materials.Errors.Count - 15} more problem(s).");
                if (materials.Skipped > 0) lines.Add($"{materials.Skipped} row(s) skipped.");
                lines.AddRange(materials.Warnings.Take(15).Select(w => "Note: " + w));
                break;

            default:
                throw new InvalidOperationException("Unexpected import result.");
        }

        if (lines.Count > 40) lines = [.. lines.Take(40), "...more lines not shown."];
        return new AiImportPreview(title, lines, problems, confirmable);
    }
}
