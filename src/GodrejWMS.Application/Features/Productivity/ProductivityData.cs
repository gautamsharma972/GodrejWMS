using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Productivity;

internal enum OrderState
{
    Open,
    Completed,
    Rejected,
    /// <summary>Nothing to press "Completed" on (every put-away was taken by a pullout, or nothing was allocated).</summary>
    NotRequired
}

/// <summary>One put-away row or pick the user submitted.</summary>
internal sealed record Work(string UserName, DateTimeOffset At, decimal Boxes, int PositionId, bool Short, bool Skipped);

internal sealed class OrderTiming
{
    public required int Id { get; init; }
    public required string Reference { get; init; }
    public required DateTimeOffset UploadedAt { get; init; }
    public string? UploadedBy { get; set; }
    public string? VehicleNumber { get; init; }
    public OrderState State { get; set; } = OrderState.Open;
    public string? RejectedBy { get; set; }
    /// <summary>Null on a completed order whose completion time was never recorded.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
    public string? CompletedBy { get; set; }
    public decimal Boxes { get; set; }
    /// <summary>Put-away rows or picks the order has.</summary>
    public int Items { get; set; }
    public int SubmittedItems { get; set; }
    public List<Work> Work { get; } = [];

    public bool Involves(string userName) =>
        Same(UploadedBy, userName) || Same(CompletedBy, userName) || Same(RejectedBy, userName) || Work.Any(w => Same(w.UserName, userName));

    /// <summary>Same person? Forgiving on purpose, because people (and the AI assistant) type "picker 6" or "picker6" for "picker6@godrejwms":
    /// ignores case, spaces and punctuation, and lets the part before the @ stand for the whole user name. Whole names only, so picker1 never matches picker10.</summary>
    public static bool Same(string? a, string? b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        var x = Key(a);
        var y = Key(b);
        return x.Length > 0 && (x == y || Key(Local(a)) == y || x == Key(Local(b)) || Key(Local(a)) == Key(Local(b)));
    }

    private static string Local(string name) => name.Contains('@') ? name[..name.IndexOf('@')] : name;

    private static string Key(string name) => new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
}

/// <summary>Reads the orders uploaded in a period with the times the app already records. Read only.</summary>
internal static class ProductivityData
{
    public const string Unknown = "Unknown";

