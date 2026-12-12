using System.Text.Json.Serialization;

namespace AutoSlideshow.Desktop;

internal enum SlideEffect
{
    None, PageTurn, SlideUp, SlideDown, SlideRight, SlideLeft, Fade, Zoom
}

internal enum SpreadMode { Single, Horizontal, Vertical }

internal sealed record PlaybackOptions(decimal Seconds = 5, SlideEffect Effect = SlideEffect.None, int Brightness = -1,
    SpreadMode Spread = SpreadMode.Single, bool UseHardwareBrightness = false)
{
    public static readonly string[] EffectNames =
        ["なし", "ページめくり風", "下から上", "上から下", "左から右", "右から左", "フェード", "ズーム"];

    public static readonly string[] SpreadNames = ["1ページ", "2ページ（左右）", "2ページ（上下）"];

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
            saved.UseHardwareBrightness);
    }

    public void Save(string path) => LocalSettings.Save(path, this);
}
