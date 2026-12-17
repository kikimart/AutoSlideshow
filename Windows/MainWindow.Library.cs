using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AutoSlideshow;
using Microsoft.Win32;

namespace AutoSlideshow.Desktop;

public partial class MainWindow
{
    private LibrarySettings library = new();
    private BaiduProfile? baidu;
    private ResumePosition? resume;
    private SlidePage? shownPrimary;
    private SlidePage? shownSecondary;
    private LocalSlides? pendingSlides;

    private string DataDirectory => Path.GetDirectoryName(settingsFile)!;
    private string LibraryFile => Path.Combine(DataDirectory, "library.json");
    private string ResumeFile => Path.Combine(DataDirectory, "position.json");

    private bool SourceAvailable => library.Kind switch
    {
        SourceKind.Folder => Directory.Exists(library.Path),
        SourceKind.Pdf => File.Exists(library.Path),
        SourceKind.Baidu => baidu is not null,
        _ => false
    };

    private string? SourceId => library.Kind == SourceKind.Baidu ? baidu?.Id.ToString("N") : library.Path;

    private void ReadLibrary()
    {
        try
        {
            library = LocalSettings.Read<LibrarySettings>(LibraryFile)
                ?? new LibrarySettings(Path: File.Exists(settingsFile) ? File.ReadAllText(settingsFile) : null);
            resume = LocalSettings.Read<ResumePosition>(ResumeFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            SettingsStatus.Text = "保存済みの再生元またはページ位置を読み込めませんでした。";
        }

        if (library.BaiduCredentials is { } credentials)
        {
            try { baidu = BaiduProfile.Read(credentials); }
            catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
            {
                BaiduStatus.Text = "保存した百度の認証情報を読み込めません。もう一度入力してください。";
            }
        }
        if (baidu is { Settings: var settings })
        {
            BaiduFolder.Text = settings.Folder;
            BaiduAppKey.Text = settings.ClientId;
            BaiduSecret.Password = settings.ClientSecret;
            BaiduRefreshToken.Password = settings.RefreshToken;
        }
        UpdateLibraryControls();
    }

    private void UpdateLibraryControls()
    {
        FolderLabel.Text = library.Kind == SourceKind.Baidu
            ? baidu is null ? "百度网盘の認証情報が必要です。" : "百度网盘 " + baidu.Settings.Folder
            : library.Path ?? "画像やPDFが入ったフォルダー、またはPDFファイルを選んでください。";
        FavoriteFolderLabel.Text = library.FavoriteFolder ?? "フォルダーが未指定です。";
        StartButton.IsEnabled = SourceAvailable;
        RemoveBaiduButton.IsEnabled = library.BaiduCredentials is not null;
    }

    private void SaveLibrary(LibrarySettings updated)
    {
        LocalSettings.Save(LibraryFile, updated);
        library = updated;
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "画像とPDFのフォルダーを選ぶ" };
        if (library.Kind == SourceKind.Folder && Directory.Exists(library.Path))
            picker.InitialDirectory = library.Path!;
        if (picker.ShowDialog(this) == true)
            await SelectLocalAsync(SourceKind.Folder, picker.FolderName);
    }

    private async void ChoosePdf(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "再生するPDFを選ぶ", Filter = "PDFファイル (*.pdf)|*.pdf", CheckFileExists = true
        };
        if (library.Kind == SourceKind.Pdf && File.Exists(library.Path))
            picker.InitialDirectory = Path.GetDirectoryName(library.Path);
        if (picker.ShowDialog(this) != true)
            return;
        if (!Path.GetExtension(picker.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            SettingsStatus.Text = "PDFファイルを選んでください。";
            return;
        }
        await SelectLocalAsync(SourceKind.Pdf, picker.FileName);
    }

