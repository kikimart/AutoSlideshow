using Android.App;
using Android.OS;
using Android.Webkit;

namespace AutoSlideshow;

[Activity(Label = "AutoSlideshow ヘルプ", Exported = false)]
public sealed class HelpActivity : Activity
{
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var view = new WebView(this);
        view.Settings!.JavaScriptEnabled = false;
        view.Settings.AllowFileAccess = false;
        view.Settings.AllowContentAccess = false;
        SetContentView(view);
        using var stream = typeof(HelpActivity).Assembly.GetManifestResourceStream("AutoSlideshow.Help.html")
            ?? throw new InvalidOperationException("Missing help document.");
        using var reader = new StreamReader(stream);
        view.LoadDataWithBaseURL("https://autoslideshow.invalid/", reader.ReadToEnd(), "text/html", "UTF-8", null);
    }
}
