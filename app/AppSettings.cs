using System.IO;
using System.Text.Json;

namespace MozaBridge.App;

/// <summary>App settings, stored in %AppData%\MozaMustangBridge\settings.json.</summary>
public sealed class AppSettings
{
    public string Port { get; set; } = "Auto";
    public int VjoyId { get; set; } = 1;
    public bool HoldRotaries { get; set; }
    public bool RotarySteps { get; set; }
    public int PulseMs { get; set; } = 80;
    public bool AutoStart { get; set; }

    // RPM LEDs (telemetry from SimHub)
    public bool RpmEnabled { get; set; } = true;
    public List<string>? RpmPalette { get; set; }
    public double RpmStartPercent { get; set; } = 60;
    public bool RpmFlashAtRedline { get; set; } = true;
    public bool RpmPitLimiter { get; set; } = true;
    public string RpmFill { get; set; } = "LeftToRight";
    public string RpmArea { get; set; } = "All";
    public string RpmScheme { get; set; } = "GreenYellowRed";   // or GreenRedBlue, Custom

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MozaMustangBridge", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { /* corrupt or unreadable: fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* settings are a convenience; never crash over them */ }
    }

    public string? PortOrNull => string.Equals(Port, "Auto", StringComparison.OrdinalIgnoreCase) ? null : Port;
}