    public static async Task<ProductivitySettings> SettingsAsync(IApplicationDbContext db, CancellationToken ct) =>
        await db.ProductivitySettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == ProductivitySettings.SingleRowId, ct)
        ?? new ProductivitySettings();

    public static Task<List<OrderTiming>> LoadAsync(
        IApplicationDbContext db, ProductivityDirection direction, DateTimeOffset startUtc,
        DateTimeOffset endUtc, int? warehouseId, IReadOnlyDictionary<string, UserAccountDto> userById, CancellationToken ct) =>
        direction == ProductivityDirection.Inward
            ? InwardAsync(db, startUtc, endUtc, warehouseId, userById, ct)
            : OutwardAsync(db, startUtc, endUtc, warehouseId, userById, ct);

    private static string? UserName(IReadOnlyDictionary<string, UserAccountDto> userById, string? userId) =>
        userId is null ? null : userById.TryGetValue(userId, out var user) ? user.Email : null;

    private static async Task<List<OrderTiming>> InwardAsync(
        IApplicationDbContext db, DateTimeOffset startUtc, DateTimeOffset endUtc, int? warehouseId,
        IReadOnlyDictionary<string, UserAccountDto> userById, CancellationToken ct)
    {
        // The user's warehouse access applies through the query filters.
        var query = db.InwardTransactions.AsNoTracking().Where(t => t.CreatedAt >= startUtc && t.CreatedAt < endUtc);
        if (warehouseId is { } wh) query = query.Where(t => t.WarehouseId == wh);

        var headers = await query.Select(t => new
        {
            t.Id, t.ReferenceNumber, t.CreatedAt, t.CreatedByUserId, t.VehicleNumber, t.IsRejected, t.RejectedByUserName, t.PostedAt
        }).ToListAsync(ct);
        var ids = headers.Select(h => h.Id).ToList();
        var boxes = (await db.InwardTransactionLines.AsNoTracking().Where(l => ids.Contains(l.InwardTransactionId))
                .GroupBy(l => l.InwardTransactionId)
                .Select(g => new { g.Key, Boxes = g.Sum(l => l.RequestedQuantityBoxes) })
                .ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Boxes);
        var rows = (await db.InwardPutaways.AsNoTracking().Where(p => ids.Contains(p.InwardTransactionLine.InwardTransactionId))
                .Select(p => new
                {
                    p.Id, TransactionId = p.InwardTransactionLine.InwardTransactionId, p.PalletPositionId, p.QuantityBoxes, p.IsPickerPlaced,
                    p.IsConfirmed, p.IsExcludedLocked, p.ExcludedLocation, p.ConfirmedAt, p.ConfirmedByUserName
                })
                .ToListAsync(ct))
            .ToLookup(r => r.TransactionId);
        var completions = await UnloadingCompletionsAsync(db, startUtc, ct);

        var result = new List<OrderTiming>(headers.Count);
        foreach (var h in headers)
        {
            var order = new OrderTiming
            {
                Id = h.Id, Reference = h.ReferenceNumber, UploadedAt = h.CreatedAt, VehicleNumber = h.VehicleNumber,
                UploadedBy = UserName(userById, h.CreatedByUserId), Boxes = boxes.GetValueOrDefault(h.Id)
            };
            result.Add(order);

            // Rows a pullout took before they were put away are closed automatically: nobody's work.
            var own = rows[h.Id].Where(r => r.ExcludedLocation != PutawayPickReservation.Label).ToList();
            order.Items = own.Count;
            foreach (var r in own.Where(r => r.IsPickerPlaced && r.ConfirmedAt != null))
            {
                order.Work.Add(new Work(r.ConfirmedByUserName ?? Unknown, r.ConfirmedAt!.Value, r.QuantityBoxes, r.PalletPositionId, false, false));
            }

            order.SubmittedItems = order.Work.Count;
            if (h.IsRejected)
            {
                order.State = OrderState.Rejected;
                order.RejectedBy = h.RejectedByUserName;
            }
            else if (own.Count == 0)
            {
                order.State = OrderState.NotRequired;
            }
            else if (own.All(r => r.IsExcludedLocked))
            {
                // "Unloading Completed" locks every row; the audit log holds when, and who pressed it.
                order.State = OrderState.Completed;
                var last = own.Where(r => completions.ContainsKey(r.Id)).Select(r => completions[r.Id]).OrderByDescending(c => c.At).FirstOrDefault();
                if (last != default)
                {
                    order.CompletedAt = last.At;
                    order.CompletedBy = last.UserName;
                }
            }
            else if (h.PostedAt == null && own.All(r => r.IsConfirmed) && own.Where(r => !r.IsExcludedLocked).All(r => !r.IsPickerPlaced))
            {
                // Closed by the older supervisor Confirm on the Goods Receipt screen, which stamps the rows it confirms.
                order.State = OrderState.Completed;
                var last = own.Where(r => !r.IsPickerPlaced && r.ConfirmedAt != null).OrderByDescending(r => r.ConfirmedAt).FirstOrDefault();
                order.CompletedAt = last?.ConfirmedAt;
                order.CompletedBy = last?.ConfirmedByUserName;
            }
        }

        return result;
    }

    /// <summary>Per put-away row, the latest time it was locked by "Unloading Completed", from the audit log. The audit log's own
    /// warehouse filter is skipped because put-away rows are often logged without a warehouse; only rows of orders the user
    /// may see are ever looked up in the result.</summary>
    private static async Task<Dictionary<int, (DateTimeOffset At, string UserName)>> UnloadingCompletionsAsync(
        IApplicationDbContext db, DateTimeOffset startUtc, CancellationToken ct)
    {
        var events = await db.ActivityLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EntityName == nameof(InwardPutaway) && a.Action == "Updated" && a.OccurredAt >= startUtc
                && a.NewValuesJson != null && a.NewValuesJson.Contains("\"IsExcludedLocked\":true"))
            .Select(a => new { a.EntityId, a.OccurredAt, a.UserName })
            .ToListAsync(ct);
        var result = new Dictionary<int, (DateTimeOffset, string)>();
        foreach (var e in events.OrderBy(e => e.OccurredAt))
        {
            if (int.TryParse(e.EntityId, out var id)) result[id] = (e.OccurredAt, e.UserName ?? Unknown);
        }

        return result;
    }

    private static async Task<List<OrderTiming>> OutwardAsync(
        IApplicationDbContext db, DateTimeOffset startUtc, DateTimeOffset endUtc, int? warehouseId,
        IReadOnlyDictionary<string, UserAccountDto> userById, CancellationToken ct)
    {
        var query = db.PulloutTransactions.AsNoTracking().Where(t => t.CreatedAt >= startUtc && t.CreatedAt < endUtc);
        if (warehouseId is { } wh) query = query.Where(t => t.WarehouseId == wh);

        var headers = await query.Select(t => new
        {
            t.Id, t.ReferenceNumber, t.CreatedAt, t.CreatedByUserId, t.VehicleNumber, t.IsRejected, t.RejectedByUserName, t.IsConfirmed,
            t.UploadHash, t.ConfirmedAt, t.ConfirmedByUserName
        }).ToListAsync(ct);
        var ids = headers.Select(h => h.Id).ToList();
        var boxes = (await db.PulloutTransactionLines.AsNoTracking().Where(l => ids.Contains(l.PulloutTransactionId))
                .GroupBy(l => l.PulloutTransactionId)
                .Select(g => new { g.Key, Boxes = g.Sum(l => l.PickedQuantityBoxes) })
                .ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Boxes);
        var picks = (await db.PulloutPicks.AsNoTracking().Where(p => ids.Contains(p.PulloutTransactionLine.PulloutTransactionId))
                .Select(p => new
                {
                    p.Id, TransactionId = p.PulloutTransactionLine.PulloutTransactionId, p.PalletPositionId, p.QuantityBoxes, p.PickedAt,
                    p.PickedByUserName, p.PickedQuantityBoxes
                })
                .ToListAsync(ct))
            .ToLookup(p => p.TransactionId);
        var planned = await PlannedBeforeCompletionAsync(db, startUtc, ct);

        var result = new List<OrderTiming>(headers.Count);
        foreach (var h in headers)
        {
            var order = new OrderTiming
            {
                Id = h.Id, Reference = h.ReferenceNumber, UploadedAt = h.CreatedAt, VehicleNumber = h.VehicleNumber,
                UploadedBy = UserName(userById, h.CreatedByUserId), Boxes = boxes.GetValueOrDefault(h.Id)
            };
            result.Add(order);
            var own = picks[h.Id].ToList();
            order.Items = own.Count;
            foreach (var p in own.Where(p => p.PickedAt != null))
            {
                var picked = p.PickedQuantityBoxes ?? p.QuantityBoxes;
                // Completing the list overwrites the planned quantity with the picked one; the audit log remembers the plan.
                var plan = h.ConfirmedAt != null && planned.TryGetValue(p.Id, out var before) ? before : p.QuantityBoxes;
                order.Work.Add(new Work(p.PickedByUserName ?? Unknown, p.PickedAt!.Value, picked, p.PalletPositionId,
                    picked > 0 && picked < plan, picked == 0));
            }

            order.SubmittedItems = order.Work.Count;
            if (h.IsRejected)
            {
                order.State = OrderState.Rejected;
                order.RejectedBy = h.RejectedByUserName;
            }
            else if (h.ConfirmedAt != null)
            {
                order.State = OrderState.Completed;
                order.CompletedAt = h.ConfirmedAt;
                order.CompletedBy = h.ConfirmedByUserName;
            }
            else if (h.IsConfirmed && h.UploadHash == null)
            {
                order.State = OrderState.Completed; // an old order confirmed before the time was recorded
            }
            else if (own.Count == 0)
            {
                order.State = OrderState.NotRequired; // no stock could be allocated: there is nothing to pick or complete
            }
        }

        return result;
    }

    private static async Task<Dictionary<int, decimal>> PlannedBeforeCompletionAsync(
        IApplicationDbContext db, DateTimeOffset startUtc, CancellationToken ct)
    {
        var events = await db.ActivityLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EntityName == nameof(PulloutPick) && a.Action == "Updated" && a.OccurredAt >= startUtc
                && a.OldValuesJson != null && a.OldValuesJson.Contains("\"QuantityBoxes\":"))
            .Select(a => new { a.EntityId, a.OccurredAt, a.OldValuesJson })
            .ToListAsync(ct);
        var result = new Dictionary<int, decimal>();
        foreach (var e in events.OrderBy(e => e.OccurredAt))
        {
            if (!int.TryParse(e.EntityId, out var id)) continue;
            using var json = JsonDocument.Parse(e.OldValuesJson!);
            if (json.RootElement.TryGetProperty("QuantityBoxes", out var value) && value.TryGetDecimal(out var quantity))
                result[id] = quantity;
        }

        return result;
    }
}
