using AutoSlideshow;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AutoSlideshow.Desktop;

public partial class MainWindow : Window
{
    private static readonly Geometry PauseGlyph = Geometry.Parse("M 3,2 H 7 V 16 H 3 Z M 11,2 H 15 V 16 H 11 Z");
    private static readonly Geometry PlayGlyph = Geometry.Parse("M 4,2 L 16,9 L 4,16 Z");
    private readonly DispatcherTimer timer = new();
    private readonly SemaphoreSlim renderGate = new(1);
    private readonly string settingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoSlideshow", "Windows", "folder.txt");
    private readonly SlideTransition slideTransition;
    private PlaybackOptions playbackOptions = new();
    private string PlaybackSettingsFile => Path.Combine(Path.GetDirectoryName(settingsFile)!, "playback.json");
    private LocalSlides? slides;
    private CancellationTokenSource? session;
    private CancellationTokenSource? render;
    private Rect settingsBounds;
    private TimeSpan remaining;
    private long timerStarted;
    private int current = -1;
    private int? requested;
    private bool automaticRender;
    private bool playing;
    private bool paused;
    private bool IsPreview => playbackOptions.Spread == SpreadMode.Preview;
    private readonly PreviewSequence previewSequence = new();
    private bool IsCollage => playbackOptions.Spread == SpreadMode.Collage;
    private bool IsSpread => playbackOptions.Spread is SpreadMode.Horizontal or SpreadMode.Vertical;
    private bool favoriteSaving;
    private AutomaticOrder automaticOrder = new();
    private readonly MonitorBrightness monitorBrightness = new();

    public MainWindow()
    {
        InitializeComponent();
        Activated += OnWindowActivated;
        Activated += (_, _) => ApplyPlaybackBrightness();
        Deactivated += (_, _) => monitorBrightness.Dispose();
        slideTransition = new SlideTransition(SlideLayer, SlideImage, SecondSlideImage, OldSlideLayer, OldSlideImage, OldSecondSlideImage);
        TransitionChoice.ItemsSource = PlaybackOptions.EffectNames;
        SpreadChoice.ItemsSource = PlaybackOptions.SpreadNames;
        CollageCountChoice.ItemsSource = CollageLayout.Counts;
        CollageStyleChoice.ItemsSource = CollageLayout.StyleNames;
        SpreadChoice.SelectionChanged += (_, _) =>
            CollageCountChoice.IsEnabled = CollageStyleChoice.IsEnabled = SpreadChoice.SelectedIndex == (int)SpreadMode.Collage;
        OrderChoice.ItemsSource = AutomaticOrder.Names;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            remaining = TimeSpan.Zero;
            Navigate(PageNavigation.AutomaticStep(IsSpread), automatic: true);
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        ReadPlaybackSettings();
        RefreshAutoStart();
        ReadLibrary();
        if (screenSaver && !SourceAvailable)
        {
            Close();
            return;
        }
        if (SourceAvailable && !configureOnly)
            await StartAsync();
        else if (!SourceAvailable && (SourceId is not null || library.Kind == SourceKind.Baidu))
            SettingsStatus.Text = "保存済みの再生元を開けません。設定を確認してください。";
        importReady = !screenSaver && !configureOnly;
        if (IsActive)
            OnWindowActivated(this, EventArgs.Empty);
    }

