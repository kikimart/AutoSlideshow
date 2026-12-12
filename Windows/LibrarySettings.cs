using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutoSlideshow;

namespace AutoSlideshow.Desktop;

internal enum SourceKind { Folder, Pdf, Baidu }

internal sealed record LibrarySettings(SourceKind Kind = SourceKind.Folder, string? Path = null,
    string? FavoriteFolder = null, string? BaiduCredentials = null);

internal sealed record BaiduProfile(Guid Id, BaiduSettings Settings)
{
    public string Protect()
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(this);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public static BaiduProfile Read(string protectedValue)
    {
        var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), null, DataProtectionScope.CurrentUser);
        try
        {
            return JsonSerializer.Deserialize<BaiduProfile>(data)
                ?? throw new JsonException("百度の認証情報を読み込めません。");
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
}

internal sealed record ResumePosition(SourceKind Kind, string Source, string Path, int Page);

internal static class LocalSettings
{
    public static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
