using System.Net.Http;
using System.Text.RegularExpressions;

namespace AutoSlideshow;

internal static partial class PdfLinks
{
    private const long MaxSize = 300L * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    [GeneratedRegex(@"https://[^\s<>""'\\　]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"(?:提取码|提取碼)\s*[:：]\s*([A-Za-z0-9]{4})(?![A-Za-z0-9])")]
    private static partial Regex ExtractionCodePattern();

    internal static bool IsBaiduShare(Uri uri) =>
        uri.IdnHost.Equals("pan.baidu.com", StringComparison.OrdinalIgnoreCase) &&
        (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal) ||
         uri.AbsolutePath.StartsWith("/share/", StringComparison.Ordinal));

    internal static Uri? Find(string text)
    {
        Uri? first = null;
        Uri? pdf = null;
        var normalized = text.Replace("\\/", "/").Replace("\\:", ":").Replace("\\.", ".");
        for (var match = LinkPattern().Match(normalized); match.Success; match = match.NextMatch())
        {
            var value = match.Value.TrimEnd('。', '，', '）', ')', '】', '」', '.', ',');
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0)
                continue;
            if (IsBaiduShare(uri))
            {
                if (HasBaiduCode(uri))
                    return uri;
                var end = match.Index + match.Length;
                var next = match.NextMatch();
                var code = ExtractionCodePattern().Match(normalized[end..(next.Success ? next.Index : normalized.Length)]);
                return code.Success ? WithBaiduCode(uri, code.Groups[1].Value) : uri;
            }
            first ??= uri;
            if (uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                pdf ??= uri;
        }
        return pdf ?? first;
    }

    internal static bool HasBaiduCode(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Any(value => value.StartsWith("pwd=", StringComparison.OrdinalIgnoreCase) && value.Length > 4);

    internal static bool IsBaiduCode(string code) =>
        code.Length == 4 && code.All(char.IsAsciiLetterOrDigit);

    internal static Uri WithBaiduCode(Uri uri, string code)
    {
        if (!IsBaiduShare(uri) || HasBaiduCode(uri) || !IsBaiduCode(code))
            return uri;
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(value => !value.StartsWith("pwd=", StringComparison.OrdinalIgnoreCase));
        return new UriBuilder(uri) { Query = string.Join("&", query.Append("pwd=" + code)) }.Uri;
    }

    internal static async Task<(string Path, string Name)> DownloadAsync(Uri uri, string folder, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        token = timeout.Token;
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new IOException("HTTPSで配信されているPDFを指定してください。");
        if (response.Content.Headers.ContentLength is > MaxSize)
            throw new IOException("PDFの上限は300MBです。");

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pdf");
        var name = response.Content.Headers.ContentDisposition?.FileNameStar ??
            response.Content.Headers.ContentDisposition?.FileName ??
            Uri.UnescapeDataString((response.RequestMessage?.RequestUri ?? uri).AbsolutePath);
        name = Path.GetFileName(name.Trim('"').Replace('\\', '/'));
        if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            name = "ダウンロードしたPDF.pdf";
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var header = new byte[5];
        if (await input.ReadAtLeastAsync(header, header.Length, false, token).ConfigureAwait(false) != 5 ||
            !header.AsSpan().SequenceEqual("%PDF-"u8))
            throw new IOException("リンク先がPDFファイルではありません。");

        try
        {
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await output.WriteAsync(header, token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long size = header.Length;
            int read;
            while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                size += read;
                if (size > MaxSize)
                    throw new IOException("PDFの上限は300MBです。");
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return (path, name);
    }
}
