using System.IO;
using System.Text.Json;
using CodexUsage;

namespace CodexWidget;

/// <summary>Numeric values match the old PricingMode (Offline=0, Online=1) so old numeric files still load.</summary>
public enum PricingChoice
{
    Offline = 0,
    Online = 1,
    /// <summary>Follow ccusage.json (pass null to the library).</summary>
    Auto = 2,
}

public sealed class Settings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public PricingChoice Pricing { get; set; } = PricingChoice.Auto;

    // The string enum converter also accepts the old numeric form when reading.
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CodexWidget", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch { }
    }
}
