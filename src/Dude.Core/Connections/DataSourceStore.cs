using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dude.Core.Secrets;

namespace Dude.Core.Connections;

/// <summary>Where a data source is saved.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataSourceScope>))]
public enum DataSourceScope
{
    /// <summary>The user's own list, available in every workspace.</summary>
    Global,

    /// <summary>The workspace's list (.dude/data-sources.json), shareable through version control.</summary>
    Workspace,
}

/// <summary>Everything a data-source file holds.</summary>
public sealed record DataSourceDocument
{
    public int Version { get; init; } = 1;

    public List<DataSource> DataSources { get; init; } = [];

    /// <summary>Folders that exist even when empty ("/"-separated paths).</summary>
    public List<string> Folders { get; init; } = [];

    public List<NetworkProfile> NetworkProfiles { get; init; } = [];

    public List<CredentialProfile> CredentialProfiles { get; init; } = [];

    public List<ConnectionType> ConnectionTypes { get; init; } = [];

    /// <summary>Colours and icons of folders.</summary>
    public List<FolderStyle> FolderStyles { get; init; } = [];
}

/// <summary>How a folder of data sources looks: its colour and icon.</summary>
public sealed record FolderStyle(string Path)
{
    /// <summary>Colour (#RRGGBB) of the folder's icon; null uses the default.</summary>
    public string? Color { get; init; }

    /// <summary>Icon name; null shows a plain folder.</summary>
    public string? Icon { get; init; }
}

