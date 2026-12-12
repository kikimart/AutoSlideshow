using Microsoft.Win32;
using System.IO;
using System.Reflection;

namespace AutoSlideshow.Desktop;

internal static class SignInStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AutoSlideshow.Windows";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string { Length: > 0 };
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var host = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルの場所を確認できません。");
        var command = $"\"{host}\"";
        if (Path.GetFileName(host).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var entry = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrEmpty(entry))
                throw new InvalidOperationException("アプリの実行ファイルの場所を確認できません。");
            command += $" \"{entry}\"";
        }

        if (command.Length > 260)
            throw new InvalidOperationException("実行ファイルのパスが長すぎます。短い場所からアプリを起動してください。");

        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }
}
