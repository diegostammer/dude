using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Core.Text;

namespace Dude.App.ViewModels;

/// <summary>
/// Base of every DUDE tab: a kind (used to reopen it next session), the object it shows, a title the
/// user can rename, pinning and a "running" indicator shown in the tab.
/// </summary>
public abstract partial class DudeDocument : Document
{
    /// <param name="titleKey">When set, the default title is this string table key and follows language changes.</param>
    protected DudeDocument(string kind, string id, string defaultTitle, string? titleKey = null)
    {
        Kind = kind;
        Id = id;
        DefaultTitle = defaultTitle;
        CanClose = true;
        CanFloat = false; // tabs leave for a window only when asked (Detach), not on a double click (Settings → Tabs decides)
        UpdateTitle();

        // A tab with unsaved changes shows a star.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsModified))
            {
                UpdateTitle();
            }
        };
        if (titleKey is not null)
        {
            Loc.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Loc.Language))
                {
                    SetDefaultTitle(Loc.Instance[titleKey]);
                }
            };
        }
    }

    /// <summary>Kind of document, as stored in the session file.</summary>
    public string Kind { get; }

    /// <summary>The object the tab shows (a file path, later a table); tabs with equal keys are the same object.</summary>
    public virtual string ObjectKey => Kind;

    public string DefaultTitle { get; private set; }

    [ObservableProperty]
    public partial string? CustomTitle { get; set; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    /// <summary>True while the tab runs something (a query, an import); the tab shows a marker.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    partial void OnCustomTitleChanged(string? value) => UpdateTitle();

    partial void OnIsPinnedChanged(bool value)
    {
        CanClose = !value;
        UpdateTitle();
    }

    partial void OnIsBusyChanged(bool value) => UpdateTitle();

    /// <summary>Changes the default title (after a language switch or a file rename).</summary>
    public void SetDefaultTitle(string title)
    {
        DefaultTitle = title;
        UpdateTitle();
    }

    /// <summary>Document-specific state saved in the session (open page, file path...).</summary>
    public virtual Dictionary<string, string> CaptureState() => [];

    public virtual void RestoreState(IReadOnlyDictionary<string, string> state)
    {
    }

    public DocumentSession ToSession(int group) => new()
    {
        Kind = Kind,
        Id = Id,
        CustomTitle = CustomTitle,
        Pinned = IsPinned,
        Group = group,
        State = CaptureState(),
    };

    /// <summary>Colour of the tab's marker (the connection's colour for consoles and table tabs); null for none.</summary>
    public virtual string? TabColor => null;

    /// <summary>Icon shown on the tab (the connection's icon for consoles and table tabs); null for none.</summary>
    public virtual string? TabIcon => null;

    public bool HasTabIcon => TabIcon is not null;

    /// <summary>Tells the tab its colour or icon changed.</summary>
    protected void NotifyTabLook()
    {
        OnPropertyChanged(nameof(TabColor));
        OnPropertyChanged(nameof(TabIcon));
        OnPropertyChanged(nameof(HasTabIcon));
    }

    /// <summary>
    /// Label of console and table tabs (Settings → Tabs): "{title}", "{connection}" and "{database}" are replaced.
    /// A tab the user renamed keeps its name.
    /// </summary>
    public static string LabelPattern { get; set; } = "{title}";

    /// <summary>Recomputes the tab title (after the label pattern changed).</summary>
    public void RefreshTitle() => UpdateTitle();

    private void UpdateTitle()
    {
        var title = string.IsNullOrWhiteSpace(CustomTitle) ? DefaultTitle : CustomTitle!;
        if (CustomTitle is null && this is IDataSourceDocument { Source: { } source })
        {
            title = LabelPattern.Replace("{title}", title, StringComparison.Ordinal)
                .Replace("{connection}", source.Name, StringComparison.Ordinal)
                .Replace("{database}", source.Database ?? string.Empty, StringComparison.Ordinal);
        }

        Title = (IsPinned ? "• " : string.Empty) + title + (IsModified ? " *" : string.Empty) + (IsBusy ? " …" : string.Empty);
    }
}

/// <summary>
/// A text file: opened from disk (dropped on the window or picked in the file chooser) or new. Files are read with
/// their byte-order mark, as UTF-8 when valid, else with the fallback encoding from the settings; new files use the
/// default encoding; saving writes the tab's encoding, with a byte-order mark when the settings ask for one.
/// </summary>
public sealed partial class FileDocumentViewModel : DudeDocument
{
    public const string KindName = "file";

    private readonly TextSettings _settings;
    private bool _loading;

    /// <param name="path">The file, or null for a new, unsaved file.</param>
    public FileDocumentViewModel(string id, string? path, TextSettings? settings = null)
        : base(KindName, id, path is null ? Loc.Instance["File.Untitled"] : System.IO.Path.GetFileName(path))
    {
        _settings = settings ?? new TextSettings();
        Path = path;
        if (path is null)
        {
            EncodingName = TextEncodings.Resolve(_settings.DefaultEncoding).WebName;
        }
        else
        {
            Load(null);
        }
    }

    /// <summary>Where the file lives; null until a new file is saved.</summary>
    public string? Path { get; private set; }

    public override string ObjectKey => "file:" + (Path ?? Id);

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    partial void OnTextChanged(string value)
    {
        if (!_loading)
        {
            IsModified = true;
        }
    }

    [ObservableProperty]
    public partial string EncodingName { get; set; } = "utf-8";

