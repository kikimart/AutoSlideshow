using Android.Content;
using ColorStateList = Android.Content.Res.ColorStateList;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using System.Diagnostics;

namespace AutoSlideshow;

internal sealed class SlidePlayback : IDisposable
{
    private const int TransitionMs = 420;
    private readonly SlideOptions options;
    private readonly bool showControls;
    private readonly FrameLayout canvas;
    private readonly LinearLayout bar;
    private readonly TextView status;
    private readonly TextView counter;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button previousTwo;
    private readonly Button nextTwo;
    private readonly Action<AndroidPage, AndroidPage?> onPresented;
    private PageLayer front;
    private PageLayer back;
    private AndroidPage? firstPage;
    private AndroidPage? secondPage;
    private bool transitioning;
    private int transitionVersion;
    private bool paused;
    private long pausedAt;
    private long deadline;
    private bool IsPreview => options.Spread == SpreadMode.Preview;
    private readonly PreviewSequence previewSequence = new();
    private readonly ImageView? previousPreview;
    private readonly ImageView? nextPreview;
    private Bitmap? previousThumbnail;
    private Bitmap? nextThumbnail;
    private bool IsCollage => options.Spread == SpreadMode.Collage;
    private bool IsSpread => options.Spread is SpreadMode.Horizontal or SpreadMode.Vertical;
    private int direction;
    private readonly AutomaticOrder automaticOrder = new();
    private bool redrawPending;
    private (int Width, int Height) layoutSize;
    private int navigationVersion;
    private int pauseVersion;
    private TaskCompletionSource input = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FrameLayout Root { get; }

