namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>A photo or screenshot sent with a chat message. <see cref="Data"/> is plain base64 (no "data:" prefix).</summary>
public sealed record ChatImage(string MediaType, string Data);

public static class ChatImages
{
    public const int MaxPerMessage = 3;
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>Returns the images if every one is a real JPEG, PNG, WEBP or GIF within the limits; otherwise says what is wrong.</summary>
    public static IReadOnlyList<ChatImage> Validate(IReadOnlyList<ChatImage> images)
    {
        if (images.Count > MaxPerMessage)
        {
            throw new ArgumentException($"Attach at most {MaxPerMessage} images in one message.");
        }

        foreach (var image in images)
        {
            if (string.IsNullOrEmpty(image.Data) || image.Data.Length > MaxBytes / 3 * 4 + 4)
            {
                throw new ArgumentException("Each image must be smaller than 4 MB.");
            }

            byte[] bytes;
            try { bytes = Convert.FromBase64String(image.Data); }
            catch (FormatException) { throw new ArgumentException("That image could not be read."); }

            // The content decides, not the label: a renamed file of another kind is refused here rather than by the AI service.
            if (TypeOf(bytes) is not { } actual || actual != image.MediaType)
            {
                throw new ArgumentException("Only JPEG, PNG, WEBP or GIF images can be read.");
            }
        }

        return images;
    }

    public static string? TypeOf(ReadOnlySpan<byte> b) =>
        b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : (b.Length > 4 && b[0] == 0x89 && b[1] == (byte)'P' && b[2] == (byte)'N' && b[3] == (byte)'G') ? "image/png"
        : b.StartsWith("GIF8"u8) ? "image/gif"
        : b.Length > 12 && b.StartsWith("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;
}
