namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>The time zone Nexa's scheduled reports run in (the organization's, not each user's), from configuration.</summary>
public interface IAiScheduleClock
{
    TimeZoneInfo Zone { get; }
}
