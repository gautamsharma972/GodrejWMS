using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Application.Features.Pullout;

/// <summary>The remark shown next to a pull-out line on the web and in the mobile app. It is always built from the line's current
/// picked and requested quantities (every pick on the line counts), so it is rewritten whenever either of them changes: a pick submit
/// that lowers or raises the quantity, extra boxes, a supervisor's "Add to pick-list", a re-plan and Loading Completed.
/// Only the text is set here; quantities and status are left to the caller.</summary>
public static class PulloutLineRemarks
{
    /// <summary>Once the picker (or a supervisor for the picker) has submitted a pick of the line.</summary>
    public static string Picked(decimal picked, decimal requested) =>
        $"Picker picked {picked:0.###} of {requested:0.###} box(es).";

    /// <summary>Before any pick of the line is submitted: what the allocation could not find.</summary>
    public static string Short(decimal shortBoxes) =>
        $"Insufficient good stock - {shortBoxes:0.###} box(es) short across all pickable locations.";

    /// <summary>The remark for these quantities: none when the line is fully picked.</summary>
    public static string? For(decimal picked, decimal requested, bool pickSubmitted) =>
        picked >= requested ? null
        : pickSubmitted ? Picked(picked, requested)
        : Short(requested - picked);

    /// <summary>Sets <see cref="PulloutTransactionLine.Remarks"/> from the line's current quantities.</summary>
    /// <param name="pickSubmitted">A pick of the line was submitted. Leave it out to read that from the line's loaded picks.</param>
    public static void Refresh(PulloutTransactionLine line, bool? pickSubmitted = null) =>
        line.Remarks = For(line.PickedQuantityBoxes, line.RequestedQuantityBoxes,
            pickSubmitted ?? line.Picks.Any(p => p.PickedAt is not null));
}
