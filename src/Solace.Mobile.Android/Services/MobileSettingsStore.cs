using System.Security.Cryptography;
using System.Text.Json;

namespace Solace.Mobile.Android.Services;

public static class MobileSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static string GetSettingsPath(string filesDir)
        => Path.Combine(filesDir, "mobile-settings.json");

    public static MobileSettings LoadOrCreate(string filesDir)
    {
        Directory.CreateDirectory(filesDir);
        var path = GetSettingsPath(filesDir);

        MobileSettings? settings = null;
        if (File.Exists(path))
        {
            try
            {
                settings = JsonSerializer.Deserialize<MobileSettings>(File.ReadAllText(path), JsonOptions);
            }
            catch
            {
                settings = null;
            }
        }

        var changed = settings is null;
        settings ??= new MobileSettings();

        if (string.IsNullOrWhiteSpace(settings.PostgresPassword))
        {
            settings.PostgresPassword = GenerateSecret(24);
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.OidcClientSecret))
        {
            settings.OidcClientSecret = GenerateSecret(32);
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.OidcCertPassword))
        {
            settings.OidcCertPassword = GenerateSecret(24);
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.InitialAdminPassword))
        {
            settings.InitialAdminPassword = GenerateAdminPassword();
            changed = true;
        }

        if (changed)
        {
            Save(filesDir, settings);
        }

        return settings;
    }

    public static void Save(string filesDir, MobileSettings settings)
    {
        Directory.CreateDirectory(filesDir);
        var path = GetSettingsPath(filesDir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static string GenerateAdminPassword()
        => "Solace-" + GenerateSecret(12);

    private static string GenerateSecret(int length)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return new string(chars);
    }
}
