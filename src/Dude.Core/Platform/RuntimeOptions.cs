using System.Globalization;
using Dude.Core.Settings;

namespace Dude.Core.Platform;

/// <summary>
/// DUDE's counterpart of JVM options: .NET runtime settings (heap limit, GC mode, PGO) chosen in
/// Settings → Advanced. The runtime reads them from <c>DOTNET_*</c> environment variables at process
/// start, so when they differ from the running process DUDE restarts itself once with them set.
/// </summary>
public static class RuntimeOptions
{
    /// <summary>Set on the restarted process so it never restarts again.</summary>
    public const string AppliedMarker = "DUDE_RUNTIME_APPLIED";

    /// <summary>The environment variables that express <paramref name="settings"/>.</summary>
    public static IReadOnlyDictionary<string, string> ToEnvironment(RuntimeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var env = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (settings.HeapHardLimitMb is > 0 and var mb)
        {
            env["DOTNET_GCHeapHardLimit"] = ((long)mb * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
        }

        if (settings.ServerGc)
        {
            env["DOTNET_gcServer"] = "1";
        }

        if (!settings.ConcurrentGc)
        {
            env["DOTNET_gcConcurrent"] = "0";
        }

        if (!settings.TieredPgo)
        {
            env["DOTNET_TieredPGO"] = "0";
        }

        foreach (var (name, value) in settings.Extra.Where(e => e.Key.StartsWith("DOTNET_", StringComparison.Ordinal)))
        {
            env[name] = value;
        }

        return env;
    }

    /// <summary>
    /// The variables to add when DUDE must restart to apply <paramref name="settings"/>, or null when
    /// the running process already has them (or is itself the restarted process).
    /// </summary>
    public static IReadOnlyDictionary<string, string>? RelaunchEnvironment(RuntimeSettings settings, Func<string, string?> currentEnvironment)
    {
        ArgumentNullException.ThrowIfNull(currentEnvironment);
        if (currentEnvironment(AppliedMarker) is not null)
        {
            return null;
        }

        var wanted = ToEnvironment(settings);
        if (wanted.All(w => currentEnvironment(w.Key) == w.Value))
        {
            return null;
        }

        return new Dictionary<string, string>(wanted, StringComparer.Ordinal) { [AppliedMarker] = "1" };
    }
}
