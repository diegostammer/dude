using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// Records what end-to-end tests operate through <see cref="User"/>: controls (by view, kind and accessible name),
/// commands run by user input, and settings changed by user input. scripts/e2e_coverage.py compares the record with
/// every interactive control in the views, every registered command and every settings path, so nothing a user can
/// operate is left without an end-to-end test.
/// </summary>
internal static class UiCoverage
{
    /// <summary>Folder the records are written to (one file per test process).</summary>
    public static readonly string Folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e", "interactions");

    /// <summary>Control kinds a user operates; the inventory script uses the same list.</summary>
    private static readonly string[] Kinds =
    [
        "MenuItem", "ComboBox", "AutoCompleteBox", "NumericUpDown", "ListBox", "TreeView", "DataGrid", "TextEditor",
        "Slider", "Expander", "TabItem", "CheckBox", "RadioButton", "ToggleButton", "Button", "TextBox",
    ];

    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly HashSet<string> Seen = new(StringComparer.Ordinal);

    static UiCoverage() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();

    public static void Record(string key)
    {
        lock (Seen)
        {
            Seen.Add(key);
        }
    }

    /// <summary>Records the control a user operated: the interactive control that owns what was hit.</summary>
    public static void RecordControl(Control? hit)
    {
        if (Owner(hit) is not { } control)
        {
            return;
        }

        Record($"control:{ViewOf(control)}/{KindOf(control)}/{NameOf(control)}");
    }

    /// <summary>The interactive control a click or key went to: template parts and item containers count as their owner.</summary>
    public static Control? Owner(Control? hit)
    {
        var control = hit?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => KindOf(c) is not null);
        if (control is null)
        {
            return null;
        }

        // A part of a control's template (a combo's arrow, a tree item's expander) belongs to that control.
        while (control.TemplatedParent is Control owner && KindOf(owner) is not null)
        {
            control = owner;
        }

        return control switch
        {
            ComboBoxItem item => ItemsControl.ItemsControlFromItemContainer(item) as Control ?? item,
            TreeViewItem item => item.FindAncestorOfType<TreeView>() ?? (Control)item,
            ListBoxItem item => ItemsControl.ItemsControlFromItemContainer(item) as Control ?? item,
            _ => control,
        };
    }

    public static string? KindOf(Control control)
    {
        if (control is TreeViewItem)
        {
            return "TreeView";
        }

        for (var type = control.GetType(); type is not null && type != typeof(Control); type = type.BaseType)
        {
            if (Array.IndexOf(Kinds, type.Name) >= 0)
            {
                // A check box or radio button is also a toggle button: report the most specific kind.
                return type.Name;
            }
        }

        return null;
    }

    /// <summary>The view (user control or window) a control belongs to, following menus to the control they open on.</summary>
    public static string ViewOf(Control control)
    {
        foreach (var node in control.GetSelfAndLogicalAncestors())
        {
            switch (node)
            {
                case UserControl or Window:
                    return node.GetType().Name;
                case ContextMenu { PlacementTarget: { } target }:
                    return ViewOf(target);
            }
        }

        return control.FindAncestorOfType<UserControl>()?.GetType().Name ?? control.FindAncestorOfType<Window>()?.GetType().Name ?? "?";
    }

    public static string NameOf(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name
        : control.Name is { Length: > 0 } id ? id
        : control switch
        {
            MenuItem { Header: string header } => header,
            ContentControl { Content: string text } => text,
            HeaderedContentControl { Header: string header } => header,
            _ => "*",
        };

    /// <summary>The settings as a JSON tree, for spotting which paths a user action changed.</summary>
    public static JsonNode Snapshot(AppSettings settings) => JsonSerializer.SerializeToNode(settings, SettingsJson)!;

    /// <summary>Records every settings path that differs between two snapshots ("a.b", lists as "a.b[]").</summary>
    public static void RecordSettingChanges(JsonNode? before, JsonNode? after, string path = "")
    {
        if (JsonNode.DeepEquals(before, after))
        {
            return;
        }

        if (before is JsonObject a && after is JsonObject b && !IsMap(path))
        {
            foreach (var key in a.Select(p => p.Key).Union(b.Select(p => p.Key)))
            {
                RecordSettingChanges(a[key], b[key], path.Length == 0 ? key : path + "." + key);
            }

            return;
        }

        Record("setting:" + (before is JsonArray || after is JsonArray ? path + "[]" : path));
    }

    /// <summary>Settings paths a user can change, with lists as "path[]" (the inventory side of the comparison).</summary>
    public static IEnumerable<string> SettingPaths(JsonNode? node, string path = "")
    {
        switch (node)
        {
            case JsonObject map when IsMap(path) || map.Count == 0:
                yield return path;
                break;
            case JsonObject map:
                foreach (var (key, child) in map)
                {
                    foreach (var leaf in SettingPaths(child, path.Length == 0 ? key : path + "." + key))
                    {
                        yield return leaf;
                    }
                }

                break;
            case JsonArray:
                yield return path + "[]";
                break;
            default:
                yield return path;
                break;
        }
    }

    /// <summary>Dictionaries keyed by user data (shortcut overrides, colours) count as one setting.</summary>
    private static bool IsMap(string path) => path.EndsWith("shortcuts", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("colors", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("advanced", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("extra", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("fileAssociations", StringComparison.OrdinalIgnoreCase);

    public static void Flush()
    {
        string[] keys;
        lock (Seen)
        {
            keys = [.. Seen.Order(StringComparer.Ordinal)];
        }

        if (keys.Length == 0)
        {
            return;
        }

        Directory.CreateDirectory(Folder);
        File.WriteAllLines(Path.Combine(Folder, $"{Environment.ProcessId}.txt"), keys);
    }
}
