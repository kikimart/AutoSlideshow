using System.Text.Json.Serialization;
using AutoSlideshow;

namespace AutoSlideshow.Desktop;

internal enum SlideEffect
{
    None, PageTurn, SlideUp, SlideDown, SlideRight, SlideLeft, Fade, Zoom
}

internal enum SpreadMode { Single, Horizontal, Vertical, Collage, Preview }

internal sealed record PlaybackOptions(decimal Seconds = 5, SlideEffect Effect = SlideEffect.None, int Brightness = -1,
    SpreadMode Spread = SpreadMode.Single, bool UseHardwareBrightness = false, PlaybackOrder Order = PlaybackOrder.Sequential,
    int CollageCount = CollageLayout.DefaultCount, CollageStyle CollageStyle = CollageStyle.Flickr)
{
    public static readonly string[] EffectNames =
        ["なし", "ページめくり風", "下から上", "上から下", "左から右", "右から左", "フェード", "ズーム"];

    public static readonly string[] SpreadNames = ["1ページ", "2ページ（左右）", "2ページ（上下）", "シャッフル組写真", "1ページ＋前後プレビュー"];

    [JsonIgnore]
    public TimeSpan Duration => TimeSpan.FromMilliseconds((double)(Seconds * 1000));

    public static PlaybackOptions Read(string path)
    {
        var saved = LocalSettings.Read<PlaybackOptions>(path) ?? new();
        return new(
            AutoSlideshow.SlideTime.IsValid(saved.Seconds) ? saved.Seconds : 5,
            Enum.IsDefined(saved.Effect) ? saved.Effect : SlideEffect.None,
            saved.Brightness is >= 1 and <= 100 ? saved.Brightness : -1,
            Enum.IsDefined(saved.Spread) ? saved.Spread : SpreadMode.Single,
            saved.UseHardwareBrightness, Enum.IsDefined(saved.Order) ? saved.Order : PlaybackOrder.Sequential,
            Math.Clamp(saved.CollageCount, CollageLayout.MinCount, CollageLayout.MaxCount),
            Enum.IsDefined(saved.CollageStyle) ? saved.CollageStyle : CollageStyle.Flickr);
    }

    public void Save(string path) => LocalSettings.Save(path, this);
}
