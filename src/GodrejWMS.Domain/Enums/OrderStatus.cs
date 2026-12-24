namespace GodrejWMS.Domain.Enums;

/// <summary>Whether the stock work of an inward or pull-out order has started. An uploaded order is a <see cref="Draft"/>: only its
/// header and requested lines are stored - no put-away, reservation, FIFO pick, GIT tag or stock posting. Initiate Unloading /
/// Initiate Loading runs that work and makes it <see cref="Started"/>. Rejected, posted and completed are still read from the
/// order's own flags (IsRejected, PostedAt, IsConfirmed, ConfirmedAt). Users never see the word "Draft": they see "Pending".</summary>
public enum OrderStatus
{
    Draft = 0,
    Started = 1
}
