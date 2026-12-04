using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Dude.App.Services;

/// <summary>Opens files, folders and links with the operating system's programs.</summary>
public static class ExternalLauncher
{
    /// <summary>Opens a file, folder or URL with its default program; false when that failed.</summary>
    [ExcludeFromCodeCoverage(Justification = "Starts the desktop's own programs, which a test must not do; tests pass a launcher of their own.")]
    public static bool Open(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Starts a program with arguments (a terminal running a command-line client); false when that failed.</summary>
    [ExcludeFromCodeCoverage(Justification = "Starts the desktop's own programs, which a test must not do; tests pass a launcher of their own.")]
    public static bool Start(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }
}
