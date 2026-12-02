using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Dude.Core.Platform;

namespace Dude.Core.Diagnostics;

/// <summary>Troubleshooting helpers: support bundles and cache cleanup.</summary>
public static class DiagnosticsTools
{
    /// <summary>
    /// Writes a zip with system information, the settings file and recent logs. Secrets are never included:
    /// the vault and its key file stay out of the bundle.
    /// </summary>
    public static void CreateSupportBundle(AppPaths paths, string version, string zipFile)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (File.Exists(zipFile))
        {
            File.Delete(zipFile);
        }

        using var zip = ZipFile.Open(zipFile, ZipArchiveMode.Create);
        var info = zip.CreateEntry("system-info.txt");
        using (var writer = new StreamWriter(info.Open(), Encoding.UTF8))
        {
            writer.Write(SystemInfo(paths, version));
        }

        if (File.Exists(paths.SettingsFile))
        {
            zip.CreateEntryFromFile(paths.SettingsFile, "settings.json");
        }

        if (Directory.Exists(paths.Logs))
        {
            foreach (var log in Directory.GetFiles(paths.Logs, "*.log").Order().TakeLast(5))
            {
                using var source = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var target = zip.CreateEntry("logs/" + Path.GetFileName(log)).Open();
                source.CopyTo(target);
            }
        }
    }

    public static string SystemInfo(AppPaths paths, string version)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return $"""
            DUDE {version}
            OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})
            Process architecture: {RuntimeInformation.ProcessArchitecture}
            .NET: {RuntimeInformation.FrameworkDescription}
            Portable: {paths.Portable}
            Config: {paths.Config}
            Data: {paths.Data}
            Cache: {paths.Cache}
            Logs: {paths.Logs}

            """;
    }

    /// <summary>Deletes everything under the cache directory ("invalidate caches"). Returns the bytes freed.</summary>
    public static long ClearCaches(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!Directory.Exists(paths.Cache))
        {
            return 0;
        }

        var freed = Directory.EnumerateFiles(paths.Cache, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        Directory.Delete(paths.Cache, recursive: true);
        Directory.CreateDirectory(paths.Cache);
        return freed;
    }
}
