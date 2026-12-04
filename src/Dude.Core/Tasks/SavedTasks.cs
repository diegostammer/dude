using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dude.Core.Tasks;

/// <summary>A tool configuration saved under a name (a backup of a database with its options), to run again later.</summary>
public sealed record SavedTask
{
    /// <summary>What the task is ("backup", "restore", …).</summary>
    public required string Kind { get; init; }

    public required string Name { get; init; }

    /// <summary>The data source it works on, when it belongs to one.</summary>
    public Guid? DataSourceId { get; init; }

    /// <summary>The tool's options, by name.</summary>
    public Dictionary<string, string> State { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Saved tasks and the last-used options of each tool, in one JSON file. A missing or unreadable file starts empty.
/// </summary>
public sealed class SavedTaskStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _file;
    private readonly Lock _gate = new();
    private Document _document;

    public SavedTaskStore(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        _file = file;
        try
        {
            _document = File.Exists(file) ? JsonSerializer.Deserialize<Document>(File.ReadAllText(file), Json) ?? new Document() : new Document();
        }
        catch (JsonException)
        {
            _document = new Document();
        }
    }

    /// <summary>Raised after a task is saved or deleted.</summary>
    public event EventHandler? Changed;

    /// <summary>The saved tasks of a kind, by name.</summary>
    public IReadOnlyList<SavedTask> For(string kind)
    {
        lock (_gate)
        {
            return [.. _document.Tasks.Where(t => t.Kind == kind).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    /// <summary>Saves a task, replacing the one of the same kind and name.</summary>
    public void Save(SavedTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentException.ThrowIfNullOrWhiteSpace(task.Name);
        lock (_gate)
        {
            _document.Tasks.RemoveAll(t => t.Kind == task.Kind && t.Name == task.Name);
            _document.Tasks.Add(task);
            Write();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes a task; false when there was none of that kind and name.</summary>
    public bool Delete(string kind, string name)
    {
        bool removed;
        lock (_gate)
        {
            removed = _document.Tasks.RemoveAll(t => t.Kind == kind && t.Name == name) > 0;
            if (removed)
            {
                Write();
            }
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    /// <summary>The options a tool used last time (empty the first time).</summary>
    public IReadOnlyDictionary<string, string> Defaults(string kind)
    {
        lock (_gate)
        {
            return _document.Defaults.TryGetValue(kind, out var values) ? new Dictionary<string, string>(values, StringComparer.Ordinal) : new Dictionary<string, string>();
        }
    }

    /// <summary>Remembers options for the next time the tool opens.</summary>
    public void SetDefaults(string kind, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        lock (_gate)
        {
            _document.Defaults[kind] = new Dictionary<string, string>(values, StringComparer.Ordinal);
            Write();
        }
    }

    private void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_document, Json));
        File.Move(temp, _file, overwrite: true);
    }

    private sealed class Document
    {
        public List<SavedTask> Tasks { get; init; } = [];

        public Dictionary<string, Dictionary<string, string>> Defaults { get; init; } = new(StringComparer.Ordinal);
    }
}
