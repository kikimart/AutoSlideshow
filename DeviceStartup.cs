using Android.App;
using Android.Content;
using Android.Content.PM;

namespace AutoSlideshow;

internal static class DeviceStartup
{
    internal const string HomeName = "com.autoslideshow.player.HomeEntryActivity";
    internal const string ReceiverName = "com.autoslideshow.player.StartupReceiver";

    public static bool NeedsHome => OperatingSystem.IsAndroidVersionAtLeast(29);

    public static bool IsEnabled(Context context) =>
        context.PackageManager!.GetComponentEnabledSetting(Component(context)) == ComponentEnabledState.Enabled;

    public static void SetEnabled(Context context, bool enabled) =>
        context.PackageManager!.SetComponentEnabledSetting(Component(context),
            enabled ? ComponentEnabledState.Enabled : ComponentEnabledState.Disabled,
            ComponentEnableOption.DontKillApp);

    public static bool IsDefaultHome(Context context)
    {
        using var intent = new Intent(Intent.ActionMain);
        intent.AddCategory(Intent.CategoryHome);
        using var resolved = context.PackageManager!.ResolveActivity(intent, PackageInfoFlags.MatchDefaultOnly);
        return resolved?.ActivityInfo is { } activity &&
            activity.PackageName == context.PackageName && activity.Name == HomeName;
    }

    private static ComponentName Component(Context context) =>
        new(context.PackageName!, NeedsHome ? HomeName : ReceiverName);
}

[BroadcastReceiver(Name = DeviceStartup.ReceiverName, Enabled = false, Exported = false)]
[IntentFilter([Intent.ActionBootCompleted])]
public sealed class StartupReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || DeviceStartup.NeedsHome || intent?.Action != Intent.ActionBootCompleted)
            return;

        using var start = new Intent(context, typeof(MainActivity));
        start.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        context.StartActivity(start);
    }
}

[Activity(Name = DeviceStartup.HomeName, Label = "AutoSlideshow", Enabled = false, Exported = true,
    ScreenOrientation = ScreenOrientation.FullSensor, LaunchMode = LaunchMode.SingleTask, Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
[IntentFilter([Intent.ActionMain], Categories = [Intent.CategoryHome, Intent.CategoryDefault])]
public sealed class HomeEntryActivity : MainActivity;