    private void OpenReleases(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/kikimart/AutoSlideshow/releases") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "GitHubを開けるブラウザーが見つかりません。", "AutoSlideshow");
        }
    }

    private void OpenHelp(object sender, RoutedEventArgs e)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Help.html");
        try
        {
            if (!File.Exists(path))
                throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "HTMLヘルプを開けませんでした。", "AutoSlideshow");
        }
    }

    private void ReadPlaybackSettings()
    {
        try
        {
            playbackOptions = PlaybackOptions.Read(PlaybackSettingsFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            PlaybackStatus.Text = "保存済みの再生設定を読み込めません。初期設定で再生します。";
        }
        FillPlaybackSettings();
    }

    private void FillPlaybackSettings()
    {
        SlideSeconds.Text = playbackOptions.Seconds.ToString("0.###");
        TransitionChoice.SelectedIndex = (int)playbackOptions.Effect;
        SpreadChoice.SelectedIndex = (int)playbackOptions.Spread;
        CollageCountChoice.SelectedItem = playbackOptions.CollageCount;
        CollageStyleChoice.SelectedIndex = (int)playbackOptions.CollageStyle;
        OrderChoice.SelectedIndex = (int)playbackOptions.Order;
        NoDimming.IsChecked = playbackOptions.Brightness < 0;
        HardwareBrightness.IsChecked = playbackOptions.UseHardwareBrightness;
        Brightness.Value = playbackOptions.Brightness < 0 ? 100 : playbackOptions.Brightness;
    }

    private void SavePlaybackSettings(object sender, RoutedEventArgs e) => TrySavePlaybackSettings(explicitSave: true);

    private bool TrySavePlaybackSettings(bool explicitSave = false)
    {
        if (!SlideTime.TryParse(SlideSeconds.Text, out var seconds))
        {
            PlaybackStatus.Text = "表示時間は0.1〜600秒で入力してください（小数第3位まで）。";
            SlideSeconds.Focus();
            return false;
        }

        var effect = (SlideEffect)TransitionChoice.SelectedIndex;
        var spread = (SpreadMode)SpreadChoice.SelectedIndex;
        var updated = new PlaybackOptions(seconds, Enum.IsDefined(effect) ? effect : SlideEffect.None,
            NoDimming.IsChecked == true ? -1 : (int)Brightness.Value,
            Enum.IsDefined(spread) ? spread : SpreadMode.Single, HardwareBrightness.IsChecked == true,
            (PlaybackOrder)Math.Max(0, OrderChoice.SelectedIndex),
            CollageCountChoice.SelectedItem is int count ? count : CollageLayout.DefaultCount,
            (CollageStyle)Math.Max(0, CollageStyleChoice.SelectedIndex));
        try
        {
            if (explicitSave || updated != playbackOptions)
                updated.Save(PlaybackSettingsFile);
            playbackOptions = updated;
            PlaybackStatus.Text = explicitSave ? "再生設定を保存しました。" : "";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PlaybackStatus.Text = "再生設定を保存できませんでした。";
            return false;
        }
    }

    private void RefreshAutoStart()
    {
        try
        {
            AutoStartCheckBox.IsChecked = SignInStartup.IsEnabled();
            AutoStartCheckBox.IsEnabled = true;
            StartupStatus.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AutoStartCheckBox.IsEnabled = false;
            StartupStatus.Text = "自動起動の設定を確認できませんでした。";
        }
    }

    private void ChangeAutoStart(object sender, RoutedEventArgs e)
    {
        try
        {
            SignInStartup.SetEnabled(AutoStartCheckBox.IsChecked == true);
            StartupStatus.Text = "";
        }
        catch (InvalidOperationException error)
        {
            RefreshAutoStart();
            StartupStatus.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RefreshAutoStart();
            StartupStatus.Text = "自動起動の設定を変更できませんでした。";
        }
    }

    private async void Replay(object sender, RoutedEventArgs e)
    {
        if (TrySavePlaybackSettings())
            await StartAsync();
    }

    private async Task StartAsync()
    {
        if (!SourceAvailable)
        {
            SettingsStatus.Text = "再生元を開けません。設定を確認してください。";
            return;
        }

        StopPlayback();
        automaticOrder = new AutomaticOrder();
        previewSequence.Reset();
        settingsBounds = new Rect(Left, Top, Width, Height);
        SettingsStatus.Text = "";
        Title = "AutoSlideshow";
        Settings.Visibility = Visibility.Collapsed;
        Player.Visibility = Visibility.Visible;
        PlayerStatus.Text = "読み込み中…";
        PlayerStatus.Visibility = Visibility.Visible;
        playing = true;
        paused = false;
        current = -1;
        requested = null;
        shownPrimary = shownSecondary = null;
        pendingSlides = null;
        UpdateFileInformation();
        FavoriteStatus.Text = "";
        ConfigureSpread();
        remaining = playbackOptions.Duration;
        UpdateControls();
        Fullscreen.Enter(this, keepDisplayAwake: !screenSaver);
        ApplyPlaybackBrightness();
        Player.Focus();

        var active = new CancellationTokenSource();
        session = active;
        var token = active.Token;
        try
        {
            LocalSlides loaded;
            if (library.Kind == SourceKind.Baidu && baidu is { } profile)
            {
                var drive = new BaiduDrive(Path.Combine(DataDirectory, "baidu", profile.Id.ToString("N")));
                try { loaded = await ReadBaiduDeckAsync(drive, token); }
                catch (Exception error) when (error is IOException or JsonException) { loaded = new LocalSlides(); }
                token.ThrowIfCancellationRequested();
                slides = loaded;
                if (loaded.Count == 0)
                    ShowPlayerMessage(screenSaver ? "AutoSlideshowを開いて百度网盘と同期してください。" : "百度网盘から同期しています…");
                else
                    await ShowAsync(FindResumeIndex(loaded), 1, automatic: false);

                if (!token.IsCancellationRequested && !screenSaver)
                    _ = SyncBaiduAsync(drive, profile, token);
                return;
            }

            var path = library.Path!;
            var favoriteFolder = library.FavoriteFolder;
            var isPdf = library.Kind == SourceKind.Pdf;
            loaded = await Task.Run(() => LocalSlides.ScanAsync(isPdf
                ? [new MediaItem(path, path, true)] : LocalSlides.FromFolder(path, favoriteFolder), token, IsCollage), token);
            token.ThrowIfCancellationRequested();
            slides = loaded;
            if (loaded.Count == 0)
                ShowPlayerMessage("表示できる画像やPDFがありません。Escで設定に戻れます。");
            else
                await ShowAsync(FindResumeIndex(loaded), 1, automatic: false);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            PlayerStatus.Text = "フォルダーを読み込めません。Escで設定に戻れます。";
            PlayerStatus.Visibility = Visibility.Visible;
        }
    }

    private void ConfigureSpread()
    {
        var columns = playbackOptions.Spread == SpreadMode.Horizontal ? 2 : 1;
        var rows = playbackOptions.Spread == SpreadMode.Vertical ? 2 : 1;
        SlideLayer.Columns = OldSlideLayer.Columns = columns;
        SlideLayer.Rows = OldSlideLayer.Rows = rows;
        var visibility = IsSpread ? Visibility.Visible : Visibility.Collapsed;
        SecondSlideImage.Visibility = OldSecondSlideImage.Visibility = visibility;
        SlideLayer.Margin = OldSlideLayer.Margin = new Thickness(0, 0, 0, IsPreview ? 162 : 0);
        PreviousPreviewImage.Source = NextPreviewImage.Source = null;
    }

    private void ClickPreview(object sender, MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Image { Source: not null })
            return;

        e.Handled = true;
        Navigate(ReferenceEquals(sender, PreviousPreviewImage) ? -1 : 1);
    }

    private async void Navigate(int step, bool automatic = false)
    {
        if (!playing || (automatic && paused))
            return;

        if (!IsPreview && pendingSlides is { } replacement && render is null)
        {
            slides = replacement;
            pendingSlides = null;
            if (replacement.Count == 0)
            {
                current = -1;
                shownPrimary = shownSecondary = null;
                slideTransition.Clear();
                UpdateFileInformation();
                UpdateControls();
                ShowPlayerMessage("百度のフォルダーに対応する画像やPDFがありません。");
                return;
            }

            var anchored = shownPrimary is { } visible ? replacement.Find(visible.Path, visible.Page) : -1;
            await ShowAsync(anchored < 0 ? 0 : NextPage(anchored, step, replacement.Count, automatic), Math.Sign(step), automatic);
            return;
        }

        if (slides is not { Count: > 0 } list || current < 0)
            return;
        if (list.Count == 1)
        {
            ArmTimer(playbackOptions.Duration);
            return;
        }
        if (IsPreview)
        {
            if (render is null && (step < 0 ? previewSequence.Previous : previewSequence.Next) is int planned)
                await ShowAsync(planned, Math.Sign(step), automatic);
            return;
        }
        var origin = requested ?? current;
        await ShowAsync(NextPage(origin, step, list.Count, automatic), Math.Sign(step), automatic);
    }

    private int NextPage(int index, int step, int count, bool automatic) => IsCollage ? CollageLayout.Advance(index, Math.Sign(step), count, playbackOptions.CollageCount) : automatic
        ? automaticOrder.Next(playbackOptions.Order, index, step, count)
        : PageNavigation.Advance(index, step, count);

    private async Task ShowAsync(int index, int direction, bool automatic)
    {
        if (session is null || slides is not { } list)
            return;

        if (IsCollage)
            index = CollageLayout.Start(index, playbackOptions.CollageCount);
        timer.Stop();
        render?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        render = request;
        requested = index;
        automaticRender = automatic;
        var token = request.Token;
        var dpi = VisualTreeHelper.GetDpi(this);
        var spread = playbackOptions.Spread;
        var width = Math.Max(1, (int)(ActualWidth * dpi.DpiScaleX) / (spread == SpreadMode.Horizontal ? 2 : 1));
        var height = Math.Max(1, (int)(ActualHeight * dpi.DpiScaleY) / (spread == SpreadMode.Vertical ? 2 : 1));
        try
        {
            await renderGate.WaitAsync(token);
            try
            {
                for (var attempts = 0; attempts < list.Count; attempts++, index = NextPage(index, direction, list.Count, false))
                {
                    token.ThrowIfCancellationRequested();
                    BitmapSource bitmap;
                    try
                    {
                        var page = index;
                        bitmap = IsCollage
                            ? await list.RenderCollageAsync(page, width, height, playbackOptions.CollageCount, playbackOptions.CollageStyle, token)
                            : await Task.Run(() => list.RenderAsync(page, width, height, token), token);
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        continue;
                    }

                    BitmapSource? second = null;
                    if (IsSpread && index + 1 < list.Count)
                    {
                        try
                        {
                            var page = index + 1;
                            second = await Task.Run(() => list.RenderAsync(page, width, height, token), token);
                        }
                        catch (Exception) when (!token.IsCancellationRequested) { }
                    }
                    token.ThrowIfCancellationRequested();
                    var transitionTime = slideTransition.Present(bitmap, second, playbackOptions.Effect, direction);
                    PlayerStatus.Visibility = Visibility.Collapsed;
                    current = index;
                    shownPrimary = list.Describe(index);
                    shownSecondary = second is null ? null : list.Describe(index + 1);
                    if (IsPreview && list.Count > 1)
                    {
                        automaticRender = false;
                        PreviousPreviewImage.Source = NextPreviewImage.Source = null;
                        previewSequence.Present(index, direction, false,
                            () => automaticOrder.Next(playbackOptions.Order, index, 1, list.Count));
                        var before = await ReadPreviewAsync(list, previewSequence.Previous, token);
                        var after = await ReadPreviewAsync(list, previewSequence.Next, token);
                        token.ThrowIfCancellationRequested();
                        PreviousPreviewImage.Source = before;
                        NextPreviewImage.Source = after;
                    }
                    UpdateFileInformation();
                    RememberPage(shownPrimary);
                    UpdateControls();
                    ArmTimer(playbackOptions.Duration + (paused ? TimeSpan.Zero : transitionTime));
                    return;
                }
            }
            finally
            {
                renderGate.Release();
            }
            if (current < 0)
            {
                PlayerStatus.Text = "表示できる画像やPDFがありません。Escで設定に戻れます。";
                PlayerStatus.Visibility = Visibility.Visible;
            }
            else
            {
                ArmTimer(playbackOptions.Duration);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            if (render == request)
            {
                render = null;
                requested = null;
                automaticRender = false;
            }
        }
    }

    private static async Task<BitmapSource?> ReadPreviewAsync(LocalSlides list, int? index, CancellationToken token)
    {
        if (index is not int page)
            return null;
        try { return await Task.Run(() => list.RenderAsync(page, 240, 144, token), token); }
        catch (Exception) when (!token.IsCancellationRequested) { return null; }
    }

    private void ArmTimer(TimeSpan time)
    {
        remaining = time;
        if (!paused && playing && slides is { Count: > 0 })
        {
            timer.Interval = time > TimeSpan.Zero ? time : TimeSpan.FromMilliseconds(1);
            timerStarted = Stopwatch.GetTimestamp();
            timer.Start();
        }
    }

    private void TogglePause()
    {
        if (current < 0)
            return;
        paused = !paused;
        if (paused)
        {
            if (timer.IsEnabled)
            {
                remaining -= Stopwatch.GetElapsedTime(timerStarted);
                timer.Stop();
            }
            if (slideTransition.Finish() && remaining > playbackOptions.Duration)
                remaining = playbackOptions.Duration;
            if (automaticRender)
            {
                render?.Cancel();
                requested = null;
                automaticRender = false;
            }
        }
        else if (render is null || (render.IsCancellationRequested && requested is null))
        {
            ArmTimer(remaining);
        }
        UpdateControls();
    }

    private void UpdateControls()
    {
        var count = slides?.Count ?? 0;
        NextButton.IsEnabled = current >= 0 && count > 1;
        PreviousButton.IsEnabled = NextButton.IsEnabled && (!IsPreview || previewSequence.Previous.HasValue);
        var spread = IsSpread;
        PreviousTwoButton.Visibility = NextTwoButton.Visibility = spread ? Visibility.Visible : Visibility.Collapsed;
        PreviousTwoButton.IsEnabled = NextTwoButton.IsEnabled = current >= 0 && count > 2;
        FavoriteButton.IsEnabled = current >= 0 && !favoriteSaving;
        PauseButton.IsEnabled = current >= 0;
        PauseIcon.Data = paused ? PlayGlyph : PauseGlyph;
        AutomationProperties.SetName(PauseButton, paused ? "再開" : "一時停止");
        var end = IsCollage ? current + Math.Min(count - current, playbackOptions.CollageCount) : current + (shownSecondary is null ? 1 : 2);
        var pages = end == current + 1 ? $"{end}" : $"{current + 1}–{end}";
        PageCounter.Text = current < 0 ? "— / —" : $"{pages} / {count}" + (paused ? "　·　一時停止中" : "");
    }

    private void ApplyPlaybackBrightness()
    {
        if (!playing)
            return;
        var brightness = playbackOptions.Brightness;
        var hardware = brightness > 0 && playbackOptions.UseHardwareBrightness && IsActive && monitorBrightness.Apply(this, brightness);
        BrightnessVeil.Opacity = hardware || brightness < 0 ? 0 : 1 - brightness / 100d;
    }

    private void StopPlayback()
    {
        monitorBrightness.Dispose();
        timer.Stop();
        render?.Cancel();
        var previous = session;
        session = null;
        previous?.Cancel();
        previous?.Dispose();
        slides = pendingSlides = null;
        slideTransition.Clear();
        playing = false;
    }

    private void ShowSettings()
    {
        StopPlayback();
        Fullscreen.Leave(this, settingsBounds);
        Player.Visibility = Visibility.Collapsed;
        Title = "AutoSlideshow — 設定";
        Settings.Visibility = Visibility.Visible;
        Settings.ScrollToTop();
        FillPlaybackSettings();
        UpdateFileInformation();
        RefreshAutoStart();
        ChooseFolderButton.Focus();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (screenSaver)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (!playing)
            return;
        switch (e.Key)
        {
            case Key.Escape: ShowSettings(); break;
            case Key.Left: Navigate(-1); break;
            case Key.Right: Navigate(1); break;
            case Key.Space: TogglePause(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Previous(object sender, RoutedEventArgs e) => Navigate(-1);
    private void Next(object sender, RoutedEventArgs e) => Navigate(1);
    private void PreviousTwo(object sender, RoutedEventArgs e) => Navigate(-2);
    private void NextTwo(object sender, RoutedEventArgs e) => Navigate(2);
    private void TogglePlayback(object sender, RoutedEventArgs e) => TogglePause();
    private void ClickSlide(object sender, MouseButtonEventArgs e) => TogglePause();
    private void ExitPlayer(object sender, RoutedEventArgs e) => ShowSettings();

    protected override void OnClosed(EventArgs e)
    {
        StopPlayback();
        Fullscreen.AllowDisplaySleep();
        base.OnClosed(e);
    }

}