/// <summary>
/// The data sources of one scope, saved as JSON (never with secrets). Keeps their order, folders, shared network
/// and credential profiles, and custom connection types.
/// </summary>
public sealed class DataSourceStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The file a shared (team) folder keeps its data sources in.</summary>
    public const string SharedFileName = "dude-data-sources.json";

    private DataSourceDocument _document;
    private List<string> _linked = [];

    public DataSourceStore(string file, DataSourceScope scope = DataSourceScope.Global)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        File = file;
        Scope = scope;
        var bytes = System.IO.File.Exists(file) ? System.IO.File.ReadAllBytes(file) : null;
        if (bytes is not null && PasswordCipher.IsEncrypted(bytes))
        {
            // Encrypted with a password (see Protect): empty and read-only until Unlock.
            _locked = bytes;
            _document = new DataSourceDocument();
            return;
        }

        _document = Read(bytes is null ? null : Encoding.UTF8.GetString(bytes));
    }

    private static DataSourceDocument Read(string? json)
    {
        var document = json is null ? new DataSourceDocument() : JsonSerializer.Deserialize<DataSourceDocument>(json, Json) ?? new DataSourceDocument();
        for (var i = 0; i < document.DataSources.Count; i++)
        {
            document.DataSources[i] = Normalize(document.DataSources[i]);
        }

        return document;
    }

    // The encrypted file while it is locked, and the password once it is open (null: saved as plain JSON).
    private byte[]? _locked;
    private string? _password;

    /// <summary>The file is encrypted and no password was given yet: nothing is listed and nothing can change.</summary>
    public bool IsLocked => _locked is not null;

    /// <summary>The file is saved encrypted with a password.</summary>
    public bool IsEncrypted => IsLocked || _password is not null;

    /// <summary>Opens an encrypted file; false when the password is wrong.</summary>
    public bool Unlock(string password)
    {
        if (_locked is null)
        {
            return true;
        }

        try
        {
            var managed = _document.DataSources;
            _document = Read(Encoding.UTF8.GetString(PasswordCipher.Decrypt(_locked, password)));
            _document.DataSources.AddRange(managed);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }

        _locked = null;
        _password = password;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Saves the file encrypted with <paramref name="password"/> (Argon2id + AES-256-GCM), or as plain JSON again when
    /// it is null or empty. The password is asked when DUDE starts (see <see cref="Unlock"/>).
    /// </summary>
    public void Protect(string? password)
    {
        _password = string.IsNullOrEmpty(password) ? null : password;
        Commit();
    }

    /// <summary>Whether data sources may be added, changed or deleted (the administrator's policy); checked on every change.</summary>
    public Func<bool> EditingAllowed { get; set; } = () => true;

    /// <summary>
    /// Raised instead of a change that is not allowed: on a data source supplied by the administrator (the argument),
    /// or on anything while the administrator's policy forbids editing or the file is locked (null).
    /// </summary>
    public event EventHandler<DataSource?>? Refused;

    /// <summary>The user cannot change <paramref name="source"/>: it is the administrator's, or the policy forbids editing.</summary>
    public bool IsReadOnly(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Managed || IsLocked || !EditingAllowed();
    }

    /// <summary>True (after raising <see cref="Refused"/>) when the change may not happen.</summary>
    private bool Refuse(DataSource? source = null)
    {
        if (source is { Managed: true } || IsLocked || !EditingAllowed())
        {
            Refused?.Invoke(this, source is { Managed: true } ? source : null);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Adds the data sources an administrator supplies as <c>*.json</c> files (the format of data-sources.json) in
    /// <paramref name="folder"/>, replacing those added before. They are listed with the user's own but are never
    /// saved to the user's file and cannot be changed. Returns a message per file that could not be read.
    /// </summary>
    public IReadOnlyList<string> LoadProvisioned(string? folder)
    {
        _document.DataSources.RemoveAll(d => d.Managed);
        var problems = new List<string>();
        if (folder is null || !Directory.Exists(folder))
        {
            return problems;
        }

        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                foreach (var source in Read(System.IO.File.ReadAllText(path)).DataSources.Where(s => Find(s.Id) is null && s.Name.Trim().Length > 0))
                {
                    _document.DataSources.Add(source with { Managed = true });
                }
            }
            catch (JsonException e)
            {
                problems.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return problems;
    }

    public string File { get; }

    public DataSourceScope Scope { get; }

    public IReadOnlyList<DataSource> All => _document.DataSources;

    public IReadOnlyList<NetworkProfile> NetworkProfiles => _document.NetworkProfiles;

    public IReadOnlyList<CredentialProfile> CredentialProfiles => _document.CredentialProfiles;

    /// <summary>The custom types as stored (including markers of removed built-in ones).</summary>
    public IReadOnlyList<ConnectionType> ConnectionTypes => _document.ConnectionTypes;

    /// <summary>The types to offer: built-in ones the user kept (or edited), then the user's own.</summary>
    public IReadOnlyList<ConnectionType> AllConnectionTypes => Connections.ConnectionTypes.All(_document.ConnectionTypes);

    public IReadOnlyList<FolderStyle> FolderStyles => _document.FolderStyles;

    /// <summary>Shared folders (on a network drive or in a Git repository) whose data sources are listed too.</summary>
    public IReadOnlyList<string> LinkedFolders => _linked;

    /// <summary>Every folder: those holding data sources, their parents, and empty ones that were created.</summary>
    public IReadOnlyList<string> Folders => [.. _document.Folders
        .Concat(_linked.Select(SharedLabel))
        .Concat(_document.DataSources.Select(d => d.Folder))
        .Where(f => f.Length > 0)
        .SelectMany(Ancestors)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)];

    /// <summary>Raised after any change, with the store already saved.</summary>
    public event EventHandler? Changed;

    public DataSource? Find(Guid id) => _document.DataSources.FirstOrDefault(d => d.Id == id);

    public DataSource? FindByName(string name) => _document.DataSources.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? _document.DataSources.FirstOrDefault(d => string.Equals(d.Path, name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<DataSource> InFolder(string folder, bool recursive = false) => _document.DataSources.Where(d =>
        d.Folder == folder || (recursive && d.Folder.StartsWith(folder + "/", StringComparison.Ordinal)));

    /// <summary>Adds or replaces (by id) a data source.</summary>
    public DataSource Save(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Refuse(Find(source.Id) ?? source))
        {
            return Find(source.Id) ?? source;
        }

        ValidateName(source.Name);
        var index = _document.DataSources.FindIndex(d => d.Id == source.Id);
        var normalized = Normalize(source);
        normalized = normalized with { SharedFolder = SharedFolderOf(normalized.Folder) };
        if (index < 0)
        {
            _document.DataSources.Add(normalized);
        }
        else
        {
            _document.DataSources[index] = normalized;
        }

        Commit();
        return normalized;
    }

    public bool Remove(Guid id, ISecretStore? secrets = null)
    {
        var source = Find(id);
        if (source is null || Refuse(source))
        {
            return false;
        }

        _document.DataSources.Remove(source);
        if (secrets is not null)
        {
            ForgetSecrets(source, secrets);
        }

        Commit();
        return true;
    }

    /// <summary>Duplicates a data source, copying its saved passwords when <paramref name="secrets"/> is given.</summary>
    public DataSource Duplicate(Guid id, ISecretStore? secrets = null, string? name = null)
    {
        var original = Find(id) ?? throw new KeyNotFoundException($"No data source {id}.");
        if (Refuse())
        {
            return original;
        }

        var copy = original.Duplicate(name ?? UniqueName($"{original.Name} (copy)"));
        if (secrets is not null)
        {
            foreach (var (from, to) in original.SelfAndVariants().Zip(copy.SelfAndVariants()))
            {
                CopySecret(secrets, from.SecretKey, to.SecretKey);
                CopySecret(secrets, ConnectionManager.HttpTunnelTokenKey(from), ConnectionManager.HttpTunnelTokenKey(to));
                CopySecret(secrets, ConnectionManager.HttpTunnelPasswordKey(from), ConnectionManager.HttpTunnelPasswordKey(to));
                for (var i = 0; i < from.Ssh.Hops.Count; i++)
                {
                    CopySecret(secrets, from.SshSecretKey(i), to.SshSecretKey(i));
                }
            }
        }

        var index = _document.DataSources.IndexOf(original);
        _document.DataSources.Insert(index + 1, copy);
        Commit();
        return copy;
    }

    /// <summary>Applies <paramref name="change"/> to several data sources at once (bulk edit).</summary>
    public void Update(IEnumerable<Guid> ids, Func<DataSource, DataSource> change)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(change);
        var wanted = ids.ToHashSet();
        if (_document.DataSources.FirstOrDefault(d => wanted.Contains(d.Id) && IsReadOnly(d)) is { } refused)
        {
            Refuse(refused);
            wanted.RemoveWhere(id => Find(id) is { } d && IsReadOnly(d));
        }

        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            if (wanted.Contains(_document.DataSources[i].Id))
            {
                var updated = change(_document.DataSources[i]);
                ValidateName(updated.Name);
                _document.DataSources[i] = Normalize(updated with { Id = _document.DataSources[i].Id });
            }
        }

        Commit();
    }

    /// <summary>Moves a data source just before <paramref name="before"/> (or to the end when null) and into its folder.</summary>
    public void Move(Guid id, Guid? before, string? folder = null)
    {
        var source = Find(id) ?? throw new KeyNotFoundException($"No data source {id}.");
        if (Refuse(source))
        {
            return;
        }

        _document.DataSources.Remove(source);
        if (folder is not null)
        {
            source = source with { Folder = NormalizeFolder(folder) };
        }

        var index = before is null ? -1 : _document.DataSources.FindIndex(d => d.Id == before);
        _document.DataSources.Insert(index < 0 ? _document.DataSources.Count : index, source);
        Commit();
    }

    public void CreateFolder(string folder)
    {
        var normalized = NormalizeFolder(folder);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("A folder needs a name.", nameof(folder));
        }

        if (Refuse())
        {
            return;
        }

        if (!_document.Folders.Contains(normalized))
        {
            _document.Folders.Add(normalized);
        }

        Commit();
    }

    /// <summary>Renames a folder, moving its data sources and subfolders along.</summary>
    public void RenameFolder(string folder, string newPath)
    {
        var from = NormalizeFolder(folder);
        var to = NormalizeFolder(newPath);
        if (to.Length == 0)
        {
            throw new ArgumentException("A folder needs a name.", nameof(newPath));
        }

        if (to.StartsWith(from + "/", StringComparison.Ordinal))
        {
            throw new ArgumentException("A folder cannot move into itself.", nameof(newPath));
        }

        if (Refuse())
        {
            return;
        }

        string Rename(string path) => path == from ? to : path.StartsWith(from + "/", StringComparison.Ordinal) ? to + path[from.Length..] : path;
        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            var source = _document.DataSources[i];
            _document.DataSources[i] = source with { Folder = source.Managed ? source.Folder : Rename(source.Folder) };
        }

        for (var i = 0; i < _document.Folders.Count; i++)
        {
            _document.Folders[i] = Rename(_document.Folders[i]);
        }

        for (var i = 0; i < _document.FolderStyles.Count; i++)
        {
            _document.FolderStyles[i] = _document.FolderStyles[i] with { Path = Rename(_document.FolderStyles[i].Path) };
        }

        Commit();
    }

    /// <summary>Moves a folder (with everything in it) into <paramref name="parent"/> ("" for the top level).</summary>
    public void MoveFolder(string folder, string parent)
    {
        var from = NormalizeFolder(folder);
        var leaf = from[(from.LastIndexOf('/') + 1)..];
        var into = NormalizeFolder(parent);
        RenameFolder(from, into.Length == 0 ? leaf : into + "/" + leaf);
    }

    /// <summary>The colour and icon of a folder (a plain style when none was set).</summary>
    public FolderStyle FolderStyleOf(string folder)
    {
        var path = NormalizeFolder(folder);
        return _document.FolderStyles.Find(f => f.Path == path) ?? new FolderStyle(path);
    }

    /// <summary>The colour a folder shows: its own, else its nearest parent's (subfolders inherit), else null.</summary>
    public string? FolderColorOf(string folder)
    {
        for (var path = NormalizeFolder(folder); path.Length > 0; path = path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : string.Empty)
        {
            if (FolderStyleOf(path).Color is { } color)
            {
                return color;
            }
        }

        return null;
    }

    /// <summary>Sets a folder's colour and icon (creating the folder when needed); nulls restore the plain look.</summary>
    public void SetFolderStyle(string folder, string? color, string? icon)
    {
        var path = NormalizeFolder(folder);
        if (path.Length == 0)
        {
            throw new ArgumentException("A folder needs a name.", nameof(folder));
        }

        if (Refuse())
        {
            return;
        }

        _document.FolderStyles.RemoveAll(f => f.Path == path);
        if (!string.IsNullOrWhiteSpace(color) || !string.IsNullOrWhiteSpace(icon))
        {
            _document.FolderStyles.Add(new FolderStyle(path) { Color = Blank(color), Icon = Blank(icon) });
        }

        if (!Folders.Contains(path))
        {
            _document.Folders.Add(path);
        }

        Commit();
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Deletes a folder; what it holds (data sources and subfolders, with their looks) moves up one level.</summary>
    public void DeleteFolder(string folder)
    {
        var path = NormalizeFolder(folder);
        var parent = path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : string.Empty;
        string Up(string current) => current == path
            ? parent
            : current.StartsWith(path + "/", StringComparison.Ordinal)
                ? (parent.Length == 0 ? current[(path.Length + 1)..] : parent + current[path.Length..])
                : current;
        if (Refuse())
        {
            return;
        }

        _document.Folders.RemoveAll(f => f == path);
        _document.FolderStyles.RemoveAll(f => f.Path == path);
        for (var i = 0; i < _document.Folders.Count; i++)
        {
            _document.Folders[i] = Up(_document.Folders[i]);
        }

        _document.Folders.RemoveAll(f => f.Length == 0);
        for (var i = 0; i < _document.FolderStyles.Count; i++)
        {
            _document.FolderStyles[i] = _document.FolderStyles[i] with { Path = Up(_document.FolderStyles[i].Path) };
        }

        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            var source = _document.DataSources[i];
            _document.DataSources[i] = source with { Folder = source.Managed ? source.Folder : Up(source.Folder) };
        }

        Commit();
    }

    public NetworkProfile SaveNetworkProfile(NetworkProfile profile) => SaveProfile(_document.NetworkProfiles, profile, p => p.Id);

    public CredentialProfile SaveCredentialProfile(CredentialProfile profile) => SaveProfile(_document.CredentialProfiles, profile, p => p.Id);

    /// <summary>Deletes a network profile; data sources that used it keep a copy of its SSH, proxy and tunnel settings.</summary>
    public bool RemoveNetworkProfile(Guid id)
    {
        if (NetworkProfile(id) is not { } profile || Refuse())
        {
            return false;
        }

        _document.NetworkProfiles.Remove(profile);
        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            if (_document.DataSources[i].NetworkProfileId == id)
            {
                _document.DataSources[i] = _document.DataSources[i] with { NetworkProfileId = null, Ssh = profile.Ssh, Proxy = profile.Proxy, Tunnel = profile.Tunnel };
            }
        }

        Commit();
        return true;
    }

    /// <summary>Deletes a credential profile; data sources that used it keep its user and password source.</summary>
    public bool RemoveCredentialProfile(Guid id)
    {
        if (CredentialProfile(id) is not { } profile || Refuse())
        {
            return false;
        }

        _document.CredentialProfiles.Remove(profile);
        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            var source = _document.DataSources[i];
            if (source.CredentialProfileId == id)
            {
                _document.DataSources[i] = source with { CredentialProfileId = null, User = profile.User ?? source.User, PasswordSource = profile.PasswordSource };
            }
        }

        Commit();
        return true;
    }

    /// <summary>
    /// Adds or replaces a connection type. With <paramref name="previousName"/> it is a rename: data sources of the
    /// old type move to the new name (and a renamed built-in type stays hidden under its old name).
    /// </summary>
    public ConnectionType SaveConnectionType(ConnectionType type, string? previousName = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (string.IsNullOrWhiteSpace(type.Name))
        {
            throw new ArgumentException("A connection type needs a name.", nameof(type));
        }

        type = type with { Name = type.Name.Trim(), Removed = false };
        if (Refuse())
        {
            return type;
        }

        var renamed = previousName is not null && !string.Equals(previousName, type.Name, StringComparison.OrdinalIgnoreCase);
        if (renamed && AllConnectionTypes.Any(t => string.Equals(t.Name, type.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"A connection type named {type.Name} already exists.", nameof(type));
        }

        // Keep the type's place in the list (a rename or an edit does not move it to the end).
        var types = _document.ConnectionTypes;
        var place = types.FindIndex(t => string.Equals(t.Name, previousName ?? type.Name, StringComparison.OrdinalIgnoreCase) && !t.Removed);
        if (place < 0)
        {
            types.RemoveAll(t => string.Equals(t.Name, type.Name, StringComparison.OrdinalIgnoreCase));
            types.Add(type);
        }
        else
        {
            types[place] = type;
            for (var i = types.Count - 1; i >= 0; i--)
            {
                if (i != place && string.Equals(types[i].Name, type.Name, StringComparison.OrdinalIgnoreCase))
                {
                    types.RemoveAt(i);
                }
            }
        }

        if (renamed)
        {
            ForgetType(previousName!);
            Retype(previousName!, type.Name);
        }

        Commit();
        return type;
    }

    /// <summary>Removes a connection type; its data sources take <paramref name="replacement"/> instead.</summary>
    public void RemoveConnectionType(string name, string replacement)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(replacement);
        if (Refuse())
        {
            return;
        }

        ForgetType(name);
        Retype(name, replacement.Trim());
        Commit();
    }

    /// <summary>Drops a custom type, or hides a built-in one.</summary>
    private void ForgetType(string name)
    {
        _document.ConnectionTypes.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (Connections.ConnectionTypes.IsBuiltIn(name))
        {
            _document.ConnectionTypes.Add(Connections.ConnectionTypes.Find(name) with { Removed = true });
        }
    }

    private void Retype(string from, string to)
    {
        for (var i = 0; i < _document.DataSources.Count; i++)
        {
            if (string.Equals(_document.DataSources[i].ConnectionType, from, StringComparison.OrdinalIgnoreCase))
            {
                _document.DataSources[i] = _document.DataSources[i] with { ConnectionType = to };
            }
        }
    }

    public NetworkProfile? NetworkProfile(Guid? id) => id is null ? null : _document.NetworkProfiles.FirstOrDefault(p => p.Id == id);

    public CredentialProfile? CredentialProfile(Guid? id) => id is null ? null : _document.CredentialProfiles.FirstOrDefault(p => p.Id == id);

    /// <summary>Data sources whose name, folder, host, database, user, comment or tags contain <paramref name="text"/>.</summary>
    public IEnumerable<DataSource> Search(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return _document.DataSources.Where(d =>
            new[] { d.Name, d.Folder, d.Host, d.Database, d.User, d.Comment }.Concat(d.Tags)
                .Any(field => field?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
    }

    /// <summary>Serializes data sources for the clipboard (no secrets).</summary>
    public string ExportText(IEnumerable<Guid> ids)
    {
        var wanted = ids.ToHashSet();
        return JsonSerializer.Serialize(new DataSourceDocument { DataSources = [.. _document.DataSources.Where(d => wanted.Contains(d.Id))] }, Json);
    }

    /// <summary>Adds data sources from clipboard text or an exported file, with new ids and unique names.</summary>
    public IReadOnlyList<DataSource> ImportText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        DataSourceDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<DataSourceDocument>(text, Json);
        }
        catch (JsonException e)
        {
            throw new FormatException("The text is not a DUDE data-source export.", e);
        }

        return ImportDocument(document ?? new DataSourceDocument(), null, null);
    }

    /// <summary>
    /// Writes a ZIP with the selected data sources (and their profiles). With <paramref name="password"/>, saved
    /// passwords from <paramref name="secrets"/> go in too, encrypted with it.
    /// </summary>
    public void ExportZip(string path, IEnumerable<Guid>? ids = null, ISecretStore? secrets = null, string? password = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var wanted = ids?.ToHashSet();
        var sources = _document.DataSources.Where(d => wanted is null || wanted.Contains(d.Id)).ToList();
        var profileIds = sources.Select(s => s.NetworkProfileId).Concat(sources.Select(s => s.CredentialProfileId)).OfType<Guid>().ToHashSet();
        var document = new DataSourceDocument
        {
            DataSources = sources,
            Folders = [.. _document.Folders],
            NetworkProfiles = [.. _document.NetworkProfiles.Where(p => profileIds.Contains(p.Id))],
            CredentialProfiles = [.. _document.CredentialProfiles.Where(p => profileIds.Contains(p.Id))],
            ConnectionTypes = [.. _document.ConnectionTypes],
            FolderStyles = [.. _document.FolderStyles],
        };
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("data-sources.json").Open(), Encoding.UTF8))
        {
            writer.Write(JsonSerializer.Serialize(document, Json));
        }

        if (secrets is null || string.IsNullOrEmpty(password))
        {
            return;
        }

        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            foreach (var key in source.SelfAndVariants().SelectMany(v => new[] { v.SecretKey }.Concat(v.Ssh.Hops.Select((_, i) => v.SshSecretKey(i)))))
            {
                if (secrets.Get(key) is { } secret)
                {
                    saved[key] = secret;
                }
            }
        }

        using var stream = zip.CreateEntry("secrets.bin").Open();
        stream.Write(PasswordCipher.Encrypt(JsonSerializer.SerializeToUtf8Bytes(saved, Json), password));
    }

    /// <summary>Imports a ZIP made by <see cref="ExportZip"/>; encrypted passwords are restored when <paramref name="password"/> is given.</summary>
    public IReadOnlyList<DataSource> ImportZip(string path, ISecretStore? secrets = null, string? password = null)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("data-sources.json") ?? throw new FormatException("Not a DUDE data-source export: data-sources.json is missing.");
        DataSourceDocument document;
        using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
        {
            document = JsonSerializer.Deserialize<DataSourceDocument>(reader.ReadToEnd(), Json) ?? new DataSourceDocument();
        }

        Dictionary<string, string>? saved = null;
        if (secrets is not null && !string.IsNullOrEmpty(password) && zip.GetEntry("secrets.bin") is { } secretEntry)
        {
            using var buffer = new MemoryStream();
            using (var stream = secretEntry.Open())
            {
                stream.CopyTo(buffer);
            }

            saved = JsonSerializer.Deserialize<Dictionary<string, string>>(PasswordCipher.Decrypt(buffer.ToArray(), password), Json);
        }

        return ImportDocument(document, secrets, saved);
    }

    private List<DataSource> ImportDocument(DataSourceDocument document, ISecretStore? secrets, Dictionary<string, string>? saved)
    {
        if (Refuse())
        {
            return [];
        }

        var profileMap = new Dictionary<Guid, Guid>();
        foreach (var profile in document.NetworkProfiles)
        {
            var copy = profile with { Id = Guid.NewGuid() };
            profileMap[profile.Id] = copy.Id;
            _document.NetworkProfiles.Add(copy);
        }

        foreach (var profile in document.CredentialProfiles)
        {
            var copy = profile with { Id = Guid.NewGuid() };
            profileMap[profile.Id] = copy.Id;
            _document.CredentialProfiles.Add(copy);
        }

        foreach (var type in document.ConnectionTypes.Where(t => !_document.ConnectionTypes.Any(e => string.Equals(e.Name, t.Name, StringComparison.OrdinalIgnoreCase))))
        {
            _document.ConnectionTypes.Add(type);
        }

        foreach (var folder in document.Folders.Where(f => !_document.Folders.Contains(f)))
        {
            _document.Folders.Add(folder);
        }

        foreach (var style in document.FolderStyles.Where(f => !_document.FolderStyles.Exists(e => e.Path == f.Path)))
        {
            _document.FolderStyles.Add(style);
        }

        var added = new List<DataSource>();
        foreach (var source in document.DataSources)
        {
            var copy = Normalize(source) with
            {
                Id = Guid.NewGuid(),
                Name = UniqueName(source.Name),
                NetworkProfileId = source.NetworkProfileId is { } n && profileMap.TryGetValue(n, out var nn) ? nn : source.NetworkProfileId,
                CredentialProfileId = source.CredentialProfileId is { } c && profileMap.TryGetValue(c, out var cc) ? cc : source.CredentialProfileId,
            };
            if (secrets is not null && saved is not null)
            {
                foreach (var (from, to) in source.SelfAndVariants().Zip(copy.SelfAndVariants()))
                {
                    RestoreSecret(secrets, saved, from.SecretKey, to.SecretKey);
                    for (var i = 0; i < from.Ssh.Hops.Count; i++)
                    {
                        RestoreSecret(secrets, saved, from.SshSecretKey(i), to.SshSecretKey(i));
                    }
                }
            }

            _document.DataSources.Add(copy);
            added.Add(copy);
        }

        Commit();
        return added;
    }

    /// <summary>A name not used yet: <paramref name="name"/>, or "name (2)", "name (3)", …</summary>
    public string UniqueName(string name)
    {
        var candidate = name;
        for (var i = 2; _document.DataSources.Any(d => string.Equals(d.Name, candidate, StringComparison.OrdinalIgnoreCase)); i++)
        {
            candidate = $"{name} ({i})";
        }

        return candidate;
    }

    public static void ForgetSecrets(DataSource source, ISecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var each in source.SelfAndVariants())
        {
            secrets.Delete(each.SecretKey);
            secrets.Delete(ConnectionManager.HttpTunnelTokenKey(each));
            secrets.Delete(ConnectionManager.HttpTunnelPasswordKey(each));
            for (var i = 0; i < each.Ssh.Hops.Count; i++)
            {
                secrets.Delete(each.SshSecretKey(i));
            }
        }
    }

    /// <summary>"a//b/ " → "a/b"; backslashes count as separators.</summary>
    public static string NormalizeFolder(string? folder) =>
        string.Join('/', (folder ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>A tidy folder path and case-insensitive properties (JSON deserialization drops the comparer).</summary>
    private static DataSource Normalize(DataSource source) => source with
    {
        Folder = NormalizeFolder(source.Folder),
        Properties = new Dictionary<string, string>(source.Properties, StringComparer.OrdinalIgnoreCase),
    };

    private static IEnumerable<string> Ancestors(string folder)
    {
        var parts = folder.Split('/');
        for (var i = 1; i <= parts.Length; i++)
        {
            yield return string.Join('/', parts.Take(i));
        }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A data source needs a name.", nameof(name));
        }
    }

    private static void CopySecret(ISecretStore secrets, string from, string to)
    {
        if (secrets.Get(from) is { } secret)
        {
            secrets.Set(to, secret);
        }
    }

    private static void RestoreSecret(ISecretStore secrets, Dictionary<string, string> saved, string from, string to)
    {
        if (saved.TryGetValue(from, out var secret))
        {
            secrets.Set(to, secret);
        }
    }

    private T SaveProfile<T>(List<T> list, T profile, Func<T, Guid> id)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Refuse())
        {
            return profile;
        }

        var index = list.FindIndex(p => id(p) == id(profile));
        if (index < 0)
        {
            list.Add(profile);
        }
        else
        {
            list[index] = profile;
        }

        Commit();
        return profile;
    }

    /// <summary>
    /// Lists the data sources of shared folders too (each folder's <see cref="SharedFileName"/>, under a folder named
    /// after it); folders no longer given are dropped. Changes to their data sources are written back to the shared
    /// file; passwords stay in each user's own secret store.
    /// </summary>
    public void Link(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var wanted = folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.Ordinal).ToList();
        _document.DataSources.RemoveAll(d => SharedFolderOf(d.Folder) is { } folder && !wanted.Contains(folder, StringComparer.Ordinal));
        foreach (var folder in wanted.Where(f => !_linked.Contains(f, StringComparer.Ordinal)))
        {
            var file = Path.Combine(folder, SharedFileName);
            var shared = System.IO.File.Exists(file)
                ? JsonSerializer.Deserialize<DataSourceDocument>(System.IO.File.ReadAllText(file), Json) ?? new DataSourceDocument()
                : new DataSourceDocument();
            foreach (var source in shared.DataSources.Where(s => Find(s.Id) is null))
            {
                _document.DataSources.Add(Normalize(source with { SharedFolder = folder, Folder = SharedLabel(folder) + "/" + source.Folder }));
            }
        }

        _linked = wanted;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The shared folder that an explorer folder path lies in, or null for the user's own list.</summary>
    public string? SharedFolderOf(string folder) =>
        _linked.FirstOrDefault(f => folder == SharedLabel(f) || folder.StartsWith(SharedLabel(f) + "/", StringComparison.Ordinal));

    /// <summary>The explorer folder a shared folder's data sources are listed in: its name, with "(shared)".</summary>
    public static string SharedLabel(string folder) => $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))} (shared)";

    private void Commit()
    {
        if (IsLocked)
        {
            throw new InvalidOperationException("The data sources are encrypted and not unlocked yet.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
        var temp = File + ".tmp";

        // Data sources of shared folders live in their folder's file; the administrator's are never written here.
        var json = JsonSerializer.Serialize(_document with { DataSources = [.. _document.DataSources.Where(d => !d.Managed && SharedFolderOf(d.Folder) is null)] }, Json);
        if (_password is null)
        {
            System.IO.File.WriteAllText(temp, json);
        }
        else
        {
            System.IO.File.WriteAllBytes(temp, PasswordCipher.Encrypt(Encoding.UTF8.GetBytes(json), _password));
        }

        System.IO.File.Move(temp, File, overwrite: true);
        foreach (var folder in _linked)
        {
            var label = SharedLabel(folder);
            var sources = _document.DataSources.Where(d => SharedFolderOf(d.Folder) == folder)
                .Select(d => d with { Folder = d.Folder == label ? string.Empty : d.Folder[(label.Length + 1)..] })
                .ToList();
            Directory.CreateDirectory(folder);
            var sharedFile = Path.Combine(folder, SharedFileName);
            System.IO.File.WriteAllText(sharedFile + ".tmp", JsonSerializer.Serialize(new DataSourceDocument { DataSources = sources }, Json));
            System.IO.File.Move(sharedFile + ".tmp", sharedFile, overwrite: true);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
