using System.IO;
using System.Text.Json;

namespace DNF110.CloudLauncher;

public sealed record Launcher110Settings(
    string ServerUrl = Launcher110Settings.DefaultServerUrl,
    string CertificateSha256 = Launcher110Settings.DefaultCertificateSha256,
    string ClientDirectory = "",
    string Account = "",
    bool RememberAccount = true,
    bool RememberPassword = false,
    bool AutoCheckUpdates = true,
    bool CloseAfterLaunch = false)
{
    public const string DefaultServerUrl = "https://103.236.92.250:7443";
    public const string DefaultCertificateSha256 = "02EF1B8A5684FDBA8A87794B096A4B0A1C08C121F55830DD8703B187860387D2";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DNF110CloudLauncher");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");
    public static string CredentialPath => Path.Combine(SettingsDirectory, "remembered-credential.bin");

    public static string FindDefaultClientDirectory(string? baseDirectory = null)
    {
        string root = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(root, "DNF.exe")) && File.Exists(Path.Combine(root, "Script.pvf")))
            return root;
        return "";
    }

    public static Launcher110Settings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<Launcher110Settings>(File.ReadAllText(SettingsPath), Json);
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.ClientDirectory) || !Directory.Exists(loaded.ClientDirectory))
                    {
                        string autoDir = FindDefaultClientDirectory();
                        if (!string.IsNullOrEmpty(autoDir))
                            loaded = loaded with { ClientDirectory = autoDir };
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时回退默认值
        }
        return new Launcher110Settings(ClientDirectory: FindDefaultClientDirectory());
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    public static string NormalizeFingerprint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return new string(raw.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
    }

    public static string NormalizeServerUrl(string? raw)
    {
        string value = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(value)) return "";
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("服务器地址必须是有效的 HTTPS 地址，例如 https://103.236.92.250:7443");
        return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
    }
}
