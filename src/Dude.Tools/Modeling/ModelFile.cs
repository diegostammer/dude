using System.Text.Json;
using System.Text.Json.Serialization;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>Reads and writes model files (JSON, see docs/model-format.md) and copies models and their parts.</summary>
public static class ModelFile
{
    /// <summary>The extension of DUDE model files.</summary>
    public const string Extension = ".dudemodel";

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(DataModel model) => JsonSerializer.Serialize(model, Json);

    /// <summary>Reads a model; throws <see cref="InvalidDataException"/> when the text is not a model.</summary>
    public static DataModel Deserialize(string json)
    {
        try
        {
            var model = JsonSerializer.Deserialize<DataModel>(json, Json) ?? throw new InvalidDataException("The file holds no model.");
            if (model.FormatVersion > 1)
            {
                throw new InvalidDataException($"The model was written by a newer DUDE (format {model.FormatVersion}).");
            }

            return model;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    public static DataModel Load(string path) => Deserialize(File.ReadAllText(path));

    /// <summary>Writes the model next to the file first, then moves it over the file (a crash leaves the old file whole).</summary>
    public static void Save(DataModel model, string path)
    {
        var temporary = path + ".saving";
        File.WriteAllText(temporary, Serialize(model));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>A deep copy (a model, a table, a figure …).</summary>
    public static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
}

/// <summary>
/// Undo and redo for a model: snapshots of the model before each change, at most <see cref="Capacity"/> of them (the
/// oldest go first).
/// </summary>
public sealed class ModelHistory(int capacity)
{
    private readonly LinkedList<(string Label, string State)> _undo = new();
    private readonly Stack<(string Label, string State)> _redo = new();

    public int Capacity { get; set; } = Math.Max(1, capacity);

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public int Count => _undo.Count;

    /// <summary>What Undo takes back, or null.</summary>
    public string? UndoLabel => _undo.Last?.Value.Label;

    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().Label : null;

    /// <summary>Remembers the model as it is before a change called <paramref name="label"/>; clears what could be redone.</summary>
    public void Record(string label, DataModel before)
    {
        _undo.AddLast((label, ModelFile.Serialize(before)));
        while (_undo.Count > Capacity)
        {
            _undo.RemoveFirst();
        }

        _redo.Clear();
    }

    /// <summary>The model before the last change (the current one is kept for Redo), or null.</summary>
    public DataModel? Undo(DataModel current)
    {
        if (_undo.Last is not { } last)
        {
            return null;
        }

        _undo.RemoveLast();
        _redo.Push((last.Value.Label, ModelFile.Serialize(current)));
        return ModelFile.Deserialize(last.Value.State);
    }

    /// <summary>The model after the last undone change, or null.</summary>
    public DataModel? Redo(DataModel current)
    {
        if (_redo.Count == 0)
        {
            return null;
        }

        var (label, state) = _redo.Pop();
        _undo.AddLast((label, ModelFile.Serialize(current)));
        return ModelFile.Deserialize(state);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
