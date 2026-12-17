using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Provider;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

namespace AutoSlideshow;

[Activity(Name = "com.autoslideshow.player.MainActivity", Label = "AutoSlideshow", MainLauncher = true, Exported = true,
    LaunchMode = Android.Content.PM.LaunchMode.SingleTask,
    ScreenOrientation = Android.Content.PM.ScreenOrientation.FullSensor,
    Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation |
        Android.Content.PM.ConfigChanges.ScreenSize | Android.Content.PM.ConfigChanges.KeyboardHidden)]
public partial class MainActivity : Activity
{
    private const int PickFolder = 1;
    private const int PickPdf = 2;
    private const int PickFavorites = 3;
    private AndroidPage? displayed;
    private AndroidPage? displayedSecond;
    private static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(10);
    private ISharedPreferences preferences = null!;
    private CancellationTokenSource? playback;
    private SlidePlayback? player;
    private bool settingsOpen;
    private bool started;
    private Action? refreshStartupStatus;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        preferences = GetSharedPreferences("player", FileCreationMode.Private)!;
    }

    protected override void OnStart()
    {
        base.OnStart();
        started = true;
        if (!settingsOpen)
            StartPlayback();
    }

    protected override void OnResume()
    {
        base.OnResume();
        refreshStartupStatus?.Invoke();
        clipboardPending = !linkBusy;
        Window?.DecorView.Post(CheckClipboard);
    }

    protected override void OnStop()
    {
        started = false;
        StopPlayback();
        base.OnStop();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus && !settingsOpen)
            SetFullscreen(true);
        if (hasFocus)
            Window?.DecorView.Post(CheckClipboard);
    }

    public override void OnBackPressed()
    {
        if (!settingsOpen)
            ShowSettings();
        else if (preferences.Contains("source"))
            StartPlayback();
        else
            Finish();
    }

    private void ShowSettings(string? status = null)
    {
        StopPlayback();
        settingsOpen = true;
        SetFullscreen(false);
        ApplyBrightness(-1);
        var form = NewForm();
        form.AddView(new TextView(this) { Text = "AutoSlideshow", TextSize = 28 });
        form.AddView(new TextView(this)
        {
            Text = status ?? "フォルダーを選ぶと自動再生します。再生中は画面の長押しで設定を開けます。"
        });
        AddButton(form, "端末のフォルダーを選ぶ", () => OpenPicker(PickFolder));
        AddButton(form, "PDFを1件選ぶ", () => OpenPicker(PickPdf));
        AddButton(form, "PDFのQRコードを読む", ScanQrCode);
        AddButton(form, "お気に入りの保存先を選ぶ", () => OpenPicker(PickFavorites));
        form.AddView(new TextView(this)
        {
            Text = "お気に入りの保存先  " + (preferences.GetString("favorites-title", null) ?? "未指定")
        });
        AddDisplayedFile(form, displayed);
        if (displayedSecond is not null)
            AddDisplayedFile(form, displayedSecond);
        AddButton(form, "百度网盘を設定", ShowBaiduSettings);
        AddButton(form, "ヘルプを開く", () => StartActivity(new Intent(this, typeof(HelpActivity))));
        AddButton(form, "最新版をダウンロード", OpenReleases);
        AddSlideSettings(form);
        AddButton(form, "スクリーンセーバーの設定", () =>
        {
            try
            {
                using var intent = new Intent(Android.Provider.Settings.ActionDreamSettings);
                StartActivity(intent);
            }
            catch (ActivityNotFoundException)
            {
                Toast.MakeText(this, "この端末ではスクリーンセーバー設定を開けません。", ToastLength.Long)?.Show();
            }
        });
        AddStartupSettings(form);
        if (preferences.Contains("source"))
            AddButton(form, "再生する", StartPlayback);
    }

    private void AddStartupSettings(LinearLayout form)
    {
        var enabled = new CheckBox(this) { Text = "端末の起動時に自動起動" };
        var status = new TextView(this);
        Button? homeButton = null;
        form.AddView(enabled);
        form.AddView(status);
        if (DeviceStartup.NeedsHome)
        {
            homeButton = new Button(this) { Text = "標準のホームアプリを選ぶ" };
            homeButton.Click += (_, _) =>
            {
                try
                {
                    using var intent = new Intent(Android.Provider.Settings.ActionHomeSettings);
                    StartActivity(intent);
                }
                catch (ActivityNotFoundException)
                {
                    status.Text = "端末の設定で「標準のアプリ」からホームアプリを選んでください。";
                }
            };
            form.AddView(homeButton);
        }

        void Refresh()
        {
            try
            {
                enabled.Checked = DeviceStartup.IsEnabled(this);
                if (homeButton is not null)
                    homeButton.Visibility = enabled.Checked ? ViewStates.Visible : ViewStates.Gone;
                status.Text = !enabled.Checked ? "" : DeviceStartup.NeedsHome
                    ? DeviceStartup.IsDefaultHome(this)
                        ? "標準ホームに設定済みです。端末起動後、ホームが表示されると再生します。"
                        : "自動起動には標準ホームとして AutoSlideshow を選んでください。ホーム操作でもこのアプリが開きます。"
                    : "端末の起動完了後、保存済みの再生元を開きます。";
            }
            catch (Exception)
            {
                status.Text = "自動起動の状態を確認できませんでした。";
            }
        }

        enabled.Click += (_, _) =>
        {
            try
            {
                DeviceStartup.SetEnabled(this, enabled.Checked);
                Refresh();
            }
            catch (Exception)
            {
                Refresh();
                status.Text = "自動起動の設定を変更できませんでした。";
            }
        };
        refreshStartupStatus = Refresh;
        Refresh();
    }

    private void OpenReleases()
    {
        try
        {
            using var intent = new Intent(Intent.ActionView, Uri.Parse("https://github.com/kikimart/AutoSlideshow/releases"));
            StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            Toast.MakeText(this, "GitHubを開けるブラウザーが見つかりません。", ToastLength.Long)?.Show();
        }
    }

    private void AddSlideSettings(LinearLayout form)
    {
        var options = SlideOptions.Read(preferences);
        form.AddView(new TextView(this) { Text = "スライドショーの設定", TextSize = 22 });

        var seconds = new EditText(this)
        {
            Id = View.GenerateViewId(),
            InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal,
            Text = (options.DurationMilliseconds / 1000m).ToString("0.###")
        };
        seconds.SetSingleLine(true);
        form.AddView(new TextView(this) { Text = "表示時間（0.1〜600秒）", LabelFor = seconds.Id });
        form.AddView(seconds);

        var effect = new Spinner(this) { Id = View.GenerateViewId() };
        var choices = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem,
            SlideOptions.EffectNames);
        choices.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        effect.Adapter = choices;
        effect.SetSelection((int)options.Effect);
        form.AddView(new TextView(this) { Text = "切り替え効果", LabelFor = effect.Id });
        form.AddView(effect);

        var spread = new Spinner(this) { Id = View.GenerateViewId() };
        var spreadChoices = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem,
            SlideOptions.SpreadNames);
        spreadChoices.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spread.Adapter = spreadChoices;
        spread.SetSelection((int)options.Spread);
        form.AddView(new TextView(this) { Text = "ページの並べ方", LabelFor = spread.Id });
        form.AddView(spread);

        var collageCount = new Spinner(this) { Id = View.GenerateViewId() };
        var countChoices = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem,
            CollageLayout.Counts.Select(count => $"{count}枚").ToArray());
        countChoices.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        collageCount.Adapter = countChoices;
        collageCount.SetSelection(options.CollageCount - CollageLayout.MinCount);
        collageCount.Enabled = options.Spread == SpreadMode.Collage;
        form.AddView(new TextView(this) { Text = "組写真の枚数", LabelFor = collageCount.Id });
        form.AddView(collageCount);

        var collageStyle = new Spinner(this) { Id = View.GenerateViewId() };
        var styleChoices = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, CollageLayout.StyleNames);
        styleChoices.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        collageStyle.Adapter = styleChoices;
        collageStyle.SetSelection((int)options.CollageStyle);
        collageStyle.Enabled = collageCount.Enabled;
        spread.ItemSelected += (_, args) =>
        {
            collageCount.Enabled = args.Position == (int)SpreadMode.Collage;
            collageStyle.Enabled = collageCount.Enabled;
        };
        form.AddView(new TextView(this) { Text = "組写真のレイアウト", LabelFor = collageStyle.Id });
        form.AddView(collageStyle);

        var order = new Spinner(this);
        var orderChoices = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, AutomaticOrder.Names);
        orderChoices.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        order.Adapter = orderChoices;
        order.SetSelection((int)options.Order);
        form.AddView(new TextView(this) { Text = "自動送りの順序" });
        form.AddView(order);

        var useSystem = new CheckBox(this)
        {
            Text = "端末の明るさを使う",
            Checked = options.Brightness < 0
        };
        var brightness = new SeekBar(this)
        {
            Id = View.GenerateViewId(),
            Max = 99,
            Progress = options.Brightness < 0 ? 49 : Math.Max(0, options.Brightness - 1),
            Enabled = !useSystem.Checked
        };
        var brightnessLabel = new TextView(this)
        {
            Text = $"明るさ {brightness.Progress + 1}%",
            LabelFor = brightness.Id
        };
        brightness.ProgressChanged += (_, _) => brightnessLabel.Text = $"明るさ {brightness.Progress + 1}%";
        useSystem.CheckedChange += (_, _) => brightness.Enabled = !useSystem.Checked;
        form.AddView(useSystem);
        form.AddView(brightnessLabel);
        form.AddView(brightness);

        var status = new TextView(this);
        form.AddView(status);
        AddButton(form, "再生設定を保存", () =>
        {
            if (!SlideTime.TryParse(seconds.Text, out var duration))
            {
                status.Text = "表示時間は0.1〜600秒で入力してください（小数第3位まで）。";
                return;
            }

            var updated = new SlideOptions((int)(duration * 1000), (SlideEffect)effect.SelectedItemPosition,
                useSystem.Checked ? -1 : brightness.Progress + 1, (SpreadMode)spread.SelectedItemPosition, (PlaybackOrder)order.SelectedItemPosition,
                CollageLayout.Counts[Math.Max(0, collageCount.SelectedItemPosition)],
                (CollageStyle)Math.Max(0, collageStyle.SelectedItemPosition));
            status.Text = updated.Save(preferences) ? "再生設定を保存しました。" : "設定を保存できませんでした。";
        });
    }

    private void ApplyBrightness(int percentage)
    {
        if (Window is not { } window || window.Attributes is not { } attributes)
            return;
        attributes.ScreenBrightness = percentage < 0 ? -1f : percentage / 100f;
        window.Attributes = attributes;
    }

    private void ShowBaiduSettings()
    {
        var saved = ReadBaiduSettings();
        var form = NewForm();
        form.AddView(new TextView(this) { Text = "百度网盘", TextSize = 28 });
        form.AddView(new TextView(this)
        {
            Text = "百度开放平台の同じアプリで発行した更新トークンを入力してください。認証情報はこの端末に暗号化して保存します。"
        });
        var folder = AddField(form, "フォルダー（例 /AutoSlideshow）", saved?.Folder ?? "/", false);
        var clientId = AddField(form, "App Key / Client ID", saved?.ClientId, false);
        var clientSecret = AddField(form, "Secret Key / Client Secret", saved?.ClientSecret, true);
        var refresh = AddField(form, "Refresh Token", saved?.RefreshToken, true);
        var status = new TextView(this);
        form.AddView(status);
        AddButton(form, "保存して再生する", () =>
        {
            var path = (folder.Text ?? "").Trim().TrimEnd('/');
            if (path.Length == 0)
                path = "/";
            var settings = new BaiduSettings(path, clientId.Text!.Trim(), clientSecret.Text!.Trim(),
                refresh.Text!.Trim());
            if (!path.StartsWith('/') || settings.ClientId.Length == 0 ||
                settings.ClientSecret.Length == 0 || settings.RefreshToken.Length == 0)
            {
                status.Text = "「/」から始まるフォルダーパスと、すべての認証項目を入力してください。";
                return;
            }

            try
            {
                var cache = saved == settings ? preferences.GetString("baidu-cache", null) : null;
                using var editor = preferences.Edit()!;
                editor.PutString("baidu", SecretStore.Encrypt(settings));
                editor.PutString("baidu-cache", cache ?? Guid.NewGuid().ToString("N"));
                editor.PutString("source", "baidu");
                if (!editor.Commit())
                    throw new IOException();
                StartPlayback();
            }
            catch (Exception)
            {
                status.Text = "認証情報を保存できませんでした。";
            }
        });
        if (saved is not null || preferences.Contains("baidu"))
            AddButton(form, "百度の認証情報を削除", () =>
            {
                new AlertDialog.Builder(this)
                    .SetMessage("この端末の百度認証情報を削除しますか？")!
                    .SetNegativeButton("キャンセル", (_, _) => { })!
                    .SetPositiveButton("削除", (_, _) =>
                    {
                        using var editor = preferences.Edit()!;
                        editor.Remove("baidu");
                        editor.Remove("baidu-cache");
                        if (preferences.GetString("source", null) == "baidu")
                        {
                            if (preferences.Contains("folder"))
                                editor.PutString("source", "local");
                            else if (preferences.Contains("pdf"))
                                editor.PutString("source", "pdf");
                            else
                                editor.Remove("source");
                        }
                        editor.Apply();
                        ShowSettings();
                    })!.Show();
            });
        AddButton(form, "戻る", () => ShowSettings());
    }

    private BaiduSettings? ReadBaiduSettings()
    {
        try
        {
            var value = preferences.GetString("baidu", null);
            return value is null ? null : SecretStore.Decrypt(value);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private LinearLayout NewForm()
    {
        refreshStartupStatus = null;
        var scroll = new ScrollView(this) { FillViewport = true };
        scroll.SetFitsSystemWindows(true);
        var padding = (int)(24 * Resources!.DisplayMetrics!.Density);
        var form = new LinearLayout(this) { Orientation = Orientation.Vertical };
        form.SetPadding(padding, padding, padding, padding);
        scroll.AddView(form);
        SetContentView(scroll);
        return form;
    }

    private void AddButton(LinearLayout form, string title, Action click)
    {
        var button = new Button(this) { Text = title };
        button.Click += (_, _) => click();
        form.AddView(button);
    }

    private EditText AddField(LinearLayout form, string title, string? value, bool secret)
    {
        var field = new EditText(this);
        field.SetSingleLine(true);
        field.InputType = InputTypes.ClassText |
            (secret ? InputTypes.TextVariationPassword : InputTypes.TextVariationVisiblePassword);
        if (secret && OperatingSystem.IsAndroidVersionAtLeast(26))
            field.ImportantForAutofill = ImportantForAutofill.No;
        field.Text = value ?? "";
        form.AddView(new TextView(this) { Text = title, LabelFor = field.Id = View.GenerateViewId() });
        form.AddView(field);
        return field;
    }

    private void AddDisplayedFile(LinearLayout form, AndroidPage? page)
    {
        if (page is null)
            return;
        var row = new LinearLayout(this);
        var title = new TextView(this) { Text = page.Label, Gravity = GravityFlags.CenterVertical };
        row.AddView(title, new LinearLayout.LayoutParams(0, -1, 1));
        var copy = new Button(this) { Text = "パスをコピー" };
        copy.Click += (_, _) =>
        {
            if (GetSystemService(ClipboardService) is Android.Content.ClipboardManager clipboard)
            {
                using var clip = ClipData.NewPlainText("AutoSlideshow", page.CopyPath);
                clipboard.PrimaryClip = clip;
                Toast.MakeText(this, "パスをコピーしました。", ToastLength.Short)?.Show();
            }
        };
        row.AddView(copy, new LinearLayout.LayoutParams(-2, -2));
        form.AddView(row);
    }

    private void OpenPicker(int request)
    {
        var pdf = request == PickPdf;
        using var picker = new Intent(pdf ? Intent.ActionOpenDocument : Intent.ActionOpenDocumentTree);
        if (pdf)
        {
            picker.SetType("application/pdf");
            picker.AddCategory(Intent.CategoryOpenable);
        }
        picker.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        if (request == PickFavorites)
            picker.AddFlags(ActivityFlags.GrantWriteUriPermission);
        try { StartActivityForResult(picker, request); }
        catch (ActivityNotFoundException)
        {
            Toast.MakeText(this, "この端末でファイル選択画面を開けませんでした。", ToastLength.Long)?.Show();
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == ScanQr)
        {
            if (resultCode == Result.Ok)
                HandleQr(data);
            return;
        }
        if (requestCode is not (PickFolder or PickPdf or PickFavorites) || resultCode != Result.Ok ||
            data?.Data is not { } selection)
            return;

        var key = requestCode == PickPdf ? "pdf" : requestCode == PickFavorites ? "favorites" : "folder";
        var previous = preferences.GetString(key, null);
        var location = selection.ToString()!;
        var flags = requestCode == PickFavorites ? ActivityFlags.GrantWriteUriPermission : ActivityFlags.GrantReadUriPermission;
        if (requestCode == PickFavorites)
            flags |= data.Flags & ActivityFlags.GrantReadUriPermission;
        try
        {
            var resolver = ContentResolver!;
            resolver.TakePersistableUriPermission(selection, flags);
            string label;
            if (requestCode == PickPdf)
                label = Media.DisplayName(resolver, selection, "選択したPDF");
            else
            {
                var id = DocumentsContract.GetTreeDocumentId(selection)!;
                using var root = DocumentsContract.BuildDocumentUriUsingTree(selection, id)!;
                label = requestCode == PickFavorites && (flags & ActivityFlags.GrantReadUriPermission) == 0
                    ? id : Media.DisplayName(resolver, root, id);
            }
            using var editor = preferences.Edit()!;
            editor.PutString(key, location);
            editor.PutString(key + "-title", label);
            if (requestCode != PickFavorites)
                editor.PutString("source", requestCode == PickPdf ? "pdf" : "local");
            if (!editor.Commit())
                throw new IOException();
        }
        catch (Exception)
        {
            ShowSettings("選んだファイルまたはフォルダーの権限を保存できませんでした。");
            return;
        }

        if (previous is not null && previous != location)
            ReleaseUnusedPermission(previous);
        if (requestCode == PickFavorites)
            ShowSettings("お気に入りの保存先を設定しました。");
        else
            StartPlayback();
    }

    private void ReleaseUnusedPermission(string previous)
    {
        if (new[] { "folder", "pdf", "favorites" }.Any(key => preferences.GetString(key, null) == previous))
            return;
        var resolver = ContentResolver!;
        var grant = resolver.PersistedUriPermissions?.FirstOrDefault(permission => permission.Uri?.ToString() == previous);
        if (grant?.Uri is not { } uri)
            return;
        var flags = (grant.IsReadPermission ? ActivityFlags.GrantReadUriPermission : 0) |
                    (grant.IsWritePermission ? ActivityFlags.GrantWriteUriPermission : 0);
        try { resolver.ReleasePersistableUriPermission(uri, flags); }
        catch (Java.Lang.SecurityException) { }
    }

    private void RememberPage(string sourceId, AndroidPage first, AndroidPage? second)
    {
        displayed = first;
        displayedSecond = second;
        if (preferences.GetString("resume-source", null) == sourceId &&
            preferences.GetString("resume-file", null) == first.Key &&
            preferences.GetInt("resume-page", -1) == first.Index)
            return;
        using var editor = preferences.Edit()!;
        editor.PutString("resume-source", sourceId);
        editor.PutString("resume-file", first.Key);
        editor.PutInt("resume-page", first.Index);
        editor.Apply();
    }

    private async Task SaveFavoriteAsync(AndroidPage first, Bitmap firstImage, AndroidPage? second, Bitmap? secondImage)
    {
        var destination = preferences.GetString("favorites", null);
        if (destination is null)
        {
            Toast.MakeText(this, "設定でお気に入りの保存先を選んでください。", ToastLength.Long)?.Show();
            return;
        }

        try
        {
            using var tree = Uri.Parse(destination)!;
            using var firstCopy = firstImage.Copy(Bitmap.Config.Argb8888!, false) ?? throw new IOException();
            using var secondCopy = secondImage?.Copy(Bitmap.Config.Argb8888!, false);
            var resolver = ContentResolver!;
            await Task.Run(() =>
            {
                AndroidFavorites.Save(resolver, tree, first, firstCopy);
                if (second is not null && secondCopy is not null)
                    AndroidFavorites.Save(resolver, tree, second, secondCopy);
            });
            Toast.MakeText(this, secondCopy is null ? "お気に入りに1枚保存しました。" : "お気に入りに2枚保存しました。",
                ToastLength.Short)?.Show();
        }
        catch (Exception)
        {
            Toast.MakeText(this, "保存できませんでした。保存先の書き込み権限を確認してください。",
                ToastLength.Long)?.Show();
        }
    }

    private void StartPlayback()
    {
        StopPlayback();
        var source = preferences.GetString("source", null);
        if (source is null)
        {
            ShowSettings();
            return;
        }

        var imported = source == "import";
        var fileSelection = source == "pdf" || imported;
        var folder = preferences.GetString(imported ? "import-pdf" : fileSelection ? "pdf" : "folder", null);
        var settings = source == "baidu" ? ReadBaiduSettings() : null;
        var cacheId = preferences.GetString("baidu-cache", null);
        if (source == "baidu" && (settings is null || cacheId is null))
        {
            ShowSettings("百度の認証情報をもう一度入力してください。");
            return;
        }
        if ((source is "local" or "pdf" or "import") && (folder is null || (imported && !File.Exists(folder))))
        {
            ShowSettings("表示するフォルダーまたはPDFを選んでください。");
            return;
        }

        settingsOpen = false;
        refreshStartupStatus = null;
        if (!started)
            return;
        SetFullscreen(true);

        var options = SlideOptions.Read(preferences);
        ApplyBrightness(options.Brightness);
        var sourceId = source + "|" + (source == "baidu" ? cacheId : folder);
        var resumeKey = preferences.GetString("resume-source", null) == sourceId
            ? preferences.GetString("resume-file", null) : null;
        var resumePage = preferences.GetInt("resume-page", 0);
        var selectionName = preferences.GetString(imported ? "import-title" : fileSelection ? "pdf-title" : "folder-title", null);
        var view = new SlidePlayback(this, options,
            () => ShowSettings(), (first, second) => RememberPage(sourceId, first, second), SaveFavoriteAsync);
        player = view;
        SetContentView(view.Root);
        view.Root.Post(() =>
        {
            if (player == view)
                SetFullscreen(true);
        });

        var session = new CancellationTokenSource();
        playback = session;
        _ = PlayAsync(view, folder, fileSelection, imported, selectionName, settings, cacheId, resumeKey, resumePage, session);
    }

    private void StopPlayback()
    {
        var previous = playback;
        playback = null;
        previous?.Cancel();
        player?.Dispose();
        player = null;
        ApplyBrightness(-1);
    }

    private async Task PlayAsync(SlidePlayback view, string? folder, bool singlePdf, bool imported, string? selectionName,
        BaiduSettings? settings, string? cacheId, string? resumeKey, int resumePage, CancellationTokenSource session)
    {
        var token = session.Token;
        using var syncCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task sync = Task.CompletedTask;
        string? syncError = null;
        try
        {
            var resolver = ContentResolver!;
            var scratch = CacheDir!.AbsolutePath;
            var folderUri = folder is null ? null : Uri.Parse(folder);
            BaiduDrive? drive = null;
            if (settings is not null)
            {
                drive = new BaiduDrive(Path.Combine(NoBackupFilesDir!.AbsolutePath, "baidu", cacheId!));
                sync = SynchronizeAsync(drive, settings, cacheId!, error => syncError = error,
                    syncCancellation.Token);
            }

            List<MediaItem> ReadItems(CancellationToken cancellation)
            {
                if (drive is null)
                {
                    if (imported)
                        return [new MediaItem(selectionName ?? "ダウンロードしたPDF.pdf", folder!, false)];
                    if (!singlePdf)
                        return Media.Scan(resolver, folderUri!, cancellation);

                    var name = selectionName ?? Media.DisplayName(resolver, folderUri!, "選択したPDF");
                    if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                        name += ".pdf";
                    return [new MediaItem(name, folder!, true)];
                }
                try { return drive.ReadPlaylist(); }
                catch (IOException) { return []; }
                catch (System.Text.Json.JsonException) { return []; }
            }

            await view.RunAsync(ReadItems, resolver, scratch, () =>
                (drive is null ? "対応する画像やPDFがありません。" :
                    syncError ?? "百度网盘を確認しています。") + "\n長押しで設定を開けます。", resumeKey, resumePage, token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            ShowSettings(settings is null
                ? "再生元を開けません。フォルダーまたはPDFを選び直してください。"
                : "百度のファイルを表示できません。設定を確認してください。");
        }
        finally
        {
            syncCancellation.Cancel();
            try { await sync; }
            catch (Exception) when (syncCancellation.IsCancellationRequested) { }
            session.Dispose();
        }
    }

    private async Task SynchronizeAsync(BaiduDrive drive, BaiduSettings settings, string cacheId,
        Action<string?> status, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await drive.SyncAsync(settings, updated =>
                {
                    settings = updated;
                    if (preferences.GetString("baidu-cache", null) != cacheId)
                        return;
                    using var editor = preferences.Edit()!;
                    editor.PutString("baidu", SecretStore.Encrypt(updated));
                    if (!editor.Commit())
                        throw new IOException("更新トークンを保存できませんでした。");
                }, token);
                status(drive.ReadPlaylist().Count == 0 ? "百度のフォルダーに対応ファイルがありません。" : null);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                status("百度と同期できません。通信状態・フォルダー・認証情報を確認してください。");
                await Task.Delay(TimeSpan.FromMinutes(1), token);
                continue;
            }
            await Task.Delay(SyncInterval, token);
        }
    }

    private void SetFullscreen(bool enabled)
    {
        if (Window is not { } window)
            return;
        if (enabled)
            window.AddFlags(WindowManagerFlags.KeepScreenOn);
        else
            window.ClearFlags(WindowManagerFlags.KeepScreenOn);

        if (OperatingSystem.IsAndroidVersionAtLeast(28) && window.Attributes is { } attributes)
        {
            var mode = enabled ? LayoutInDisplayCutoutMode.ShortEdges : LayoutInDisplayCutoutMode.Default;
            if (attributes.LayoutInDisplayCutoutMode != mode)
            {
                attributes.LayoutInDisplayCutoutMode = mode;
                window.Attributes = attributes;
            }
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
                window.SetDecorFitsSystemWindows(!enabled);
            var controller = window.InsetsController;
            if (enabled && controller is not null)
            {
                controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                controller.Hide(WindowInsets.Type.SystemBars());
            }
            else
                controller?.Show(WindowInsets.Type.SystemBars());
        }
        else
        {
#pragma warning disable CS0618
            window.DecorView.SystemUiVisibility = enabled
                ? (StatusBarVisibility)(SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation |
                    SystemUiFlags.LayoutStable | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation)
                : StatusBarVisibility.Visible;
#pragma warning restore CS0618
        }
    }
}
