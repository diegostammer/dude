using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace Dude.Tools.SqlServer;

/// <summary>A NuGet package DUDE downloads itself: id, version, the SHA-512 of the .nupkg (base64) and the files it takes from it.</summary>
public sealed record VendorPackage(string Id, string Version, string Sha512, IReadOnlyList<string> Assets);

/// <summary>
/// Microsoft's Data-Tier Application Framework (DacFx), which builds, compares and deploys SQL Server schemas. It is
/// licensed by Microsoft under its own terms (not open source), so DUDE does not ship it: it is downloaded from NuGet on
/// first use, after the user accepts Microsoft's licence, into DUDE's data folder, and loaded from there. Every package
/// is pinned to a version and checked against its SHA-512 before anything is unpacked. The system database dacpacs
/// (master, msdb) that project references use come the same way.
/// </summary>
public sealed class DacFxLibrary
{
    /// <summary>NuGet's package content service (the same layout as a local packages folder: id/version/id.version.nupkg).</summary>
    public const string NuGetFeed = "https://api.nuget.org/v3-flatcontainer/";

    /// <summary>Microsoft's licence terms of the DacFx package.</summary>
    public const string LicenseUrl = "https://www.nuget.org/packages/Microsoft.SqlServer.DacFx/170.6.60/License";

    /// <summary>The environment variable DacFx reads to stay quiet whatever its host asks for.</summary>
    public const string TelemetryOptOut = "DACFX_TELEMETRY_OPTOUT";

    private readonly string _feed;
    private readonly HttpClient? _http;
    private readonly bool _useBundled;
    private readonly string _nugetFolder;
    private bool _active;

    /// <param name="root">DUDE's folder for downloaded libraries; DacFx goes to "dacfx/&lt;version&gt;" under it.</param>
    /// <param name="feed">Where packages come from (an https URL or a local folder with the same layout).</param>
    /// <param name="http">The HTTP client for an https feed.</param>
    /// <param name="useBundled">Count DacFx as installed when it sits next to DUDE (development builds and tests).</param>
    /// <param name="packages">The packages to install (<see cref="DacFxPackages"/> unless a test says otherwise).</param>
    /// <param name="nugetFolder">The NuGet packages folder looked into first for system dacpacs (~/.nuget/packages by default).</param>
    public DacFxLibrary(string root, string? feed = null, HttpClient? http = null, bool useBundled = true, IReadOnlyList<VendorPackage>? packages = null, string? nugetFolder = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        Root = root;
        Folder = Path.Combine(root, "dacfx", "170.6.60");
        _feed = feed ?? NuGetFeed;
        _http = http;
        _useBundled = useBundled;
        Packages = packages ?? DacFxPackages;
        _nugetFolder = nugetFolder ?? NuGetPackagesFolder;
    }

    /// <summary>DUDE's folder for downloaded libraries.</summary>
    public string Root { get; }

    /// <summary>The packages this library installs.</summary>
    public IReadOnlyList<VendorPackage> Packages { get; }

