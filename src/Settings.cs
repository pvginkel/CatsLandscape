using System.Text.Json;
using System.Text.Json.Serialization;
using CatsLandscape.Scene;

namespace CatsLandscape;

/// <summary>The choices made in the tray menu, kept in a file.</summary>
internal sealed class Settings
{
    private static readonly string Path = System.IO.Path.Combine(Installation.DataFolder, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Ids of the ticked monitors, or null as long as nobody chose: then it is the main one.</summary>
    public List<string>? Monitors { get; set; }
    public Snowfall Snowfall { get; set; } = Snowfall.Normal;

    public static Settings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path), Options) ?? new Settings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Installation.DataFolder);
            File.WriteAllText(Path, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The choice still holds until the program closes.
        }
    }
}
