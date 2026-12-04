using System.Text.Json;

namespace Dude.Core.Connections;

/// <summary>
/// Data source templates: connection settings without credentials, kept in a folder of the user's choice (one that a
/// cloud drive or a Git repository carries to the user's other machines), used to create new data sources.
/// </summary>
public sealed class DataSourceTemplates
{
    /// <summary>The file in the templates folder.</summary>
    public const string FileName = "dude-templates.json";

    private List<DataSource> _templates = [];

    /// <param name="folder">The folder that holds <see cref="FileName"/>.</param>
    public DataSourceTemplates(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Folder = folder;
        Reload();
    }

    public string Folder { get; }

    public string File => Path.Combine(Folder, FileName);

    public IReadOnlyList<DataSource> All => _templates;

    /// <summary>Raised after a template was saved or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>Reads the file again (another machine may have changed it).</summary>
    public void Reload() => _templates = System.IO.File.Exists(File)
        ? JsonSerializer.Deserialize<List<DataSource>>(System.IO.File.ReadAllText(File), DataSourceStore.Json) ?? []
        : [];

    /// <summary>
    /// Saves a data source's settings as a template named <paramref name="name"/> (replacing one of that name), without
    /// its user, password command, AWS access key, SSH users, host-key fingerprints and folder.
    /// </summary>
    public DataSource Save(DataSource source, string name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var template = source with
        {
            Id = _templates.FirstOrDefault(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id ?? Guid.NewGuid(),
            Name = name.Trim(),
            Folder = string.Empty,
            User = null,
            PasswordCommand = null,
            CredentialProfileId = null,
            NetworkProfileId = null,
            Cloud = source.Cloud with { AwsAccessKeyId = null },
            Ssh = source.Ssh with { Hops = [.. source.Ssh.Hops.Select(h => h with { User = null, HostKeyFingerprint = null })] },
            Tls = source.Tls with { ClientKeyPassword = null },
            Starred = false,
            Created = DateTimeOffset.UtcNow,
        };
        _templates.RemoveAll(t => t.Id == template.Id);
        _templates.Add(template);
        Write();
        return template;
    }

    public bool Remove(Guid id)
    {
        if (_templates.RemoveAll(t => t.Id == id) == 0)
        {
            return false;
        }

        Write();
        return true;
    }

    /// <summary>A new data source from a template: a new id, the given name, everything else as the template says.</summary>
    public static DataSource Create(DataSource template, string name)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template with { Id = Guid.NewGuid(), Name = name, Created = DateTimeOffset.UtcNow };
    }

    private void Write()
    {
        Directory.CreateDirectory(Folder);
        System.IO.File.WriteAllText(File + ".tmp", JsonSerializer.Serialize(_templates, DataSourceStore.Json));
        System.IO.File.Move(File + ".tmp", File, overwrite: true);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
