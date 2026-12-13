using System.IO;
using System.Text.Json;

namespace NearLink.Avalonia.Services;

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "NearLink",
        "settings.json");

    public string Theme { get; set; } = "system";
    public bool UseNativeNotifications { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public int PhotoSizeIndex { get; set; } = 1;
    public int PhotoLimitIndex { get; set; } = 1;
    public bool ScrcpyCurtain { get; set; } = true;
    public int ScrcpyAudioIndex { get; set; }
    public int ScrcpyBitrateIndex { get; set; } = 2;
    public int ScrcpyFpsIndex { get; set; } = 1;
    public int ScrcpyDisplayIndex { get; set; }
    public bool ClipboardWatchEnabled { get; set; } = true;
    public List<string> MutedApps { get; set; } = new();
    public string RelayUrl { get; set; } = string.Empty;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (loaded is not null)
                {
                    loaded.Theme ??= "system";
                    loaded.MutedApps ??= new List<string>();
                    loaded.RelayUrl ??= string.Empty;
                    return loaded;
                }
            }
        }
        catch
        {
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
        }
    }
}