    public SlidePlayback(Context context, SlideOptions options, Action openSettings,
        Action<AndroidPage, AndroidPage?> onPresented, Func<AndroidPage, Bitmap, AndroidPage?, Bitmap?, Task> favorite,
        bool showControls = true)
    {
        this.options = options;
        this.showControls = showControls;
        this.onPresented = onPresented;
        Root = new FrameLayout(context);
        Root.SetBackgroundColor(Color.Black);
        Root.LayoutChange += (_, _) =>
        {
            var size = (Root.Width, Root.Height);
            if (size == layoutSize || size.Item1 <= 0 || size.Item2 <= 0)
                return;
            if (layoutSize != default)
            {
                redrawPending = true;
                input.TrySetResult();
            }
            layoutSize = size;
        };
        canvas = new FrameLayout(context);
        Root.AddView(canvas, new FrameLayout.LayoutParams(-1, -1));

        back = new PageLayer(context, options.Spread);
        front = new PageLayer(context, options.Spread);
        int Dp(int value) => (int)Math.Round(value * context.Resources!.DisplayMetrics!.Density);
        var slideArea = new FrameLayout.LayoutParams(-1, -1) { BottomMargin = IsPreview ? Dp(132) : 0 };
        canvas.AddView(back.View, new FrameLayout.LayoutParams(slideArea));
        canvas.AddView(front.View, slideArea);
        if (IsPreview)
        {
            previousPreview = AddPreview(GravityFlags.Left, "前のページに移動", -1);
            nextPreview = AddPreview(GravityFlags.Right, "次のページに移動", 1);
        }

        ImageView AddPreview(GravityFlags side, string description, int step)
        {
            var image = new ImageView(context) { ContentDescription = description };
            image.SetScaleType(ImageView.ScaleType.FitCenter);
            image.Click += (_, _) => Navigate(step);
            image.Clickable = false;
            Root.AddView(image, new FrameLayout.LayoutParams(Dp(116), Dp(68), GravityFlags.Bottom | side)
            {
                BottomMargin = Dp(62), LeftMargin = Dp(12), RightMargin = Dp(12)
            });
            return image;
        }

        status = new TextView(context) { Gravity = GravityFlags.Center, TextSize = 18, Text = "読み込み中…" };
        status.SetTextColor(Color.White);
        Root.AddView(status, new FrameLayout.LayoutParams(-1, -1));
        Root.Click += (_, _) => TogglePause();
        Root.LongClick += (_, e) =>
        {
            e.Handled = true;
            openSettings();
        };

        bar = new LinearLayout(context) { Visibility = ViewStates.Gone };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(6), Dp(5), Dp(6), Dp(5));
        bar.Background = Rounded(Color.Argb(210, 20, 27, 37), Dp(32), Dp(1));
        var size = Dp(42);
        previous = CreateArrow(context, "‹", "前のページ", size);
        next = CreateArrow(context, "›", "次のページ", size);
        previousTwo = CreateArrow(context, "«", "2ページ前", size);
        nextTwo = CreateArrow(context, "»", "2ページ次", size);
        var favoriteButton = CreateArrow(context, "☆", "お気に入りに保存", size);
        favoriteButton.Click += async (_, _) =>
        {
            if (firstPage is not { } page || front.First is not { } first)
                return;
            favoriteButton.Enabled = false;
            try { await favorite(page, first, secondPage, front.Second); }
            finally { favoriteButton.Enabled = true; }
        };
        counter = new TextView(context) { TextSize = 15, Gravity = GravityFlags.Center };
        counter.SetTextColor(Color.White);
        counter.SetMinWidth(Dp(82));
        counter.SetPadding(Dp(8), 0, Dp(8), 0);
        counter.SetSingleLine(true);
        previous.Click += (_, _) => Navigate(-1);
        next.Click += (_, _) => Navigate(1);
        previousTwo.Click += (_, _) => Navigate(-2);
        nextTwo.Click += (_, _) => Navigate(2);
        if (IsSpread)
            bar.AddView(previousTwo, new LinearLayout.LayoutParams(size, size));
        bar.AddView(previous, new LinearLayout.LayoutParams(size, size));
        bar.AddView(counter, new LinearLayout.LayoutParams(-2, -2));
        bar.AddView(next, new LinearLayout.LayoutParams(size, size));
        if (IsSpread)
            bar.AddView(nextTwo, new LinearLayout.LayoutParams(size, size));
        bar.AddView(favoriteButton, new LinearLayout.LayoutParams(size, size));
        var footer = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            BottomMargin = Dp(16)
        };
        if (showControls)
            Root.AddView(bar, footer);
    }

    public void ShowStatus(string text)
    {
        if (front.First is not null)
            return;
        status.Text = text;
        status.Visibility = ViewStates.Visible;
    }

    public async Task RunAsync(Func<CancellationToken, List<MediaItem>> read,
        ContentResolver resolver, string scratch, Func<string> emptyMessage, string? resumeKey, int resumePage,
        CancellationToken token)
    {
        SlideDeck? deck = null;
        var position = -1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (deck is null)
                {
                    deck = await LoadAsync(read, resolver, scratch, token);
                    token.ThrowIfCancellationRequested();
                    if (deck.Count == 0)
                    {
                        deck.Dispose();
                        deck = null;
                        ShowStatus(emptyMessage());
                        await Task.Delay(TimeSpan.FromSeconds(5), token);
                        continue;
                    }
                }

                var step = position < 0 ? 1 : await WaitForStepAsync(token);
                var navigation = navigationVersion;
                var pause = pauseVersion;
                var manual = direction != 0;
                if (manual)
                    step = direction;
                var redraw = position >= 0 && step == 0;
                if (!manual && !redraw && paused)
                    continue;
                direction = 0;
                if (redraw)
                    redrawPending = false;
                SlideDeck? updated = null;
                try
                {
                    // Refresh at the start of each new forward cycle so local and synced changes appear.
                    if (!IsPreview && position >= 0 && step > 0 && (long)position + (IsCollage ? options.CollageCount : step) >= deck.Count)
                    {
                        updated = await LoadAsync(read, resolver, scratch, token);
                        if (updated.Count == 0)
                        {
                            if (navigation != navigationVersion || (!manual && pause != pauseVersion))
                                continue;
                            deck.Dispose();
                            deck = null;
                            position = -1;
                            ClearFrame();
                            paused = false;
                            ShowStatus(emptyMessage());
                            await Task.Delay(TimeSpan.FromSeconds(5), token);
                            continue;
                        }
                    }

                    var target = updated ?? deck;
                    var anchor = updated is not null && firstPage is { } previousPage
                        ? updated.Find(previousPage.Key, previousPage.Index) : position;
                    var candidate = position < 0
                        ? (resumeKey is not null && target.Find(resumeKey, resumePage) is >= 0 and var saved ? saved : IsCollage ? 0 : automaticOrder.Next(options.Order, -1, PageNavigation.AutomaticStep(IsSpread), target.Count))
                        : anchor < 0 ? 0 : manual || redraw || IsPreview ? PageNavigation.Advance(anchor, step, target.Count)
                        : automaticOrder.Next(options.Order, anchor, step, target.Count);
                    if (IsPreview && position >= 0 && !redraw)
                    {
                        var planned = step < 0 ? previewSequence.Previous : previewSequence.Next;
                        if (planned is null)
                            continue;
                        candidate = planned.Value;
                    }
                    if (IsCollage)
                        candidate = updated is not null ? 0 : position < 0 ? CollageLayout.Start(candidate, options.CollageCount)
                            : CollageLayout.Advance(position, Math.Sign(step), target.Count, options.CollageCount);
                    var displayed = false;
                    var attemptLimit = redraw ? 1 : target.Count;
                    for (var attempts = 0; attempts < attemptLimit; attempts++, candidate = IsCollage ? CollageLayout.Advance(candidate, 1, target.Count, options.CollageCount) : PageNavigation.Advance(candidate, Math.Sign(step), target.Count))
                    {
                        token.ThrowIfCancellationRequested();
                        if (navigation != navigationVersion || (!manual && !redraw && position >= 0 && pause != pauseVersion))
                            break;

                        var metrics = Root.Resources!.DisplayMetrics!;
                        var width = Root.Width > 0 ? Root.Width : Math.Max(1, metrics.WidthPixels);
                        var height = Root.Height > 0 ? Root.Height : Math.Max(1, metrics.HeightPixels);
                        width = Math.Max(1, width / (options.Spread == SpreadMode.Horizontal ? 2 : 1));
                        height = Math.Max(1, height / (options.Spread == SpreadMode.Vertical ? 2 : 1));
                        Bitmap slide;
                        Bitmap? second = null;
                        try
                        {
                            var index = candidate;
                            slide = await Task.Run(() => IsCollage ? target.RenderCollage(index, width, height, options.CollageCount, options.CollageStyle, token) : target.Render(index, width, height), token);
                        }
                        catch (Exception) when (!token.IsCancellationRequested)
                        {
                            continue;
                        }

                        if (IsSpread && candidate + 1 < target.Count)
                        {
                            try
                            {
                                var index = candidate + 1;
                                second = await Task.Run(() => target.Render(index, width, height), token);
                            }
                            catch (Exception)
                            {
                                if (token.IsCancellationRequested)
                                {
                                    slide.Dispose();
                                    throw;
                                }
                            }
                        }

                        if (token.IsCancellationRequested || navigation != navigationVersion ||
                            (!manual && !redraw && position >= 0 && pause != pauseVersion))
                        {
                            slide.Dispose();
                            second?.Dispose();
                            token.ThrowIfCancellationRequested();
                            break;
                        }

                        if (updated is not null)
                        {
                            deck.Dispose();
                            deck = updated;
                            updated = null;
                        }
                        position = candidate;
                        firstPage = deck.Describe(position);
                        secondPage = second is null ? null : deck.Describe(position + 1);
                        if (IsPreview && deck.Count > 1)
                            previewSequence.Present(position, Math.Sign(step), redraw,
                                () => automaticOrder.Next(options.Order, position, 1, deck.Count));
                        Present(slide, second, position, deck.Count, Math.Sign(step), redraw);
                        if (IsPreview)
                        {
                            previousPreview!.Clickable = nextPreview!.Clickable = false;
                            previousPreview.SetImageDrawable(null);
                            nextPreview.SetImageDrawable(null);
                            previousThumbnail = await UpdatePreviewAsync(deck, previewSequence.Previous, previousPreview!, previousThumbnail, token);
                            nextThumbnail = await UpdatePreviewAsync(deck, previewSequence.Next, nextPreview!, nextThumbnail, token);
                            previous.Enabled = previewSequence.Previous.HasValue;
                        }
                        onPresented(firstPage, secondPage);
                        displayed = true;
                        break;
                    }

                    if (!displayed && !redraw && navigation == navigationVersion && pause == pauseVersion)
                    {
                        if (position < 0)
                        {
                            ShowStatus("表示できるファイルがありません。\n長押しで設定を開けます。");
                            deck.Dispose();
                            deck = null;
                            await Task.Delay(TimeSpan.FromSeconds(5), token);
                        }
                        else
                        {
                            deadline = Now + 1000;
                        }
                    }
                }
                finally
                {
                    updated?.Dispose();
                }
            }
        }
        finally
        {
            deck?.Dispose();
        }
    }

    private async Task<SlideDeck> LoadAsync(Func<CancellationToken, List<MediaItem>> read,
        ContentResolver resolver, string scratch, CancellationToken token)
    {
        var deck = new SlideDeck(resolver, scratch);
        try
        {
            await Task.Run(() =>
            {
                var items = read(token);
                deck.Load(IsCollage ? CollageLayout.SelectItems(items) : items, token);
            }, token);
            return deck;
        }
        catch
        {
            deck.Dispose();
            throw;
        }
    }

    private async Task<int> WaitForStepAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (direction != 0)
                return direction;
            if (redrawPending)
                return 0;
            if (!paused && deadline <= Now)
                return PageNavigation.AutomaticStep(IsSpread);

            if (input.Task.IsCompleted)
                input = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (paused)
                await input.Task.WaitAsync(token);
            else
                try { await input.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, deadline - Now)), token); }
                catch (TimeoutException) { }
        }
    }

    private void Navigate(int step)
    {
        direction = step;
        navigationVersion++;
        input.TrySetResult();
    }

    private void TogglePause()
    {
        if (front.First is null)
            return;
        var now = Now;
        paused = !paused;
        if (paused)
        {
            pausedAt = now;
            if (transitioning)
            {
                FinishTransition();
                deadline = Math.Min(deadline, now + options.DurationMilliseconds);
            }
        }
        else
        {
            deadline += now - pausedAt;
        }
        pauseVersion++;
        counter.Text = PageLabel();
        input.TrySetResult();
    }

    private int shownPage;
    private int totalPages;

    private string PageLabel()
    {
        var end = IsCollage ? shownPage + Math.Min(options.CollageCount - 1, totalPages - shownPage) : shownPage + (secondPage is null ? 0 : 1);
        var label = end == shownPage ? $"{shownPage} / {totalPages}" : $"{shownPage}–{end} / {totalPages}";
        return paused ? label + "  Ⅱ" : label;
    }

    private void Present(Bitmap bitmap, Bitmap? second, int index, int total, int step, bool redraw)
    {
        FinishTransition();
        shownPage = index + 1;
        totalPages = total;
        counter.Text = PageLabel();
        if (showControls)
            bar.Visibility = ViewStates.Visible;
        previous.Enabled = next.Enabled = total > 1;
        previousTwo.Enabled = nextTwo.Enabled = total > 2;
        status.Visibility = ViewStates.Gone;
        var transition = !redraw && front.First is not null && options.Effect != SlideEffect.None;
        if (transition)
        {
            transitioning = true;
            (front, back) = (back, front);
            front.View.BringToFront();
        }
        front.Set(bitmap, firstPage!.Item.IsPdf, second, secondPage?.Item.IsPdf == true);
        if (transition)
            Animate(step);
        if (redraw)
            return;
        var now = Now;
        deadline = now + options.DurationMilliseconds + (transition ? TransitionMs : 0);
        if (paused)
            pausedAt = now;
    }

    private void Animate(int step)
    {
        var width = Math.Max(1, canvas.Width);
        var height = Math.Max(1, canvas.Height);
        switch (options.Effect)
        {
            case SlideEffect.PageTurn:
                back.View.PivotX = step > 0 ? 0 : width;
                back.View.PivotY = height / 2f;
                back.View.BringToFront();
                using (var easing = new AccelerateDecelerateInterpolator())
                    back.View.Animate()!.RotationY(-85 * step)!.Alpha(0)!.SetDuration(TransitionMs)!
                        .SetInterpolator(easing)!.Start();
                break;
            case SlideEffect.SlideUp: front.View.TranslationY = height; break;
            case SlideEffect.SlideDown: front.View.TranslationY = -height; break;
            case SlideEffect.SlideRight: front.View.TranslationX = -width; break;
            case SlideEffect.SlideLeft: front.View.TranslationX = width; break;
            case SlideEffect.Fade: front.View.Alpha = 0; break;
            case SlideEffect.Zoom:
                front.View.ScaleX = front.View.ScaleY = 0.90f;
                front.View.Alpha = 0;
                break;
        }

        if (options.Effect != SlideEffect.PageTurn)
        {
            using var easing = new DecelerateInterpolator();
            front.View.Animate()!.TranslationX(0)!.TranslationY(0)!.ScaleX(1)!.ScaleY(1)!.Alpha(1)!
                .SetDuration(TransitionMs)!.SetInterpolator(easing)!.Start();
        }
        var version = transitionVersion;
        canvas.PostDelayed(() =>
        {
            if (version == transitionVersion)
                FinishTransition();
        }, TransitionMs + 40);
    }

    private void FinishTransition()
    {
        transitionVersion++;
        if (!transitioning)
            return;
        transitioning = false;
        front.View.Animate()?.Cancel();
        back.View.Animate()?.Cancel();
        front.View.TranslationX = front.View.TranslationY = 0;
        front.View.ScaleX = front.View.ScaleY = front.View.Alpha = 1;
        front.View.BringToFront();
        back.View.Alpha = 1;
        back.View.RotationY = 0;
        back.View.PivotX = back.View.Width / 2f;
        back.View.PivotY = back.View.Height / 2f;
        back.Clear();
    }

    private static async Task<Bitmap?> UpdatePreviewAsync(SlideDeck deck, int? index, ImageView view, Bitmap? old, CancellationToken token)
    {
        Bitmap? bitmap = null;
        if (index is int page)
        {
            try { bitmap = await Task.Run(() => deck.Render(page, 240, 144), token); }
            catch (Exception) when (!token.IsCancellationRequested) { }
        }
        if (token.IsCancellationRequested)
        {
            bitmap?.Dispose();
            token.ThrowIfCancellationRequested();
        }
        view.SetImageBitmap(bitmap);
        view.Clickable = bitmap is not null;
        old?.Dispose();
        return bitmap;
    }

    public void Dispose() => ClearFrame();

    private void ClearFrame()
    {
        FinishTransition();
        front.Clear();
        previousPreview?.SetImageDrawable(null);
        nextPreview?.SetImageDrawable(null);
        previousThumbnail?.Dispose();
        nextThumbnail?.Dispose();
        previousThumbnail = nextThumbnail = null;
        firstPage = secondPage = null;
        bar.Visibility = ViewStates.Gone;
    }

    private sealed class PageLayer
    {
        public LinearLayout View { get; }
        private readonly ImageView first;
        private readonly bool preview;
        private readonly ImageView? second;
        public Bitmap? First { get; private set; }
        public Bitmap? Second { get; private set; }

        public PageLayer(Context context, SpreadMode spread)
        {
            View = new LinearLayout(context)
            {
                Orientation = spread == SpreadMode.Vertical ? Orientation.Vertical : Orientation.Horizontal
            };
            preview = spread == SpreadMode.Preview;
            first = CreateImage(context);
            View.AddView(first, Parameters(spread));
            if (spread is SpreadMode.Horizontal or SpreadMode.Vertical)
            {
                second = CreateImage(context);
                View.AddView(second, Parameters(spread));
            }
        }

        private static LinearLayout.LayoutParams Parameters(SpreadMode spread) =>
            spread is SpreadMode.Single or SpreadMode.Collage or SpreadMode.Preview ? new(-1, -1) :
            spread == SpreadMode.Vertical ? new(-1, 0, 1) : new(0, -1, 1);

        public void Set(Bitmap bitmap, bool isPdf, Bitmap? other, bool otherIsPdf)
        {
            Clear();
            First = bitmap;
            Second = other;
            first.SetScaleType(isPdf || preview ? ImageView.ScaleType.FitCenter : ImageView.ScaleType.CenterCrop);
            first.SetImageBitmap(bitmap);
            if (second is not null)
            {
                second.SetScaleType(otherIsPdf ? ImageView.ScaleType.FitCenter : ImageView.ScaleType.CenterCrop);
                second.SetImageBitmap(other);
            }
        }

        public void Clear()
        {
            first.SetImageDrawable(null);
            second?.SetImageDrawable(null);
            First?.Dispose();
            Second?.Dispose();
            First = Second = null;
        }
    }

    private static Button CreateArrow(Context context, string glyph, string label, int size)
    {
        var button = new Button(context)
        {
            Text = glyph, TextSize = 31, Gravity = GravityFlags.Center,
            ContentDescription = label, StateListAnimator = null, BackgroundTintList = null
        };
        button.SetIncludeFontPadding(false);
        button.SetPadding(0, 0, 0, 0);
        var states = new[] { new[] { -Android.Resource.Attribute.StateEnabled }, Array.Empty<int>() };
        button.SetTextColor(new ColorStateList(states, [Color.Argb(95, 245, 247, 250).ToArgb(), Color.White.ToArgb()]));
        var fill = Rounded(Color.Argb(250, 41, 54, 71), size / 2f, 1);
        var backgrounds = new StateListDrawable();
        backgrounds.AddState(states[0], Rounded(Color.Argb(110, 35, 44, 56), size / 2f, 1));
        backgrounds.AddState(states[1], new RippleDrawable(ColorStateList.ValueOf(Color.Argb(120, 143, 196, 255)), fill, null));
        button.Background = backgrounds;
        return button;
    }

    private static GradientDrawable Rounded(Color fill, float radius, int stroke)
    {
        var shape = new GradientDrawable();
        shape.SetCornerRadius(radius);
        shape.SetColor(fill);
        shape.SetStroke(stroke, Color.Argb(120, 117, 137, 164));
        return shape;
    }

    private static ImageView CreateImage(Context context)
    {
        var view = new ImageView(context);
        view.SetScaleType(ImageView.ScaleType.FitCenter);
        view.SetBackgroundColor(Color.Black);
        return view;
    }

    private static long Now => (long)(Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency));
}
