using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;

namespace GodrejWMS.Application.Common;

/// <summary>Refusals for actions that need an order whose stock work has started. A pending (draft) order has no put-away, pick,
/// reservation or posting yet, so anything that works on those must wait for Initiate Unloading / Initiate Loading.</summary>
public static class OrderGuards
{
    public const string AlreadyInitiated = "This order has already been initiated.";

    public static void EnsureStarted(InwardTransaction transaction)
    {
        if (transaction.Status == OrderStatus.Draft)
        {
            throw new InvalidOperationException(
                $"{transaction.ReferenceNumber} is still pending. Initiate Unloading first (Pending Inward).");
        }
    }

    public static void EnsureStarted(PulloutTransaction transaction)
    {
        if (transaction.Status == OrderStatus.Draft)
        {
            throw new InvalidOperationException(
                $"{transaction.ReferenceNumber} is still pending. Initiate Loading first (Pending Pull-out).");
        }
    }
}
