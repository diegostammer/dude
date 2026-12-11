using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Tools.Backup;

namespace Dude.App.ViewModels;

/// <summary>
/// Starts a PostgreSQL server in a Docker container (pulling the image when needed), waits until it accepts
/// connections and adds it as a data source; the container can be removed again from here.
/// </summary>
public sealed partial class DockerDatabaseViewModel : DudeDocument
{
    public const string KindName = "docker-database";

    private readonly AppServices _services;
    private readonly StringBuilder _log = new();

    public DockerDatabaseViewModel(AppServices services, string? id = null)
        : base(KindName, id ?? KindName, Loc.Instance["Docker.Title"], "Docker.Title")
    {
        _services = services;
        Port = FreePort().ToString(CultureInfo.InvariantCulture);
    }

    [ObservableProperty]
    public partial string Image { get; set; } = PostgresDocker.DefaultImage;

    [ObservableProperty]
    public partial string ContainerName { get; set; } = "dude-postgres";

    [ObservableProperty]
    public partial string Port { get; set; }

    [ObservableProperty]
    public partial string User { get; set; } = "postgres";

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Database { get; set; } = "postgres";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    public partial bool IsRunning { get; set; }

    public bool CanStart => !IsRunning;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial string Log { get; set; } = string.Empty;

    /// <summary>The data source added for the container, once it runs.</summary>
    [ObservableProperty]
    public partial DataSource? Created { get; set; }

    /// <summary>Raised when the server runs and its data source was added.</summary>
    public event EventHandler<DataSource>? Started;

    /// <summary>How long to wait for the server to accept connections.</summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(90);

    private bool Windows => _services.Platform.Os == OsFamily.Windows;

    /// <summary>Starts the container, waits for the server and adds the data source.</summary>
    [RelayCommand]
    public async Task Start()
    {
        if (IsRunning)
        {
            return;
        }

        if (!int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535 || Password.Length == 0
            || ContainerName.Trim().Length == 0)
        {
            (Status, StatusIsError) = (Loc.Instance["Docker.Missing"], true);
            return;
        }

        IsRunning = true;
        IsBusy = true;
        _log.Clear();
        Log = string.Empty;
        (Status, StatusIsError) = (Loc.Instance["Docker.Starting"], false);
        try
        {
            var run = PostgresDocker.Run(ContainerName, Image, port, User, Password, Database);
            Append("$ " + NativeTools.Render(run, new ToolLocation(), Windows));
            var code = await ProcessRunner.RunAsync(NativeTools.Plan(run, new ToolLocation(), Windows), Append).ConfigureAwait(true);
            if (code != 0)
            {
                throw new InvalidOperationException(Loc.Instance.Format("Docker.ExitCode", code));
            }

            Status = Loc.Instance["Docker.Waiting"];
            var source = new DataSource
            {
                Name = ContainerName.Trim(),
                Host = "localhost",
                Port = port,
                Database = Database,
                User = User,
                Tls = new TlsSettings { Mode = TlsMode.Disable },
                Comment = Loc.Instance.Format("Docker.Comment", Image.Trim()),
            };
            _services.SessionSecrets.Set(source.SecretKey, Password);
            var deadline = DateTime.UtcNow + ReadyTimeout;
            while (true)
            {
                var test = await _services.Connections.TestAsync(source with { PasswordStorage = PasswordStorage.UntilRestart }, null).ConfigureAwait(true);
                if (test.Succeeded)
                {
                    break;
                }

                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException(test.Summary);
                }

                await Task.Delay(500).ConfigureAwait(true);
            }

            Created = _services.DataSources.Save(source);
            _services.Secrets.Set(Created.SecretKey, Password);
            (Status, StatusIsError) = (Loc.Instance.Format("Docker.Ready", Created.Name), false);
            Started?.Invoke(this, Created);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (Loc.Instance.Format("Backup.Failed", e.Message), true);
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>Stops and removes the container (the data source stays, for a later start under the same name).</summary>
    [RelayCommand]
    public async Task Remove()
    {
        if (ContainerName.Trim().Length == 0)
        {
            (Status, StatusIsError) = (Loc.Instance["Docker.Missing"], true);
            return;
        }

        var remove = PostgresDocker.Remove(ContainerName);
        Append("$ " + NativeTools.Render(remove, new ToolLocation(), Windows));
        var code = await ProcessRunner.RunAsync(NativeTools.Plan(remove, new ToolLocation(), Windows), Append).ConfigureAwait(true);
        (Status, StatusIsError) = code == 0 ? (Loc.Instance["Docker.Removed"], false) : (Loc.Instance.Format("Docker.ExitCode", code), true);
    }

    private void Append(string line)
    {
        lock (_log)
        {
            _log.AppendLine(line);
        }

        Dispatcher.UIThread.Post(() =>
        {
            lock (_log)
            {
                Log = _log.ToString();
            }
        });
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
