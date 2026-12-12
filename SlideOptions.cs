using Android.Content;

namespace AutoSlideshow;

internal enum SlideEffect
{
    None, PageTurn, SlideUp, SlideDown, SlideRight, SlideLeft, Fade, Zoom
}

internal enum SpreadMode { Single, Horizontal, Vertical }

internal sealed record SlideOptions(int DurationMilliseconds, SlideEffect Effect, int Brightness, SpreadMode Spread)
{
    public static readonly string[] EffectNames =
        ["なし", "ページめくり風", "下から上", "上から下", "左から右", "右から左", "フェード", "ズーム"];

    public static readonly string[] SpreadNames = ["1ページ", "2ページ（左右）", "2ページ（上下）"];

    public static SlideOptions Read(ISharedPreferences preferences) => new(
        Math.Clamp(preferences.GetInt("slide-milliseconds", Math.Clamp(preferences.GetInt("slide-seconds", 5), 1, 600) * 1000),
            100, 600000),
        (SlideEffect)Math.Clamp(preferences.GetInt("slide-effect", (int)SlideEffect.None), 0, EffectNames.Length - 1),
        Math.Clamp(preferences.GetInt("slide-brightness", -1), -1, 100),
        (SpreadMode)Math.Clamp(preferences.GetInt("slide-spread", 0), 0, SpreadNames.Length - 1));

    public bool Save(ISharedPreferences preferences)
    {
        using var editor = preferences.Edit()!;
        editor.PutInt("slide-milliseconds", DurationMilliseconds);
        editor.PutInt("slide-effect", (int)Effect);
        editor.PutInt("slide-brightness", Brightness);
        editor.PutInt("slide-spread", (int)Spread);
        return editor.Commit();
    }
}
