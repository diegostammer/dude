using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>A configuration problem of a data source, with a fix when there is an obvious one.</summary>
public sealed partial class ProblemItem(string text, string? fixLabel = null, Action? fix = null)
{
    public string Text => text;

    public string? FixLabel => fixLabel;

    public bool HasFix => fix is not null;

    [RelayCommand]
    public void Fix() => fix?.Invoke();
}

/// <summary>The problems panel of the data source editor, and the password of a URL.</summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>What is wrong or missing in the form, found as the user types.</summary>
    public IReadOnlyList<ProblemItem> Problems => [.. FindProblems()];

    public bool HasProblems => Problems.Count > 0;

    /// <summary>Recomputes the problems when the form or its network settings change.</summary>
    private void WatchProblems()
    {
        PropertyChanged += OnFormChanged;
        Network.PropertyChanged += OnFormChanged;
        Network.Hops.CollectionChanged += (_, _) => RaiseProblems();
    }

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(Problems) or nameof(HasProblems) or nameof(Status) or nameof(StatusIsError) or nameof(Diagnostics)))
        {
            RaiseProblems();
        }
    }

    private void RaiseProblems()
    {
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(HasProblems));
    }

    private IEnumerable<ProblemItem> FindProblems()
    {
        var loc = Loc.Instance;
        if (UsesUrl)
        {
            if (string.IsNullOrWhiteSpace(DatabaseUrl))
            {
                yield return new ProblemItem(loc["Problem.NoUrl"]);
            }
            else if (UrlError(DatabaseUrl) is { } error)
            {
                yield return new ProblemItem(loc.Format("Problem.BadUrl", error));
            }
        }
        else if (string.IsNullOrWhiteSpace(Host))
        {
            yield return new ProblemItem(loc["Problem.NoHost"]);
        }

        if (OwnsCredentials && PasswordSourceChoice.Value == PasswordSource.Command && string.IsNullOrWhiteSpace(PasswordCommand))
        {
            yield return new ProblemItem(loc["Problem.NoCommand"]);
        }

        if (OwnsCredentials && PasswordSourceChoice.Value == PasswordSource.Environment)
        {
            if (string.IsNullOrWhiteSpace(PasswordCommand))
            {
                yield return new ProblemItem(loc["Problem.NoVariable"]);
            }
            else if (_services.Platform.GetEnvironmentVariable(PasswordCommand.Trim()) is null)
            {
                yield return new ProblemItem(loc.Format("Problem.VariableNotSet", PasswordCommand.Trim()));
            }
        }

        if (!UsesUrl && Tls is TlsMode.VerifyCa or TlsMode.VerifyFull && !UseSystemTrustStore
            && string.IsNullOrWhiteSpace(RootCertificate) && _services.Settings.Current.Security.TrustedCertificateFiles.Count == 0)
        {
            yield return new ProblemItem(loc["Problem.NothingTrusted"], loc["Problem.TrustSystem"], () => UseSystemTrustStore = true);
        }

        foreach (var file in new[] { RootCertificate, ClientCertificate, ClientKey }.Where(f => !UsesUrl && !string.IsNullOrWhiteSpace(f)).Concat(
            Network.Hops.Where(h => OwnsNetwork && Network.SshEnabled && h.Auth == SshAuth.KeyFile && !string.IsNullOrWhiteSpace(h.KeyFile)).Select(h => h.KeyFile)))
        {
            if (!File.Exists(PathInput.Expand(file!.Trim(), _services.Platform)))
            {
                yield return new ProblemItem(loc.Format("Problem.FileNotFound", file.Trim()));
            }
        }

        if (!OwnsNetwork)
        {
            yield break;
        }

        if (Network.SshEnabled && Network.Hops.All(h => h.Host.Trim().Length == 0))
        {
            yield return new ProblemItem(loc["Problem.NoHop"], loc["Ssh.AddHop"], Network.AddHop);
        }

        if (Network.TunnelEnabled && string.IsNullOrWhiteSpace(Network.TunnelCommandText))
        {
            yield return new ProblemItem(loc["Problem.NoTunnelCommand"], loc["Problem.TurnOff"], () => Network.TunnelEnabled = false);
        }

        if (Network.ProxyKind != ProxyKind.None && string.IsNullOrWhiteSpace(Network.ProxyHost))
        {
            yield return new ProblemItem(loc["Problem.NoProxyHost"], loc["Problem.NoProxy"], () => Network.ProxyKind = ProxyKind.None);
        }
    }

    /// <summary>Why the URL cannot be read, or null when it can.</summary>
    private string? UrlError(string url)
    {
        try
        {
            (_services.Drivers.ForUrl(url.Trim()) ?? Driver).ParseUrl(url.Trim());
            return null;
        }
        catch (FormatException e)
        {
            return e.Message;
        }
    }

    /// <summary>The password written in a URL, or null.</summary>
    private string? UrlPassword(string url)
    {
        try
        {
            return string.IsNullOrWhiteSpace(url) ? null : (_services.Drivers.ForUrl(url.Trim()) ?? Driver).ParseUrl(url.Trim()).Password;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The URL without its password (user:password@ and a password= parameter).</summary>
    public static string WithoutPassword(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var noUserInfo = UserInfoPassword().Replace(url.Trim(), "$1@");
        var noParameter = PasswordParameter().Replace(noUserInfo, match => match.Groups[2].Success ? match.Groups[1].Value : string.Empty).TrimEnd('?', '&');

        // libpq key/value text: password=secret or password='a secret' between spaces.
        return KeyValuePassword().Replace(noParameter, string.Empty).Trim();
    }

    [GeneratedRegex(@"(^|\s)password\s*=\s*('(\\.|[^'])*'|\S*)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValuePassword();

    [GeneratedRegex(@"(://[^:/@?#]*):[^@/?#]*@")]
    private static partial Regex UserInfoPassword();

    [GeneratedRegex(@"([?&])password=[^&]*(&)?", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordParameter();
}
