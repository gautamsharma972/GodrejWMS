namespace GodrejWMS.Web.Services;

/// <summary>Bound from the "Session" config section. Governs both the auth cookie's sliding
/// expiration and the client-side idle-activity watcher, so the two stay in lockstep.
/// Named distinctly from <see cref="Microsoft.AspNetCore.Builder.SessionOptions"/> (ASP.NET
/// Core's unrelated session-middleware options type) to avoid an ambiguous reference.</summary>
public sealed class IdleSessionOptions
{
    public int IdleTimeoutMinutes { get; set; } = 600;

    /// <summary>How long a login made with "Remember this device" stays valid, sliding with use. Replaces
    /// <see cref="IdleTimeoutMinutes"/> for those logins, in both the auth cookie and the in-page idle watcher.</summary>
    public int RememberDeviceDays { get; set; } = 7;

    /// <summary>Claim added to a "Remember this device" login so the idle watcher can tell it apart.</summary>
    public const string RememberedDeviceClaim = "godrejwms:remembered-device";
}
