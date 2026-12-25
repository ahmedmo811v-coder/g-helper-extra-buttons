using System.Diagnostics;

namespace GHelper.Helpers;

/// <summary>Launch the locally installed AMD Software: Adrenalin Edition UI on demand.</summary>
internal static class AdrenalinLauncher
{
    internal static string? FindInstalledExecutable()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrEmpty(programFiles)) return null;
        string path = Path.Combine(programFiles, "AMD", "CNext", "CNext", "RadeonSoftware.exe");
        return File.Exists(path) ? path : null;
    }

    internal static void Launch()
    {
        string path = FindInstalledExecutable() ??
            throw new FileNotFoundException("AMD Software: Adrenalin Edition was not found in its standard installation location.");
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = true
        });
    }
}