    /// <summary>
    /// The packages DacFx needs that DUDE does not ship (DacFx itself and its dependencies). Not its telemetry
    /// library (Microsoft.ApplicationInsights): DacFx's telemetry is off (<see cref="Activate"/>), and DacFx never
    /// loads that library while it is.
    /// </summary>
    public static IReadOnlyList<VendorPackage> DacFxPackages { get; } =
    [
        new("Microsoft.SqlServer.DacFx", "170.6.60", "xbs9Vgl8PDMp0joytMQBfP1BWnL3fbsUdc3Yo+dwLEYvO5xgu2FeqaqkqGIGY1mL3/9NQRvwyeg6YzJlvjaKRQ==",
            ["lib/net10.0/Microsoft.Data.Tools.Schema.Sql.dll", "lib/net10.0/Microsoft.Data.Tools.Schema.Tasks.Sql.dll", "lib/net10.0/Microsoft.Data.Tools.Sql.DesignServices.dll",
             "lib/net10.0/Microsoft.Data.Tools.Utilities.dll", "lib/net10.0/Microsoft.SqlServer.Dac.Extensions.dll", "lib/net10.0/Microsoft.SqlServer.Dac.dll"]),
        new("Microsoft.SqlServer.Types", "170.1000.7", "sHpJ8rg9WvBc9q8FZrWGEgcfp/7ZERVhkL8ry9lMzjzhtrdP663RaDpMqG7EyBPxvSrSqI+biDOLqTPLlne1Dg==", ["lib/netstandard2.0/Microsoft.SqlServer.Types.dll"]),
        new("Microsoft.Build", "15.9.20", "b42hOwbOknlaqSjvmGdBRSgK6uKqsK3SL5977KGXgPkCJPcpb9hUIisjuFygVe9xuCEcKPZx8CRB+q6pf2M4Yg==", ["lib/netcoreapp2.1/Microsoft.Build.dll"]),
        new("Microsoft.Build.Framework", "15.9.20", "j7KrBtZrD+YQPAu+8K1a0J7HgDf0X18bSnqu5llKXxHZ5Cb1t3eSlEtZPUDFqsv3RCBzByggjIBaxrmdvHxLqA==", ["lib/netstandard2.0/Microsoft.Build.Framework.dll"]),
        new("Microsoft.Build.Utilities.Core", "15.9.20", "s5F2IDARivpFJ+RiwOBnCt6Higu88nhDYfaUWwJ2ecBSf83HZsc3E/EjyQIs+4fPAeS5IZsL2ak7gOdxEXubSA==", ["lib/netstandard2.0/Microsoft.Build.Utilities.Core.dll"]),
        new("Azure.Core", "1.35.0", "hENcx03Jyuqv05F4RBEPbxz29UrM3Nbhnr6Wl6NQpoU9BCIbL3XLentrxDCTrH54NLS11Exxi/o8MYgT/cnKFA==", ["lib/net6.0/Azure.Core.dll"]),
        new("Azure.Storage.Blobs", "12.18.0", "IUqHRXnabXCzmmvkzqPK4FuGzLxmKSugDEt5Hm5B/JlJFR+aHDsPW4nCLbG0txThqBSKPqcBBU/oA6c5TaFJgA==", ["lib/net6.0/Azure.Storage.Blobs.dll"]),
        new("Azure.Storage.Common", "12.17.0", "/h8SpUkxMuQy/MbNFeJQGmhYt3JnYfEiGeDojtNgLNzzhyDnRYgjF3ZKYgjORYQpn0Spr+4+v2MZy+0GNJBLrg==", ["lib/net6.0/Azure.Storage.Common.dll"]),
        new("Microsoft.Bcl.AsyncInterfaces", "1.1.1", "yuvf07qFWFqtK3P/MRkEKLhn5r2UbSpVueRziSqj0yJQIKFwG1pq9mOayK3zE5qZCTs0CbrwL9M6R8VwqyGy2w==", ["lib/netstandard2.1/Microsoft.Bcl.AsyncInterfaces.dll"]),
        new("System.ComponentModel.Composition", "8.0.0", "bGhUX5BTivJ9Wax0qnJy7uGq7dn/TQkEpJ2Fpu1etg8dbPwyDkUzNPc1d3I2/jUr9y4wDI3a1dkSmi8X21Pzbw==", ["lib/net8.0/System.ComponentModel.Composition.dll"]),
        new("System.IO.Hashing", "6.0.0", "Rfm2jYCaUeGysFEZjDe7j1R4x6Z6BzumS/vUT5a1AA/AWJuGX71PoGB0RmpyX3VmrGqVnAwtfMn39OHR8Y/5+g==", ["lib/net6.0/System.IO.Hashing.dll"]),
        new("System.IO.Packaging", "8.0.1", "KYkIOAvPexQOLDxPO2g0BVoWInnQhPpkFzRqvNrNrMhVT6kqhVr0zEb6KCHlptLFukxnZrjuMVAnxK7pOGUYrw==", ["lib/net8.0/System.IO.Packaging.dll"]),
        new("System.Memory.Data", "1.0.2", "JGkzeqgBsiZwKJZ1IxPNsDFZDhUvuEdX8L8BDC8N3KOj+6zMcNU28CNN59TpZE/VJYy9cP+5M+sbxtWJx3/xtw==", ["lib/netstandard2.0/System.Memory.Data.dll"]),
        new("System.Runtime.Caching", "8.0.1", "tdl7Q47P09UpRu0C/OQsGJU6GacBzzk4vfp5My9rodD+BchrxmajORnTthH8RxPUTPrIoVDJmLyvJcGxB267nQ==", ["lib/net8.0/System.Runtime.Caching.dll"]),
        new("System.Security.Permissions", "8.0.0", "v/BBylw7XevuAsHXoX9dDUUfmBIcUf7Lkz8K3ZXIKz3YRKpw8YftpSir4n4e/jDTKFoaK37AsC3xnk+GNFI1Ow==", ["lib/net8.0/System.Security.Permissions.dll"]),
        new("System.Windows.Extensions", "8.0.0", "Obg3a90MkOw9mYKxrardLpY2u0axDMrSmy4JCdq2cYbelM2cUwmUir5Bomvd1yxmPL9h5LVHU1tuKBZpUjfASg==", ["lib/net8.0/System.Windows.Extensions.dll"]),
    ];

