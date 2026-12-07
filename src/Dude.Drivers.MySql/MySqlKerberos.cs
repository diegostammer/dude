using System.Diagnostics;
using System.Runtime.InteropServices;
using Dude.Sdk;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>
/// Kerberos sign-in to MariaDB's GSSAPI plugin (auth_gssapi). MySqlConnector answers it with the operating system's
/// Kerberos library and the current ticket cache: on Linux and macOS GSSAPI (libgssapi_krb5), which reads its
/// configuration and ticket cache from KRB5_CONFIG and KRB5CCNAME; on Windows SSPI with the signed-in user's ticket.
/// DUDE sets those two for the time of the sign-in and, when asked, first gets a ticket with kinit.
/// </summary>
internal static partial class MySqlKerberos
{
    public const string ConfigProperty = "kerberos_config";
    public const string CacheProperty = "kerberos_cache";
    public const string KinitProperty = "kerberos_kinit";
    public const string KinitProgramProperty = "kinit_program";

    /// <summary>One sign-in at a time changes the process environment.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Environment changes reach the native library too (setenv); off on Windows, where SSPI reads no variables.</summary>
    internal static bool SetNativeEnvironment { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>True when the data source names a Kerberos configuration, ticket cache, or asks for kinit.</summary>
    public static bool Applies(ConnectionSettings settings) =>
        settings.Property(ConfigProperty) is { Length: > 0 } || settings.Property(CacheProperty) is { Length: > 0 } || Kinit(settings);

    private static bool Kinit(ConnectionSettings settings) => settings.Property(KinitProperty) is { } value && bool.Parse(value);

    /// <summary>
    /// The service principal as the operating system's library takes it: "service/host"; a realm ("@REALM") is dropped
    /// because .NET reads the name as a host-based service and the default realm of the configuration applies.
    /// </summary>
    public static string ServicePrincipal(string spn)
    {
        ArgumentNullException.ThrowIfNull(spn);
        var at = spn.IndexOf('@', StringComparison.Ordinal);
        return spn.Contains('/', StringComparison.Ordinal) && at > 0 ? spn[..at] : spn;
    }

    /// <summary>
    /// Sets KRB5_CONFIG and KRB5CCNAME from the data source and runs kinit when asked; disposing the result puts the
    /// previous values back. Null when the data source has no Kerberos settings.
    /// </summary>
    public static async Task<IAsyncDisposable?> PrepareAsync(ConnectionSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Applies(settings))
        {
            return null;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var scope = new Scope();
        try
        {
            if (settings.Property(ConfigProperty) is { Length: > 0 } config)
            {
                scope.Set("KRB5_CONFIG", config);
            }

            var cache = settings.Property(CacheProperty) is { Length: > 0 } path ? (path.Contains(':', StringComparison.Ordinal) ? path : "FILE:" + path) : null;
            if (cache is not null)
            {
                scope.Set("KRB5CCNAME", cache);
            }

            if (Kinit(settings))
            {
                await RunKinitAsync(settings, cache, cancellationToken).ConfigureAwait(false);
            }

            return scope;
        }
        catch (Exception e)
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }
    }

    /// <summary>
    /// <see cref="PrepareAsync"/> for a sign-in that ends synchronously (the authentication proxy's): disposing the
    /// result puts the variables back.
    /// </summary>
    internal static async Task<IDisposable?> EnterAsync(ConnectionSettings settings, CancellationToken cancellationToken) =>
        (IDisposable?)await PrepareAsync(settings, cancellationToken).ConfigureAwait(false);

    /// <summary>Gets a ticket for the data source's user with its password (kinit reads it from standard input).</summary>
    private static async Task RunKinitAsync(ConnectionSettings settings, string? cache, CancellationToken cancellationToken)
    {
        if (settings.User is not { Length: > 0 } user || settings.Password is not { Length: > 0 } password)
        {
            throw new InvalidOperationException("kinit needs the data source's user (the Kerberos principal) and password.");
        }

        var info = new ProcessStartInfo(settings.Property(KinitProgramProperty) is { Length: > 0 } program ? program : "kinit")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (cache is not null)
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(cache);
        }

        info.ArgumentList.Add(user);
        Process process;
        try
        {
            process = Process.Start(info)!;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException($"kinit could not start ({info.FileName}): {e.Message}", e);
        }

        using (process)
        {
            await process.StandardInput.WriteLineAsync(password).ConfigureAwait(false);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await output.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"kinit failed for {user} (exit code {process.ExitCode}): {error.Trim()}");
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int NativeSetenv(string name, string value, int overwrite);

    [LibraryImport("libc", EntryPoint = "unsetenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int NativeUnsetenv(string name);

    /// <summary>Sets (or removes, for null) a variable in .NET's environment and, where it matters, the native one.</summary>
    internal static void SetVariable(string name, string? value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (!SetNativeEnvironment)
        {
            return;
        }

        _ = value is null ? NativeUnsetenv(name) : NativeSetenv(name, value, 1);
    }

    /// <summary>The variables changed for one sign-in; disposing restores them and lets the next sign-in in.</summary>
    private sealed class Scope : IAsyncDisposable, IDisposable
    {
        private readonly List<(string Name, string? Previous)> _changed = [];

        public void Set(string name, string value)
        {
            _changed.Add((name, Environment.GetEnvironmentVariable(name)));
            SetVariable(name, value);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            foreach (var (name, previous) in _changed)
            {
                SetVariable(name, previous);
            }

            Gate.Release();
        }
    }
}
