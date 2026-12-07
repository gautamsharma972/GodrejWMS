using GodrejWMS.Application.Features.Reports.Chat;
using Microsoft.Extensions.Caching.Memory;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>Files attached in the chat live in memory for 15 minutes and can only be read by the user who attached them.</summary>
public sealed class AiUploadStore(IMemoryCache cache) : IAiUploadStore
{
    public const int MaxBytes = 10 * 1024 * 1024;

    private sealed record Entry(string UserId, AiUpload File);

    public string Put(string userId, string fileName, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxBytes) throw new ArgumentException("The file must be between 1 byte and 10 MB.");
        var id = Guid.NewGuid().ToString("N");
        cache.Set("ai-up:" + id, new Entry(userId, new AiUpload(Path.GetFileName(fileName), bytes)), TimeSpan.FromMinutes(15));
        return id;
    }

    public AiUpload? Get(string userId, string id) =>
        cache.TryGetValue("ai-up:" + id, out Entry? e) && e is not null && e.UserId == userId ? e.File : null;
}

/// <summary>Pending (previewed, not yet confirmed) imports: one-time, 15 minutes, bound to the user who previewed them.</summary>
public sealed class AiActionStore(IMemoryCache cache) : IAiActionStore
{
    private sealed record Entry(string UserId, AiPendingAction Action);

    public string Create(string userId, AiPendingAction action)
    {
        var id = Guid.NewGuid().ToString("N");
        cache.Set("ai-act:" + id, new Entry(userId, action), TimeSpan.FromMinutes(15));
        return id;
    }

    public AiPendingAction? Take(string userId, string id)
    {
        if (!cache.TryGetValue("ai-act:" + id, out Entry? e) || e is null || e.UserId != userId) return null;
        cache.Remove("ai-act:" + id);
        return e.Action;
    }

    public void Discard(string userId, string id) => Take(userId, id);
}
