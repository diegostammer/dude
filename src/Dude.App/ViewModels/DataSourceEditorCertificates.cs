using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Connections;
using Dude.Tools.Admin;

namespace Dude.App.ViewModels;

/// <summary>
/// The SSL certificate wizard of the editor's TLS tab (MySQL and MariaDB): a certificate authority, server and client
/// certificates and a sample options file written to a folder, and the client files put into the TLS fields.
/// </summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>The wizard is offered for MySQL-protocol data sources (its sample is a my.cnf).</summary>
    public bool IsMySql => (DriverChoice?.Value ?? _original.DriverId) == "mysql";

    [ObservableProperty] public partial bool ShowCertificateWizard { get; set; }

    [ObservableProperty] public partial string CertificateFolder { get; set; } = string.Empty;

    /// <summary>Comma-separated host names and addresses of the server certificate.</summary>
    [ObservableProperty] public partial string CertificateServerNames { get; set; } = string.Empty;

    [ObservableProperty] public partial string CertificateClientName { get; set; } = string.Empty;

    [ObservableProperty] public partial string CertificateDays { get; set; } = "3650";

    [ObservableProperty] public partial string? CertificateStatus { get; set; }

    [ObservableProperty] public partial bool CertificateStatusIsError { get; set; }

    /// <summary>The sample options file of the last generated set.</summary>
    [ObservableProperty] public partial string? CertificateSample { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCertificates))]
    public partial GeneratedCertificates? Certificates { get; set; }

    public bool HasCertificates => Certificates is not null;

    /// <summary>Shows (or hides) the wizard, starting from the data source's host, user and a folder of its own.</summary>
    [RelayCommand]
    public void OpenCertificateWizard()
    {
        ShowCertificateWizard = !ShowCertificateWizard;
        if (CertificateFolder.Length == 0)
        {
            CertificateFolder = Path.Combine(_services.Paths.Data, "certificates", _original.Id.ToString("N"));
        }

        if (CertificateServerNames.Length == 0)
        {
            var host = Host.Trim();
            CertificateServerNames = host.Length == 0 || host == "localhost" ? "localhost" : $"{host}, localhost";
        }

        if (CertificateClientName.Length == 0)
        {
            CertificateClientName = User is { Length: > 0 } user ? user.Trim() : "client";
        }
    }

    [RelayCommand]
    public Task BrowseCertificateFolder() => Browse("Certificates.Folder", CertificateFolder, path => CertificateFolder = path);

    /// <summary>Writes the certificate authority, server and client certificates and the sample, asking before replacing files.</summary>
    [RelayCommand]
    public async Task GenerateCertificates()
    {
        var names = CertificateServerNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (CertificateFolder.Trim().Length == 0 || names.Length == 0 || CertificateClientName.Trim().Length == 0)
        {
            CertificateFailed("Certificates.NeedNames");
            return;
        }

        if (!int.TryParse(CertificateDays.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var days) || days is < 1 or > 36500)
        {
            CertificateFailed("Certificates.BadDays");
            return;
        }

        var folder = Core.Platform.PathInput.Expand(CertificateFolder, _services.Platform);
        if (MySqlCertificates.Existing(folder).Count > 0 && Confirm is { } confirm
            && !await confirm(Loc.Instance["Certificates.Generate"], Loc.Instance.Format("Certificates.Overwrite", folder)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            Certificates = MySqlCertificates.Generate(folder, new CertificateRequestOptions
            {
                ServerNames = names,
                ClientName = CertificateClientName.Trim(),
                ValidDays = days,
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CertificateStatus = e.Message;
            CertificateStatusIsError = true;
            return;
        }

        CertificateSample = await File.ReadAllTextAsync(Certificates.OptionsFile).ConfigureAwait(true);
        CertificateStatus = Loc.Instance.Format("Certificates.Generated", Certificates.Files.Count, folder);
        CertificateStatusIsError = false;
    }

    /// <summary>Puts the generated certificate authority and client files into the TLS fields and verifies the server fully.</summary>
    [RelayCommand]
    public void UseCertificates()
    {
        if (Certificates is not { } files)
        {
            return;
        }

        RootCertificate = files.AuthorityCertificate;
        ClientCertificate = files.ClientCertificate;
        ClientKey = files.ClientKey;
        Tls = TlsMode.VerifyFull;
        CertificateStatus = Loc.Instance["Certificates.Used"];
        CertificateStatusIsError = false;
    }

    private void CertificateFailed(string key)
    {
        CertificateStatus = Loc.Instance[key];
        CertificateStatusIsError = true;
    }
}
