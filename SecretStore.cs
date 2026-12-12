using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using System.Text;
using System.Text.Json;

namespace AutoSlideshow;

internal static class SecretStore
{
    private const string Alias = "AutoSlideshow.Baidu";
    private const string Transformation = "AES/GCM/NoPadding";

    public static string Encrypt(BaiduSettings settings)
    {
        using var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.EncryptMode, GetKey(create: true));
        var iv = cipher.GetIV()!;
        var data = cipher.DoFinal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings, AppJsonContext.Default.BaiduSettings)))!;
        return Convert.ToBase64String(iv) + "." + Convert.ToBase64String(data);
    }

    public static BaiduSettings Decrypt(string sealedSettings)
    {
        var parts = sealedSettings.Split('.');
        using var cipher = Cipher.GetInstance(Transformation)!;
        using var parameters = new GCMParameterSpec(128, Convert.FromBase64String(parts[0]));
        cipher.Init(CipherMode.DecryptMode, GetKey(create: false), parameters);
        var data = cipher.DoFinal(Convert.FromBase64String(parts[1]))!;
        return JsonSerializer.Deserialize(data, AppJsonContext.Default.BaiduSettings)!;
    }

    private static IKey GetKey(bool create)
    {
        using var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey(Alias, null) is { } existing)
            return existing;
        if (!create)
            throw new InvalidOperationException("保存済みの暗号鍵がありません。");

        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        using var spec = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!
            .Build();
        generator.Init(spec);
        return generator.GenerateKey()!;
    }
}

