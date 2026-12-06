using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>A certificate DUDE trusts, read from its file.</summary>
public sealed record CertificateItem(string File, string Alias, string Subject, string Issuer, string Expires, string Fingerprint, bool IsReadable)
{
    /// <summary>Reads a PEM or DER certificate file; an unreadable one is still listed (so it can be removed).</summary>
    public static CertificateItem Read(string file)
    {
        var alias = Path.GetFileNameWithoutExtension(file);
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(file);
            return new CertificateItem(file, alias, certificate.Subject, certificate.Issuer,
                certificate.NotAfter.ToString("d", System.Globalization.CultureInfo.CurrentCulture), Convert.ToHexString(SHA256.HashData(certificate.RawData)), true);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return new CertificateItem(file, alias, Loc.Instance.Format("Certificates.Unreadable", e.Message), string.Empty, string.Empty, string.Empty, false);
        }
    }
}

/// <summary>Settings of connections: templates folder, shared folders, certificates and tab titles.</summary>
public sealed partial class SettingsDocumentViewModel
{
    // ---- Tabs ---------------------------------------------------------------------------------------

    public bool FullDataSourceNames
    {
        get => S.Tabs.FullDataSourceNames;
        set { S.Tabs.FullDataSourceNames = value; Save(); OnPropertyChanged(); }
    }

    // ---- Connections --------------------------------------------------------------------------------

    private string? _aliasText;

    /// <summary>The server aliases, one per line ("[driver:]name = host[,port]").</summary>
    public string ServerAliases
    {
        get => _aliasText ?? Core.Connections.ServerAliases.Format(S.Connectivity.ServerAliases);
        set
        {
            _aliasText = value;
            var (aliases, problems) = Core.Connections.ServerAliases.Parse(value);
            S.Connectivity.ServerAliases = [.. aliases];
            Save();
            AliasProblems = problems.Count == 0 ? null : Loc.Instance.Format("Settings.AliasProblems", string.Join(", ", problems));
            OnPropertyChanged();
            OnPropertyChanged(nameof(AliasProblems));
        }
    }

    /// <summary>The alias lines that could not be read.</summary>
    public string? AliasProblems { get; private set; }

    /// <summary>
    /// SQL Server's client aliases of this Windows machine (its registry), one per line as "name = host[,port]",
    /// "name = np:pipe" or "name = lpc:host"; DUDE's own aliases of the same name win. Null when there are none.
    /// </summary>
    public string? ClientAliases
    {
        get
        {
            var aliases = Core.Connections.ClientAliases.Read(_services.ClientAliasReader);
            return aliases.Count == 0 ? null : string.Join('\n', aliases.Select(a => a.Name + " = " + a.Protocol switch
            {
                Core.Connections.ClientAliases.NamedPipes => "np:" + a.Host,
                Core.Connections.ClientAliases.SharedMemory => "lpc:" + a.Host,
                _ => a.Host + (a.Port is { } port ? "," + port.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty),
            }));
        }
    }

    /// <summary>The registry has client aliases to show.</summary>
    public bool HasClientAliases => ClientAliases is not null;

    public bool ConfirmCommandLineConnections
    {
        get => S.Connectivity.ConfirmCommandLineConnections;
        set { S.Connectivity.ConfirmCommandLineConnections = value; Save(); OnPropertyChanged(); }
    }

    public string TemplatesFolder
    {
        get => S.Connectivity.TemplatesFolder ?? string.Empty;
        set { S.Connectivity.TemplatesFolder = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); Save(); OnPropertyChanged(); }
    }

    public string DefaultTemplatesFolder => _services.Paths.Config;

    [RelayCommand]
    public async Task BrowseTemplatesFolder()
    {
        if (await _main.AskPathAsync(Loc.Instance["Settings.TemplatesFolder"], TemplatesFolder).ConfigureAwait(true) is { } folder)
        {
            TemplatesFolder = folder;
        }
    }

    /// <summary>Shared data source folders, one per line.</summary>
    public string SharedFolders
    {
        get => string.Join(Environment.NewLine, S.Connectivity.SharedFolders);
        set { S.Connectivity.SharedFolders = [.. value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    [RelayCommand]
    public async Task AddSharedFolder()
    {
        if (await _main.AskPathAsync(Loc.Instance["Settings.AddSharedFolder"], null).ConfigureAwait(true) is { } folder)
        {
            S.Connectivity.SharedFolders.Add(folder.Trim());
            Save();
            OnPropertyChanged(nameof(SharedFolders));
        }
    }

    // ---- Certificates -------------------------------------------------------------------------------

    public bool UseSystemCertificates
    {
        get => S.Security.UseSystemCertificates;
        set { S.Security.UseSystemCertificates = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>The certificates DUDE trusts, with what each one is.</summary>
    public ObservableCollection<CertificateItem> Certificates { get; } = [];

    /// <summary>Where imported certificates are copied to.</summary>
    public string CertificatesFolder => Path.Combine(_services.Paths.Config, "certificates");

    private void RefreshCertificates()
    {
        Certificates.Clear();
        foreach (var file in S.Security.TrustedCertificateFiles)
        {
            Certificates.Add(CertificateItem.Read(Core.Platform.PathInput.Expand(file, _services.Platform)));
        }

        OnPropertyChanged(nameof(TrustedCertificates));
    }

    /// <summary>Copies a .crt, .cer or .pem file into DUDE's certificate folder under an alias, and trusts it.</summary>
    [RelayCommand]
    public async Task ImportCertificate()
    {
        if (await _main.AskPathAsync(Loc.Instance["Certificates.Import"], null).ConfigureAwait(true) is not { } file)
        {
            return;
        }

        var source = Core.Platform.PathInput.Expand(file, _services.Platform);
        if (!File.Exists(source))
        {
            _services.Notifications.Post(Loc.Instance["Certificates.Import"], Loc.Instance.Format("File.NotFound", source), Core.Notifications.NotificationSeverity.Warning, "connections");
            return;
        }

        if (await _main.Prompt.AskAsync(Loc.Instance["Certificates.Alias"], Path.GetFileNameWithoutExtension(source)).ConfigureAwait(true) is not { } alias
            || alias.Trim().Length == 0)
        {
            return;
        }

        var name = string.Concat(alias.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        Directory.CreateDirectory(CertificatesFolder);
        var target = Path.Combine(CertificatesFolder, name + Path.GetExtension(source));
        File.Copy(source, target, overwrite: true);
        if (!S.Security.TrustedCertificateFiles.Contains(target, StringComparer.Ordinal))
        {
            S.Security.TrustedCertificateFiles.Add(target);
        }

        Save();
        RefreshCertificates();
    }

    /// <summary>No longer trusts a certificate (an imported copy is deleted).</summary>
    [RelayCommand]
    public void RemoveCertificate(CertificateItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        S.Security.TrustedCertificateFiles.RemoveAll(f => Core.Platform.PathInput.Expand(f, _services.Platform) == item.File);
        if (Path.GetDirectoryName(item.File) == CertificatesFolder)
        {
            File.Delete(item.File);
        }

        Save();
        RefreshCertificates();
    }
}