    /// <summary>Caret position in the text (the view follows it both ways).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaretLine), nameof(CaretColumn))]
    public partial int CaretIndex { get; set; }

    /// <summary>1-based line of the caret.</summary>
    public int CaretLine => Text[..Math.Min(CaretIndex, Text.Length)].Count(c => c == '\n') + 1;

    /// <summary>1-based column of the caret.</summary>
    public int CaretColumn => Math.Min(CaretIndex, Text.Length) - (Text.LastIndexOf('\n', Math.Max(0, Math.Min(CaretIndex, Text.Length) - 1)) + 1) + 1;

    /// <summary>Moves the caret to "line" or "line:column" (1-based, kept inside the text). False when the text is not a position.</summary>
    public bool GoTo(string position)
    {
        ArgumentNullException.ThrowIfNull(position);
        var parts = position.Split([':', ','], StringSplitOptions.TrimEntries);
        var column = 1;
        if (parts.Length > 2 || !int.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var line)
            || (parts.Length == 2 && !int.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out column)))
        {
            return false;
        }

        var lines = Text.Split('\n');
        line = Math.Clamp(line, 1, lines.Length);
        column = Math.Clamp(column, 1, lines[line - 1].TrimEnd('\r').Length + 1);
        CaretIndex = lines.Take(line - 1).Sum(l => l.Length + 1) + column - 1;
        return true;
    }

    [ObservableProperty]
    public partial string? Error { get; set; }

    public IReadOnlyList<EncodingOption> Encodings => TextEncodings.Available;

    /// <summary>
    /// The file's encoding. Choosing another one reopens a saved, unchanged file with it; for a new or changed file
    /// it is the encoding the next save writes.
    /// </summary>
    public EncodingOption? SelectedEncoding
    {
        get => Encodings.FirstOrDefault(e => e.Name == EncodingName);
        set
        {
            if (value is not null && value.Name != EncodingName)
            {
                if (Path is null || IsModified)
                {
                    EncodingName = value.Name;
                }
                else
                {
                    Load(value.Name);
                }

                OnPropertyChanged();
            }
        }
    }

    /// <summary>Reads the file; with an encoding name, decodes it that way ("reopen with encoding").</summary>
    public void Load(string? encodingName)
    {
        _loading = true;
        try
        {
            var bytes = File.ReadAllBytes(Path!);
            (Text, var encoding) = encodingName is null
                ? TextEncodings.Decode(bytes, _settings.FallbackEncoding)
                : (TextEncodings.Resolve(encodingName).GetString(bytes), TextEncodings.Resolve(encodingName));
            EncodingName = encoding.WebName;
            Error = null;
            IsModified = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or DecoderFallbackException)
        {
            Text = string.Empty;
            Error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Writes the text to the file in the tab's encoding. Returns false for a new file (it needs a path) or on failure.</summary>
    public bool Save()
    {
        if (Path is null)
        {
            return false;
        }

        try
        {
            TextEncodings.WriteAllText(Path, Text, EncodingName, _settings.WriteBom);
            IsModified = false;
            Error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            return false;
        }
    }

    /// <summary>Saves the text to another file, which the tab shows from then on.</summary>
    public bool SaveAs(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        SetDefaultTitle(System.IO.Path.GetFileName(Path));
        OnPropertyChanged(nameof(Path));
        return Save();
    }

    /// <summary>The data source the file runs on (attached from the file tab's toolbar).</summary>
    public SqlFileTarget Target { get; } = new();

    public override Dictionary<string, string> CaptureState()
    {
        Dictionary<string, string> state = Path is null
            ? new() { ["encoding"] = EncodingName }
            : new() { ["path"] = Path, ["encoding"] = EncodingName };
        Target.Capture(state);
        return state;
    }

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Target.Restore(state);
        if (Path is not null && state.TryGetValue("encoding", out var encoding) && encoding != EncodingName)
        {
            Load(encoding);
        }
    }
}

/// <summary>A tab working on one data source (console, table editor): it shows the data source's colour and icon.</summary>
public interface IDataSourceDocument
{
    DataSource Source { get; }

    /// <summary>Takes the saved data source again after it was edited (name, colour, icon, type).</summary>
    void SourceChanged(DataSource source);
}

/// <summary>How a data source looks everywhere: its colour and icon, falling back to its connection type's.</summary>
public static class DataSourceLook
{
    /// <summary>Names longer than this are shortened in tab titles (unless the user wants full names).</summary>
    public const int ShortTitleLength = 24;

    /// <summary>
    /// A data source's name in a tab title: variables filled in, the session template added, and shortened in the
    /// middle when long (the beginning and the end tell connections apart best) unless full names are on.
    /// </summary>
    public static string Title(AppServices services, DataSource source)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        var name = source.DisplayName;
        if (!services.Settings.Current.Tabs.FullDataSourceNames && name.Length > ShortTitleLength)
        {
            name = name[..((ShortTitleLength / 2) - 1)] + "…" + name[^((ShortTitleLength / 2) - 1)..];
        }

        return source.SessionTemplateName is { } template ? $"{name} ({template})" : name;
    }

    public static string Color(AppServices services, DataSource source) =>
        ConnectionTypes.ColorOf(source, services.DataSources.ConnectionTypes);

    public static string Icon(AppServices services, DataSource source) =>
        source.Icon ?? ConnectionTypes.Find(source.ConnectionType, services.DataSources.ConnectionTypes).Icon ?? "Database";
}
