using Android.App;
using Android.Content;
using Android.Widget;
using AndroidUri = Android.Net.Uri;

namespace AutoSlideshow;

public partial class MainActivity
{
    private const int ScanQr = 4;
    private string? lastClipboard;
    private bool clipboardPending;
    private bool linkBusy;

    private void CheckClipboard()
    {
        if (!clipboardPending || !HasWindowFocus || linkBusy || IsFinishing)
            return;
        clipboardPending = false;
        try
        {
            if (GetSystemService(ClipboardService) is not Android.Content.ClipboardManager clipboard ||
                clipboard.PrimaryClip is not { } clip)
                return;
            using (clip)
            {
                for (var i = 0; i < clip.ItemCount; i++)
                {
                    var text = clip.GetItemAt(i)?.Text?.ToString() ?? clip.GetItemAt(i)?.Uri?.ToString();
                    if (text is null || PdfLinks.Find(text) is not { } url)
                        continue;
                    if (url.AbsoluteUri != lastClipboard)
                    {
                        lastClipboard = url.AbsoluteUri;
                        ConfirmLink(url);
                    }
                    return;
                }
            }
            lastClipboard = null;
        }
        catch (Java.Lang.SecurityException) { }
    }

    private void ScanQrCode() => StartActivityForResult(new Intent(this, typeof(QrActivity)), ScanQr);

    private void HandleQr(Intent? data)
    {
        clipboardPending = false;
        if (data?.GetStringExtra("qr") is { } text && PdfLinks.Find(text) is { } uri)
            ConfirmLink(uri);
        else
            Toast.MakeText(this, "QRコードにHTTPSのURLがありません。", ToastLength.Long)?.Show();
    }

    private void ConfirmLink(System.Uri url)
    {
        if (linkBusy)
            return;
        linkBusy = true;
        var share = PdfLinks.IsBaiduShare(url);
        var codeInput = share && !PdfLinks.HasBaiduCode(url)
            ? new EditText(this) { Hint = "抽出コード（必要な場合）", InputType = Android.Text.InputTypes.ClassText }
            : null;
        var builder = new AlertDialog.Builder(this)
            .SetTitle(share ? "百度网盘の共有リンク" : "PDFをダウンロードしますか？")!
            .SetMessage(share
                ? "共有リンクをブラウザーまたは百度网盘アプリで開きます。ダウンロード後、AutoSlideshowの「PDFを1件選ぶ」で開けます。"
                : $"リンク先 {url.IdnHost} からPDFを取得して表示します。")!
            .SetNegativeButton("キャンセル", (_, _) => { })!
            .SetPositiveButton(share ? "共有リンクを開く" : "ダウンロード", (_, _) =>
            {
                if (share)
                {
                    var code = codeInput?.Text?.Trim();
                    if (!string.IsNullOrEmpty(code) && !PdfLinks.IsBaiduCode(code))
                    {
                        Toast.MakeText(this, "抽出コードは半角英数字4文字です。", ToastLength.Long)?.Show();
                        return;
                    }
                    var shareUri = string.IsNullOrEmpty(code) ? url : PdfLinks.WithBaiduCode(url, code);
                    try { StartActivity(new Intent(Intent.ActionView, AndroidUri.Parse(shareUri.AbsoluteUri))); }
                    catch (ActivityNotFoundException) { Toast.MakeText(this, "リンクを開くアプリがありません。", ToastLength.Long)?.Show(); }
                }
                else
                    Window?.DecorView.Post(() => _ = ImportPdfAsync(url));
            })!;
        if (codeInput is not null)
            builder.SetView(codeInput);
        var dialog = builder.Create()!;
        dialog.DismissEvent += (_, _) => linkBusy = false;
        dialog.Show();
    }

    private async Task ImportPdfAsync(System.Uri url)
    {
        if (IsFinishing)
            return;
        linkBusy = true;
        using var cancel = new CancellationTokenSource();
        var progress = new AlertDialog.Builder(this).SetTitle("PDFをダウンロード中…")!
            .SetView(new ProgressBar(this))!
            .SetNegativeButton("中止", (_, _) => cancel.Cancel())!.Create()!;
        progress.CancelEvent += (_, _) => cancel.Cancel();
        progress.Show();
        string? pending = null;
        try
        {
            var result = await PdfLinks.DownloadAsync(url, Path.Combine(NoBackupFilesDir!.AbsolutePath, "imported-pdf"), cancel.Token);
            pending = result.Path;
            cancel.Token.ThrowIfCancellationRequested();
            var resolver = ContentResolver!;
            var scratch = CacheDir!.AbsolutePath;
            await Task.Run(() =>
            {
                using var renderer = Media.OpenPdf(resolver, new(result.Name, result.Path, false), scratch, out _);
                try { if (renderer.PageCount == 0) throw new IOException(); }
                finally { renderer.Close(); }
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            var old = preferences.GetString("import-pdf", null);
            using var editor = preferences.Edit()!;
            editor.PutString("source", "import");
            editor.PutString("import-pdf", result.Path);
            editor.PutString("import-title", result.Name);
            if (!editor.Commit())
                throw new IOException();
            pending = null;
            RemoveImport(old);
            progress.Dismiss();
            StartPlayback();
        }
        catch (Exception) when (cancel.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!IsFinishing)
                Toast.MakeText(this, "PDFを開けませんでした。直接PDFを配信するHTTPSリンクか確認してください。",
                    ToastLength.Long)?.Show();
        }
        finally
        {
            RemoveImport(pending);
            progress.Dismiss();
            linkBusy = false;
        }
    }

    private void RemoveImport(string? path)
    {
        var directory = Path.Combine(NoBackupFilesDir!.AbsolutePath, "imported-pdf");
        if (path is null || Path.GetDirectoryName(path) != directory)
            return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
