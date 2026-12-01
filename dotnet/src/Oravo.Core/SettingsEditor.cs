using System.Diagnostics;

namespace Oravo.Core;

/// <summary>"Edit settings" and "Reset settings" in the tray menu.</summary>
public static class SettingsEditor
{
    /// <summary>
    /// Write the default settings if there is no file, or nothing in it. A file with any content is
    /// not touched.
    /// </summary>
    public static void EnsureExists(string path)
    {
        if (!File.Exists(path) || string.IsNullOrWhiteSpace(File.ReadAllText(path))) new Config().Save(path);
    }

    /// <summary>
    /// Replace the settings with the defaults. The previous file is copied to <c>.bak</c> first,
    /// unless it was empty or already held the defaults, so that an earlier backup is not lost to one
    /// with nothing worth keeping.
    /// </summary>
    /// <returns>The backup's path, or null if none was made.</returns>
    public static string? Reset(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var defaults = new Config().Save(path + ".new");
        string? backup = null;
        if (File.Exists(path))
        {
            var current = File.ReadAllText(path);
            if (!string.IsNullOrWhiteSpace(current) && Lines(current) != Lines(File.ReadAllText(defaults)))
            {
                backup = path + ".bak";
                File.Copy(path, backup, overwrite: true);
            }
        }

        File.Move(defaults, path, overwrite: true);
        return backup;
    }

    // Notepad may save with different line endings.
    private static string Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd();

    /// <summary>
    /// How to start Notepad on a file. Notepad is named by its full path, so that no other program of
    /// that name can be picked up, and is used because .json files may have no editor associated.
    /// </summary>
    public static ProcessStartInfo Notepad(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
        {
            UseShellExecute = false,
        };
        start.ArgumentList.Add(path);
        return start;
    }
}
