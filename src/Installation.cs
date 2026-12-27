using Velopack.Locators;

namespace CatsLandscape;

/// <summary>
/// What is different when Setup installed the program. A copy that was just put in a folder, like a
/// build during development, has no updates and keeps its data next to it.
/// </summary>
internal static class Installation
{
    public static bool IsInstalled => VelopackLocator.Current.CurrentlyInstalledVersion != null;

    /// <summary>
    /// The folder with the settings and the saved snow. An update replaces the whole folder of an
    /// installed program, so that can't be the place.
    /// </summary>
    public static string DataFolder => IsInstalled
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatsLandscape")
        : AppContext.BaseDirectory;
}
