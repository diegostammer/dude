using System.Text.Json;
using Dude.Core.Settings;

namespace Dude.Core.Text;

/// <summary>An unsaved text kept for recovery: the tab it came from, its file (null for a new file), encoding and text.</summary>
public sealed record RecoveredText(string Id, string? Path, string Encoding, string Text);

/// <summary>
/// Copies of unsaved texts, written every few seconds, so they can be recovered after DUDE stopped without saving
/// them (a crash, a power cut). One JSON file per tab in the recovery folder.
/// </summary>
public sealed class RecoveryStore(string directory)
{
    public string Directory => directory;

    public void Save(RecoveredText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        System.IO.Directory.CreateDirectory(directory);
        SettingsStore.WriteAtomically(FileOf(text.Id), JsonSerializer.Serialize(text, SettingsStore.JsonOptions));
    }

    public void Delete(string id)
    {
        if (File.Exists(FileOf(id)))
        {
            File.Delete(FileOf(id));
        }
    }

    /// <summary>Every readable recovered text; unreadable files are skipped.</summary>
    public IReadOnlyList<RecoveredText> Load()
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }

        var texts = new List<RecoveredText>();
        foreach (var file in System.IO.Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                if (JsonSerializer.Deserialize<RecoveredText>(File.ReadAllText(file), SettingsStore.JsonOptions) is { } text)
                {
                    texts.Add(text);
                }
            }
            catch (JsonException)
            {
                // a half-written or foreign file: nothing to recover from it
            }
        }

        return texts;
    }

    public void Clear()
    {
        foreach (var text in Load())
        {
            Delete(text.Id);
        }
    }

    private string FileOf(string id) => Path.Combine(directory, string.Concat(id.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + ".json");
}
