using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutoSlideshow;

internal sealed class BaiduDrive(string directory, HttpClient? httpClient = null)
{
    private const string Api = "https://pan.baidu.com/rest/2.0/xpan/";
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly SemaphoreSlim SyncGate = new(1);
    private readonly HttpClient client = httpClient ?? DefaultClient;
    private string? accessToken;
    private DateTimeOffset expires;

    public List<MediaItem> ReadPlaylist()
    {
        var manifest = Path.Combine(directory, "playlist.json");
        if (!File.Exists(manifest))
            return [];
        return JsonSerializer.Deserialize(File.ReadAllText(manifest), AppJsonContext.Default.ListMediaItem) ?? [];
    }

    public async Task SyncAsync(BaiduSettings settings, Action<BaiduSettings> saveSettings, CancellationToken token)
    {
        await SyncGate.WaitAsync(token);
        try
        {
            Directory.CreateDirectory(directory);
            if (accessToken is null || DateTimeOffset.UtcNow >= expires)
                await RefreshAsync(settings, saveSettings, token);
            var playlist = new List<MediaItem>();
            var folders = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            folders.Push(settings.Folder);

            while (folders.TryPop(out var folder))
            {
                if (!visited.Add(folder))
                    continue;
                const int pageSize = 200;
                for (var start = 0; ; start += pageSize)
                {
                    using var listing = await GetAsync(Api + "file",
                        $"method=list&dir={Escape(folder)}&start={start}&limit={pageSize}&order=name", token);
                    var rows = listing.RootElement.GetProperty("list");
                    foreach (var row in rows.EnumerateArray())
                    {
                        var path = row.GetProperty("path").GetString()!;
                        if (row.GetProperty("isdir").GetInt32() == 1)
                            folders.Push(path);
                        else if (MediaItem.Supports(path))
                            playlist.Add(await CacheAsync(row, path, token));
                    }

                    if (rows.GetArrayLength() < pageSize)
                        break;
                }
            }

            var manifest = Path.Combine(directory, "playlist.json");
            var sorted = playlist.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Name, StringComparer.Ordinal).ToList();
            await File.WriteAllTextAsync(manifest + ".part", JsonSerializer.Serialize(sorted, AppJsonContext.Default.ListMediaItem), token);
            token.ThrowIfCancellationRequested();
            File.Move(manifest + ".part", manifest, overwrite: true);

            var retained = sorted.Select(item => item.Location).ToHashSet(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(directory, "media-*"))
            {
                // A playback cycle may still hold the previous playlist.
                if (!retained.Contains(file) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
                    try { File.Delete(file); } catch (IOException) { }
            }
        }
        catch (BaiduApiException exception) when (exception.Code == -6)
        {
            accessToken = null;
            throw;
        }
        finally
        {
            SyncGate.Release();
        }
    }

    private async Task RefreshAsync(BaiduSettings settings, Action<BaiduSettings> save, CancellationToken token)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = settings.RefreshToken,
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret
        });
        using var response = await client.PostAsync("https://openapi.baidu.com/oauth/2.0/token", form, token);
        if (!response.IsSuccessStatusCode)
            throw new IOException("百度の認証に失敗しました。アプリ情報と更新トークンを確認してください。");

        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = data.RootElement;
        if (!root.TryGetProperty("access_token", out var access))
            throw new IOException("百度の認証に失敗しました。アプリ情報と更新トークンを確認してください。");
        if (root.TryGetProperty("refresh_token", out var refresh) &&
            refresh.GetString() is { Length: > 0 } rotated && rotated != settings.RefreshToken)
            save(settings with { RefreshToken = rotated });

        expires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, root.GetProperty("expires_in").GetInt64() - 120));
        accessToken = access.GetString()!;
    }

    private async Task<MediaItem> CacheAsync(JsonElement row, string name, CancellationToken token)
    {
        var id = row.GetProperty("fs_id").GetInt64();
        var modified = row.GetProperty("server_mtime").GetInt64();
        var length = row.GetProperty("size").GetInt64();
        var hash = row.TryGetProperty("md5", out var md5) ? md5.GetString() : null;
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}:{modified}:{length}:{hash}")));
        var destination = Path.Combine(directory, "media-" + version);
        if (File.Exists(destination) && new FileInfo(destination).Length == length)
            return new(name, destination, false);

        using var meta = await GetAsync(Api + "multimedia", $"method=filemetas&fsids=%5B{id}%5D&dlink=1", token);
        var link = new Uri(meta.RootElement.GetProperty("list")[0].GetProperty("dlink").GetString()!);
        var url = new UriBuilder(link)
        {
            Query = link.Query.TrimStart('?') + (link.Query.Length == 0 ? "" : "&") +
                "access_token=" + Escape(accessToken!)
        }.Uri;

        var temporary = destination + ".part";
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            using var response = await DownloadAsync(url, deadline.Token);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (contentType is "application/json" or "text/html")
                throw new IOException("百度からファイルを取得できませんでした。");
            await using (var output = File.Create(temporary))
            {
                await response.Content.CopyToAsync(output, deadline.Token);
                if (output.Length != length)
                    throw new IOException("百度から取得したファイルのサイズが合いません。");
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return new(name, destination, false);
    }

    private async Task<HttpResponseMessage> DownloadAsync(Uri url, CancellationToken token)
    {
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            if (url.Scheme != Uri.UriSchemeHttps ||
                !(url.Host.Equals("baidu.com", StringComparison.OrdinalIgnoreCase) ||
                  url.Host.EndsWith(".baidu.com", StringComparison.OrdinalIgnoreCase) ||
                  url.Host.EndsWith(".baidupcs.com", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("百度から未対応のダウンロード先が返されました。");

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("pan.baidu.com");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.IsSuccessStatusCode)
                return response;
            var redirect = response.Headers.Location;
            var isRedirect = (int)response.StatusCode is 301 or 302 or 303 or 307 or 308;
            response.Dispose();
            if (!isRedirect || redirect is null)
                throw new IOException("百度からファイルを取得できませんでした。");
            url = new Uri(url, redirect);
        }
        throw new IOException("百度のダウンロード先が繰り返し変更されました。");
    }

    private async Task<JsonDocument> GetAsync(string endpoint, string query, CancellationToken token)
    {
        using var response = await client.GetAsync(endpoint + "?" + query + "&access_token=" + Escape(accessToken!), token);
        response.EnsureSuccessStatusCode();
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        if (data.RootElement.TryGetProperty("errno", out var errno) && errno.GetInt32() == 0)
            return data;

        var code = errno.ValueKind == JsonValueKind.Number ? errno.GetInt32() : int.MinValue;
        data.Dispose();
        throw new BaiduApiException(code);
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}

internal sealed class BaiduApiException(int code) : IOException
{
    public int Code { get; } = code;
}
