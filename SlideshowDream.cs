using Android.App;
using Android.Content;
using Android.Service.Dreams;
using Uri = Android.Net.Uri;

namespace AutoSlideshow;

[Service(Name = "com.autoslideshow.player.SlideshowDream", Label = "AutoSlideshow",
    Exported = true, Permission = "android.permission.BIND_DREAM_SERVICE")]
[IntentFilter(["android.service.dreams.DreamService"])]
public sealed class SlideshowDream : DreamService
{
    private CancellationTokenSource? session;
    private SlidePlayback? player;

    public override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        Interactive = false;
        Fullscreen = true;
        ScreenBright = false;
    }

    public override void OnDreamingStarted()
    {
        base.OnDreamingStarted();
        StopPlayback();
        var preferences = GetSharedPreferences("player", FileCreationMode.Private)!;
        var options = SlideOptions.Read(preferences);
        var view = new SlidePlayback(this, options, Finish, (_, _) => { }, (_, _, _, _) => Task.CompletedTask,
            showControls: false);
        player = view;
        SetContentView(view.Root);
        var active = new CancellationTokenSource();
        session = active;
        _ = PlayAsync(view, preferences, active);
    }

    public override void OnDreamingStopped()
    {
        StopPlayback();
        base.OnDreamingStopped();
    }

    public override void OnDetachedFromWindow()
    {
        StopPlayback();
        base.OnDetachedFromWindow();
    }

    private void StopPlayback()
    {
        var active = session;
        session = null;
        active?.Cancel();
        player?.Dispose();
        player = null;
    }

    private async Task PlayAsync(SlidePlayback view, ISharedPreferences preferences, CancellationTokenSource active)
    {
        var token = active.Token;
        const string unavailable = "AutoSlideshowの設定で再生元を選んでください。";
        try
        {
            var resolver = ContentResolver!;
            var source = preferences.GetString("source", null);
            var folder = preferences.GetString("folder", null);
            var pdf = preferences.GetString("pdf", null);
            var import = preferences.GetString("import-pdf", null);
            var name = preferences.GetString(source == "import" ? "import-title" : "pdf-title", null);
            var cache = preferences.GetString("baidu-cache", null);
            var drive = source == "baidu" && cache is not null
                ? new BaiduDrive(Path.Combine(NoBackupFilesDir!.AbsolutePath, "baidu", cache)) : null;
            List<MediaItem> Read(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                return source switch
                {
                    "local" when folder is not null => Media.Scan(resolver, Uri.Parse(folder)!, cancellation),
                    "pdf" when pdf is not null => [new MediaItem(PdfName(name), pdf, true)],
                    "import" when import is not null && File.Exists(import) => [new MediaItem(PdfName(name), import, false)],
                    "baidu" when drive is not null => drive.ReadPlaylist(),
                    _ => []
                };
            }

            await view.RunAsync(Read, resolver, CacheDir!.AbsolutePath,
                () => source == "baidu" ? "AutoSlideshowを開いて百度网盘と同期してください。" : unavailable,
                null, 0, token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            view.ShowStatus("再生元を開けません。AutoSlideshowの設定を確認してください。");
        }
        finally
        {
            if (session == active)
                session = null;
            active.Dispose();
        }
    }

    private static string PdfName(string? name) => name?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true
        ? name : "選択したPDF.pdf";
}