    /// <summary>Where the downloaded assemblies are.</summary>
    public string Folder { get; }

    /// <summary>DacFx sits next to DUDE's own assemblies (a development build or the tests).</summary>
    public static bool Bundled => File.Exists(Path.Combine(AppContext.BaseDirectory, "Microsoft.SqlServer.Dac.dll"));

    /// <summary>DacFx can be used: it was downloaded (every file is there), or it is bundled and that counts.</summary>
    public bool IsInstalled => (_useBundled && Bundled) || Packages.All(p => p.Assets.All(a => File.Exists(Path.Combine(Folder, Path.GetFileName(a)))));

    /// <summary>Downloads every package, checks it and unpacks its assemblies; reports each package's id as it goes.</summary>
    public async Task InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Folder);
        foreach (var package in Packages)
        {
            progress?.Report(package.Id);
            await UnpackAsync(package, Folder, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The path of a system database dacpac (master, msdb) of a known package version: from the NuGet packages folder
    /// when it is there, otherwise downloaded (and checked) into DUDE's folder on first use.
    /// </summary>
    public async Task<string> SystemDacpacAsync(VendorPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var asset = package.Assets[0];
        var cached = Path.Combine(_nugetFolder, package.Id.ToLowerInvariant(), package.Version, asset);
        if (File.Exists(cached))
        {
            return cached;
        }

        var folder = Path.Combine(Root, "dacpacs", package.Id.ToLowerInvariant(), package.Version);
        var path = Path.Combine(folder, Path.GetFileName(asset));
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            await UnpackAsync(package, folder, cancellationToken).ConfigureAwait(false);
        }

        return path;
    }

    /// <summary>The NuGet global packages folder (NUGET_PACKAGES, or ~/.nuget/packages).</summary>
    public static string NuGetPackagesFolder =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    /// <summary>
    /// Lets .NET load DacFx's assemblies from <see cref="Folder"/> when they are not next to DUDE, and turns DacFx's
    /// telemetry off: DUDE collects nothing, so DacFx must not either.
    /// </summary>
    public void Activate()
    {
        if (!_active)
        {
            _active = true;
            AssemblyLoadContext.Default.Resolving += (context, name) => Resolve(context, name);
        }

        DisableTelemetry();
    }

    /// <summary>
    /// DacFx sends usage data only when its host turns it on (DUDE never does). It is switched off here as well, and
    /// opted out of by its environment variable, so that it stays off; DacFx then never loads the telemetry library,
    /// which DUDE does not download. A method of its own, so that it runs after <see cref="Activate"/> has made DacFx loadable.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void DisableTelemetry()
    {
        Environment.SetEnvironmentVariable(TelemetryOptOut, "1");
        Microsoft.SqlServer.Dac.DacServices.DisableTelemetry();
    }

    /// <summary>The assembly of <paramref name="name"/> from <see cref="Folder"/>, or null when it is not one of the downloaded ones.</summary>
    internal Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        var file = Path.Combine(Folder, name.Name + ".dll");
        return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
    }

    private async Task UnpackAsync(VendorPackage package, string folder, CancellationToken cancellationToken)
    {
        var id = package.Id.ToLowerInvariant();
        var bytes = await DownloadAsync($"{id}/{package.Version}/{id}.{package.Version}.nupkg", cancellationToken).ConfigureAwait(false);
        if (Convert.ToBase64String(SHA512.HashData(bytes)) != package.Sha512)
        {
            throw new InvalidDataException($"{package.Id} {package.Version} does not match its expected SHA-512: the download was not used.");
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var asset in package.Assets)
        {
            var entry = zip.GetEntry(asset) ?? throw new InvalidDataException($"{package.Id} {package.Version} has no {asset}.");
            var target = Path.Combine(folder, Path.GetFileName(asset));
            var partial = target + ".part";
            await entry.ExtractToFileAsync(partial, overwrite: true, cancellationToken).ConfigureAwait(false);
            File.Move(partial, target, overwrite: true);
        }
    }

    private async Task<byte[]> DownloadAsync(string relative, CancellationToken cancellationToken)
    {
        var uri = new Uri(new Uri(_feed.EndsWith('/') ? _feed : _feed + "/"), relative);
        if (uri.IsFile)
        {
            return await File.ReadAllBytesAsync(uri.LocalPath, cancellationToken).ConfigureAwait(false);
        }

        var http = _http ?? throw new InvalidOperationException("No HTTP client was given to download from " + _feed + ".");
        return await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
    }
}
