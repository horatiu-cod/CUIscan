namespace FirmeCheck.Core;

public static class OnrcDataPaths
{
    public static string Resolve(string? configuredPath = null)
    {
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? Environment.GetEnvironmentVariable("FIRMECHECK_DATA_DIR")
            : configuredPath;

        if (string.IsNullOrWhiteSpace(path))
        {
            var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            path = string.IsNullOrWhiteSpace(localApplicationData)
                ? Path.Combine(AppContext.BaseDirectory, "App_Data", "Onrc")
                : Path.Combine(localApplicationData, "FirmeCheck", "Onrc");
        }

        return Path.GetFullPath(path);
    }
}
