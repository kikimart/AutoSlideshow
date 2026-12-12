using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using AutoSlideshow;

namespace AutoSlideshow.Desktop;

public partial class MainWindow
{
    private bool importReady;
    private bool importing;
    private string? lastClipboardLink;

    private async void OnWindowActivated(object? sender, EventArgs e)
    {
        if (!importReady || importing || screenSaver)
            return;
        try
        {
            var url = Clipboard.ContainsText() ? PdfLinks.Find(Clipboard.GetText()) : null;
            if (url is null)
            {
                lastClipboardLink = null;
                return;
            }
            if (url.AbsoluteUri == lastClipboardLink)
                return;
            lastClipboardLink = url.AbsoluteUri;
            await ConfirmImportAsync(url);
        }
        catch (ExternalException) { }
    }

    private async void ReadQr(object sender, RoutedEventArgs e)
    {
        if (importing)
            return;
        importing = true;
        var qr = new QrWindow { Owner = this };
        try
        {
            if (qr.ShowDialog() != true)
                return;
        }
        finally { importing = false; }
        if (qr.Value is { } value && PdfLinks.Find(value) is { } url)
            await ConfirmImportAsync(url);
        else
            MessageBox.Show(this, "QRコードにHTTPSのURLがありません。", "AutoSlideshow");
    }

    private async Task ConfirmImportAsync(Uri url)
    {
        if (importing)
            return;
        importing = true;
        try
        {
            if (PdfLinks.IsBaiduShare(url))
            {
                OpenBaiduShare(url);
                return;
            }

            if (MessageBox.Show(this, $"{url.IdnHost} からPDFをダウンロードして表示しますか？",
                "PDFを開く", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            using var cancel = new CancellationTokenSource();
            var cancelButton = new Button { Content = "中止", Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Right };
            var download = new Window
            {
                Title = "PDFをダウンロード中", Owner = this, Width = 340, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, Topmost = Topmost
            };
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8, Margin = new Thickness(0, 0, 0, 15) });
            panel.Children.Add(cancelButton);
            download.Content = panel;
            cancelButton.Click += (_, _) => download.Close();
            download.Closed += (_, _) => cancel.Cancel();
            string? path = null;
            string? error = null;
            Task transfer = Task.CompletedTask;
            async Task TransferAsync()
            {
                try
                {
                    var directory = Path.Combine(DataDirectory, "imported-pdf", Guid.NewGuid().ToString("N"));
                    var result = await PdfLinks.DownloadAsync(url, directory, cancel.Token);
                    path = result.Path;
                    cancel.Token.ThrowIfCancellationRequested();
                    var name = string.Concat(result.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    var destination = Path.Combine(directory, name);
                    if (!destination.Equals(path, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Move(path, destination);
                        path = destination;
                    }
                    var candidate = path;
                    var deck = await Task.Run(() => LocalSlides.ScanAsync([new MediaItem(candidate, candidate, true)], cancel.Token));
                    cancel.Token.ThrowIfCancellationRequested();
                    if (deck.Count == 0)
                        throw new IOException("PDFを開けませんでした。");
                }
                catch (Exception) when (cancel.IsCancellationRequested) { RemoveTemporaryPdf(ref path); }
                catch (Exception)
                {
                    RemoveTemporaryPdf(ref path);
                    error = "PDFを取得できませんでした。リンク先と通信状態を確認してください。";
                }
                finally { if (download.IsVisible) download.Close(); }
            }
            download.Loaded += (_, _) => transfer = TransferAsync();
            download.ShowDialog();
            await transfer;
            if (error is not null)
                MessageBox.Show(this, error, "AutoSlideshow");
            if (path is { } pdf && File.Exists(pdf))
            {
                if (playing)
                    ShowSettings();
                await SelectLocalAsync(SourceKind.Pdf, pdf);
            }
        }
        finally { importing = false; }
    }

    private static void RemoveTemporaryPdf(ref string? path)
    {
        var doomed = path;
        path = null;
        if (doomed is null)
            return;
        try { File.Delete(doomed); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void OpenBaiduShare(Uri url)
    {
        var code = new TextBox { Margin = new Thickness(0, 10, 0, 8), MaxLength = 4 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "百度网盘の共有リンクをブラウザーで開きます。", TextWrapping = TextWrapping.Wrap });
        if (!PdfLinks.HasBaiduCode(url))
        {
            panel.Children.Add(new Label { Content = "抽出コード（必要な場合）", Target = code, Padding = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(code);
        }
        panel.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, Margin = new Thickness(6) };
        var open = new Button { Content = "共有リンクを開く", IsDefault = true, Margin = new Thickness(6) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(open);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "百度网盘", Owner = this, Width = 410, SizeToContent = SizeToContent.Height,
            Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = Topmost
        };
        open.Click += (_, _) =>
        {
            var entered = code.Text.Trim();
            if (entered.Length != 0 && !PdfLinks.IsBaiduCode(entered))
            {
                status.Text = "抽出コードは半角英数字4文字で入力してください。";
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(PdfLinks.WithBaiduCode(url, entered).AbsoluteUri) { UseShellExecute = true });
                dialog.DialogResult = true;
                if (playing)
                    ShowSettings();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                status.Text = "ブラウザーを開けませんでした。";
            }
        };
        dialog.ShowDialog();
    }

    private void RemoveBaiduCredentials(object sender, RoutedEventArgs e)
    {
        if (library.BaiduCredentials is null)
            return;
        if (MessageBox.Show(this, "このPCに保存された百度网盘の認証情報を削除しますか？",
            "百度网盘", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            var kind = library.Kind == SourceKind.Baidu
                ? File.Exists(library.Path) ? SourceKind.Pdf : SourceKind.Folder
                : library.Kind;
            SaveLibrary(library with { Kind = kind, BaiduCredentials = null });
            baidu = null;
            BaiduFolder.Text = "";
            BaiduAppKey.Text = "";
            BaiduSecret.Clear();
            BaiduRefreshToken.Clear();
            UpdateLibraryControls();
            BaiduStatus.Text = "保存した認証情報を削除しました。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            BaiduStatus.Text = "認証情報を削除できませんでした。";
        }
    }
}