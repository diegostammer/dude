using System.Text.Json;

namespace Dude.Core.Settings;

/// <summary>An open tab, enough to reopen it in the next session.</summary>
public sealed class DocumentSession
{
    /// <summary>Kind of document ("welcome", "settings", later "console", "table"...); the UI maps it to a view model.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Unique id of the tab.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Title the user gave the tab, or null for the default.</summary>
    public string? CustomTitle { get; set; }

    public bool Pinned { get; set; }

    /// <summary>Index of the tab group (split pane) the tab sits in.</summary>
    public int Group { get; set; }

    /// <summary>Document-specific state (open settings page, script file, cursor...).</summary>
    public Dictionary<string, string> State { get; set; } = [];
}

/// <summary>A tool window's place and visibility.</summary>
public sealed class ToolSession
{
    public string Id { get; set; } = string.Empty;

    public bool Visible { get; set; } = true;

    /// <summary>"left", "right" or "bottom".</summary>
    public string Side { get; set; } = "left";
}

/// <summary>One main window of the last session.</summary>
public sealed class WindowSession
{
    public double? X { get; set; }

    public double? Y { get; set; }

    public double? Width { get; set; }

    public double? Height { get; set; }

    public bool Maximized { get; set; }

    public List<DocumentSession> Documents { get; set; } = [];

    public string? ActiveDocument { get; set; }

    public List<ToolSession> Tools { get; set; } = [];

    /// <summary>Size of the left, right and bottom tool areas (0–1), by side.</summary>
    public Dictionary<string, double> SideProportions { get; set; } = [];

    /// <summary>Number of tab groups (1 = no split); groups after the first are split to the right.</summary>
    public int Groups { get; set; } = 1;
}

/// <summary>Everything needed to restore the windows and tabs of the last session.</summary>
public sealed class SessionState
{
    public List<WindowSession> Windows { get; set; } = [];
}

/// <summary>Reads and writes <see cref="SessionState"/>. A broken file simply gives an empty session.</summary>
public sealed class SessionStore(string file)
{
    public SessionState Load()
    {
        if (!File.Exists(file))
        {
            return new SessionState();
        }

        try
        {
            return JsonSerializer.Deserialize<SessionState>(File.ReadAllText(file), SettingsStore.JsonOptions) ?? new SessionState();
        }
        catch (JsonException)
        {
            return new SessionState();
        }
    }

    public void Save(SessionState state) => SettingsStore.WriteAtomically(file, JsonSerializer.Serialize(state, SettingsStore.JsonOptions));

    /// <summary>Forgets the saved layout (the <c>--reset-layout</c> option).</summary>
    public void Delete() => File.Delete(file);
}
