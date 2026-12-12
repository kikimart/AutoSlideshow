using System.IO;
using System.Text.Json.Serialization;

namespace AutoSlideshow;

internal sealed record BaiduSettings(string Folder, string ClientId, string ClientSecret, string RefreshToken);

internal sealed record MediaItem(string Name, string Location, bool Local)
{
    public bool IsPdf => Path.GetExtension(Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool Supports(string name) => Path.GetExtension(name).ToLowerInvariant()
        is ".pdf" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif";
}

[JsonSerializable(typeof(BaiduSettings))]
[JsonSerializable(typeof(List<MediaItem>))]
internal partial class AppJsonContext : JsonSerializerContext;
