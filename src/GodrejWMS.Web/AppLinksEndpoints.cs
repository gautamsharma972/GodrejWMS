namespace GodrejWMS.Web;

/// <summary>Links the iOS app to this website for Password AutoFill: with the app's "webcredentials:gcpl.logivue.in" associated domain,
/// iOS reads /.well-known/apple-app-site-association, then offers passwords saved in Safari / iCloud Keychain for this site on the app's
/// sign-in screen and offers to save the ones typed in the app. The Android side is the static wwwroot/.well-known/assetlinks.json.
/// Setting: AppLinks:AppleAppIds, e.g. ["ABCDE12345.in.logivue.gcpl.wms.pickers"] (Apple Team ID + bundle id). Not served until set.</summary>
public static class AppLinksEndpoints
{
    public static void MapAppLinks(WebApplication app)
    {
        var appleAppIds = app.Configuration.GetSection("AppLinks:AppleAppIds").Get<string[]>() ?? [];

        app.MapGet("/.well-known/apple-app-site-association", () => appleAppIds.Length == 0
                ? Results.NotFound()
                : Results.Json(new { webcredentials = new { apps = appleAppIds } }))
            .AllowAnonymous()
            .ExcludeFromDescription();
    }
}