    private async Task SelectLocalAsync(SourceKind kind, string path)
    {
        if (!TrySavePlaybackSettings())
            return;
        try { SaveLibrary(library with { Kind = kind, Path = path }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SettingsStatus.Text = "再生元を保存できませんでした。";
            return;
        }
        UpdateLibraryControls();
        await StartAsync();
    }

    private void ChooseFavoriteFolder(object sender, RoutedEventArgs e) => PickFavoriteFolder();

    private bool PickFavoriteFolder()
    {
        var picker = new OpenFolderDialog { Title = "お気に入り画像の保存先を選ぶ" };
        if (Directory.Exists(library.FavoriteFolder))
            picker.InitialDirectory = library.FavoriteFolder!;
        if (picker.ShowDialog(this) != true)
            return false;
        try
        {
            SaveLibrary(library with { FavoriteFolder = picker.FolderName });
            UpdateLibraryControls();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            FavoriteStatus.Text = "お気に入りの保存先を記憶できませんでした。";
            return false;
        }
    }

    private async void SaveFavorite(object sender, RoutedEventArgs e)
    {
        if (shownPrimary is not { } first || SlideImage.Source is not BitmapSource firstImage)
            return;
        var second = shownSecondary;
        var secondImage = SecondSlideImage.Source as BitmapSource;
        if (!Directory.Exists(library.FavoriteFolder))
        {
            if (!paused)
                TogglePause();
            if (!PickFavoriteFolder())
                return;
        }
        var destination = library.FavoriteFolder!;
        favoriteSaving = true;
        FavoriteButton.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                FavoriteExport.Save(destination, first, firstImage);
                if (second is not null && secondImage is not null)
                    FavoriteExport.Save(destination, second, secondImage);
            });
            FavoriteStatus.Text = secondImage is null ? "お気に入りに1枚保存しました。" : "お気に入りに2枚保存しました。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            FavoriteStatus.Text = "お気に入り画像の保存を完了できませんでした。";
        }
        finally
        {
            favoriteSaving = false;
            FavoriteButton.IsEnabled = current >= 0;
        }
    }

    private void CopyCurrentPath(object sender, RoutedEventArgs e) => CopyPath(shownPrimary);
    private void CopySecondPath(object sender, RoutedEventArgs e) => CopyPath(shownSecondary);

    private void CopyPath(SlidePage? page)
    {
        if (page is null)
            return;
        try
        {
            Clipboard.SetText(page.Path);
            CopyStatus.Text = "パスをコピーしました。";
        }
        catch (ExternalException)
        {
            CopyStatus.Text = "クリップボードにコピーできませんでした。";
        }
    }

    private void UpdateFileInformation()
    {
        CurrentFileLabel.Text = shownPrimary?.Label ?? "表示履歴なし";
        OtherFileLabel.Text = shownSecondary?.Label ?? "";
        CopyCurrentButton.IsEnabled = shownPrimary is not null;
        OtherFileRow.Visibility = shownSecondary is null ? Visibility.Collapsed : Visibility.Visible;
        CopyStatus.Text = "";
    }

    private void RememberPage(SlidePage page)
    {
        if (SourceId is not { } source)
            return;
        if (screenSaver)
            return;
        var position = new ResumePosition(library.Kind, source, page.Path, page.Page);
        if (position == resume)
            return;
        try
        {
            LocalSettings.Save(ResumeFile, position);
            resume = position;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CopyStatus.Text = "再開位置を保存できませんでした。";
        }
    }

    private int FindResumeIndex(LocalSlides loaded)
    {
        var comparison = library.Kind == SourceKind.Baidu ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var restored = resume is { } previous && previous.Kind == library.Kind &&
            string.Equals(previous.Source, SourceId, comparison)
            ? loaded.Find(previous.Path, previous.Page) : -1;
        return restored >= 0 ? restored : IsCollage ? 0 : automaticOrder.Next(playbackOptions.Order, -1,
            PageNavigation.AutomaticStep(IsSpread), loaded.Count);
    }

    private async void UseBaidu(object sender, RoutedEventArgs e)
    {
        var folder = BaiduFolder.Text.Trim().TrimEnd('/');
        var settings = new BaiduSettings(folder.Length == 0 ? "/" : folder, BaiduAppKey.Text.Trim(),
            BaiduSecret.Password.Trim(), BaiduRefreshToken.Password.Trim());
        if (!settings.Folder.StartsWith('/') || settings.ClientId.Length == 0 ||
            settings.ClientSecret.Length == 0 || settings.RefreshToken.Length == 0)
        {
            BaiduStatus.Text = "フォルダーは / から始め、認証情報をすべて入力してください。";
            return;
        }
        if (!TrySavePlaybackSettings())
            return;

        var profile = baidu?.Settings == settings ? baidu : new BaiduProfile(Guid.NewGuid(), settings);
        try
        {
            SaveLibrary(library with { Kind = SourceKind.Baidu, BaiduCredentials = profile.Protect() });
            baidu = profile;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            BaiduStatus.Text = "百度の認証情報を保存できませんでした。";
            return;
        }
        BaiduStatus.Text = "";
        UpdateLibraryControls();
        await StartAsync();
    }

    private async Task SyncBaiduAsync(BaiduDrive drive, BaiduProfile profile, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMinutes(10);
            try
            {
                await drive.SyncAsync(profile.Settings, updated =>
                {
                    token.ThrowIfCancellationRequested();
                    profile = profile with { Settings = updated };
                    SaveLibrary(library with { BaiduCredentials = profile.Protect() });
                    baidu = profile;
                    BaiduRefreshToken.Password = updated.RefreshToken;
                }, token);
                var latest = await ReadBaiduDeckAsync(drive, token);
                token.ThrowIfCancellationRequested();
                if (slides is { Count: > 0 })
                {
                    pendingSlides = latest;
                }
                else if (latest.Count > 0)
                {
                    slides = latest;
                    await ShowAsync(FindResumeIndex(latest), 1, automatic: false);
                }
                else
                {
                    ShowPlayerMessage("百度のフォルダーに対応する画像やPDFがありません。");
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            catch (Exception)
            {
                delay = TimeSpan.FromMinutes(1);
                if (current < 0)
                    ShowPlayerMessage("百度と同期できません。通信状態と認証情報を確認してください。");
            }
            try { await Task.Delay(delay, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private Task<LocalSlides> ReadBaiduDeckAsync(BaiduDrive drive, CancellationToken token) =>
        Task.Run(() => LocalSlides.ScanAsync(drive.ReadPlaylist(), token, IsCollage), token);

    private void ShowPlayerMessage(string text)
    {
        PlayerStatus.Text = text;
        PlayerStatus.Visibility = Visibility.Visible;
    }
}
