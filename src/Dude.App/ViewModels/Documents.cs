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

    /// <summary>A preview tab (its title in italics): the next object previewed replaces it.</summary>
    [ObservableProperty]
    public partial bool IsPreview { get; set; }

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

    /// <summary>What a big file shows of itself (its beginning) when it is bigger than the large-file limit.</summary>
    public const int PreviewBytes = 64 * 1024;

    private readonly TextSettings _initial;
    private bool _loading;

    /// <summary>The current text settings (they are replaced when saved); set by the window, else those given at creation.</summary>
    public Func<TextSettings>? SettingsSource { get; set; }

    private TextSettings TextSettings => SettingsSource?.Invoke() ?? _initial;
    private (DateTime Written, long Length) _stamp;

    /// <param name="path">The file, or null for a new, unsaved file.</param>
    public FileDocumentViewModel(string id, string? path, TextSettings? settings = null)
        : base(KindName, id, path is null ? Loc.Instance["File.Untitled"] : System.IO.Path.GetFileName(path))
    {
        _initial = settings ?? new TextSettings();
        Path = path;
        if (path is null)
        {
            EncodingName = TextEncodings.Resolve(TextSettings.DefaultEncoding).WebName;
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
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    public partial string Text { get; set; } = string.Empty;

    partial void OnTextChanged(string value)
    {
        if (!_loading)
        {
            IsModified = true;
            LastEdit = DateTime.UtcNow;
        }
    }

    /// <summary>When the text was last changed by typing (autosave waits for a pause).</summary>
    public DateTime LastEdit { get; private set; }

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

    // ---- Large files, front matter, EditorConfig ------------------------------------------------

    /// <summary>The file is bigger than the large-file limit: only its beginning is shown, read-only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsTruncated { get; private set; }

    public bool CanEdit => !IsTruncated;

    /// <summary>"Showing the first … of …" for a truncated file.</summary>
    public string TruncatedNotice => Loc.Instance.Format("File.Truncated", FilesToolViewModel.Size(PreviewBytes), FilesToolViewModel.Size(_stamp.Length));

    /// <summary>The header at the top of a SQL file (title, description, data source, run on open).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    public partial Core.Files.FrontMatter FrontMatter { get; private set; } = Core.Files.FrontMatter.Empty;

    public bool HasDescription => FrontMatter.Description is not null;

    /// <summary>The .editorconfig rules for the file (applied when saving).</summary>
    [ObservableProperty]
    public partial Core.Files.EditorConfigRules Rules { get; private set; } = Core.Files.EditorConfigRules.None;

    /// <summary>The whole file's text: the shown text, or for a truncated file the file on disk.</summary>
    public string FullText => IsTruncated && Path is not null ? TextEncodings.Decode(File.ReadAllBytes(Path), TextSettings.FallbackEncoding).Text : Text;

    /// <summary>Reads the file; with an encoding name, decodes it that way ("reopen with encoding").</summary>
    public void Load(string? encodingName)
    {
        _loading = true;
        try
        {
            var bytes = File.ReadAllBytes(Path!);
            var limit = Math.Max(1, TextSettings.LargeFileMegabytes) * 1024L * 1024L;
            IsTruncated = bytes.LongLength > limit;
            _stamp = Stamp(Path!);
            var shown = IsTruncated ? bytes[..PreviewBytes] : bytes;
            (Text, var encoding) = encodingName is null
                ? TextEncodings.Decode(shown, TextSettings.FallbackEncoding)
                : (TextEncodings.Resolve(encodingName).GetString(shown), TextEncodings.Resolve(encodingName));
            EncodingName = encoding.WebName;
            Error = null;
            IsModified = false;
            FrontMatter = Core.Files.FrontMatter.Parse(Text);
            Rules = TextSettings.UseEditorConfig ? Core.Files.EditorConfig.Resolve(Path!) : Core.Files.EditorConfigRules.None;
            LineBreak = Rules.EndOfLine is { } endOfLine ? endOfLine.ToUpperInvariant() : LineBreakOf(Text);
            SetDefaultTitle(FrontMatter.Title ?? System.IO.Path.GetFileName(Path!));
            OnPropertyChanged(nameof(TruncatedNotice));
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

    private static (DateTime, long) Stamp(string path) => File.Exists(path) ? (File.GetLastWriteTimeUtc(path), new FileInfo(path).Length) : default;

    /// <summary>The SQL dialect for formatting (the attached data source's, or the dialect for unattached files); set by the window.</summary>
    public Func<Dude.Sdk.Dialects.SqlDialect>? Dialect { get; set; }

    /// <summary>The PowerShell editor of a script (.ps1, .psm1, .psd1); null for other files. Set by the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlainText), nameof(PlainText))]
    public partial PowerShellScriptViewModel? PowerShell { get; set; }

    /// <summary>The file is edited as plain text (not as a PowerShell script).</summary>
    public bool IsPlainText => PowerShell is null;

    /// <summary>The tab for the plain text editor; null while the PowerShell editor has the text, so that only one editor is bound to it.</summary>
    public FileDocumentViewModel? PlainText => PowerShell is null ? this : null;

    /// <summary>A SQL file (or a new file).</summary>
    public bool IsSql => Path is null || (AssociationOf(Path) ?? (Path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ? FileEditorKind.Sql : FileEditorKind.Text)) == FileEditorKind.Sql;

    /// <summary>The editor the user chose for files with this one's extension (Settings › Files), or null.</summary>
    private FileEditorKind? AssociationOf(string path) => FileAssociations.For(TextSettings.FileAssociations, path);

    /// <summary>Writes the text to the file in the tab's encoding. Returns false for a new file (it needs a path) or on failure.</summary>
    public bool Save()
    {
        if (Path is null)
        {
            return false;
        }

        if (IsTruncated)
        {
            Error = Loc.Instance["File.TruncatedReadOnly"];
            return false;
        }

        var text = TextSettings.FormatSqlOnSave && IsSql && Dialect is { } dialect ? Dude.Sql.Formatting.SqlFormatter.Format(Text, dialect()) : Text;
        text = (Rules with { EndOfLine = LineBreak.ToLowerInvariant() }).Apply(text);
        if (text != Text)
        {
            _loading = true;
            Text = text;
            _loading = false;
        }

        try
        {
            TextEncodings.WriteAllText(Path, Text, EncodingName, TextSettings.WriteBom);
            _stamp = Stamp(Path);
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
        Rules = TextSettings.UseEditorConfig ? Core.Files.EditorConfig.Resolve(Path) : Core.Files.EditorConfigRules.None;
        return Save();
    }

    /// <summary>Formats the SQL text (with the attached data source's dialect, or the dialect for unattached files).</summary>
    [RelayCommand]
    public void Format()
    {
        if (Dialect is { } dialect && CanEdit)
        {
            Text = Dude.Sql.Formatting.SqlFormatter.Format(Text, dialect());
        }
    }

    // ---- Changes on disk, revert, rename -------------------------------------------------------

    /// <summary>Another program changed (or deleted) the file while it has unsaved changes here.</summary>
    [ObservableProperty]
    public partial bool DiskChanged { get; private set; }

    [ObservableProperty]
    public partial string? DiskMessage { get; private set; }

    /// <summary>A short note after the file was reloaded because another program changed it.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; }

    /// <summary>
    /// Looks at the file on disk: changed by another program, an unchanged tab reloads it (with a notice); a changed
    /// tab asks what to keep. True when something changed.
    /// </summary>
    public bool CheckDisk()
    {
        if (Path is null)
        {
            return false;
        }

        var stamp = Stamp(Path);
        if (stamp == _stamp)
        {
            return false;
        }

        _stamp = stamp;
        if (stamp != default && !IsModified)
        {
            Load(EncodingName);
            Notice = Loc.Instance["File.Reloaded"];
            return true;
        }

        DiskChanged = true;
        DiskMessage = Loc.Instance[stamp == default ? "File.DeletedOnDisk" : "File.ChangedOnDisk"];
        return true;
    }

    /// <summary>Takes the version on disk, dropping the changes made here.</summary>
    [RelayCommand]
    public void ReloadFromDisk()
    {
        DiskChanged = false;
        if (File.Exists(Path))
        {
            Load(EncodingName);
        }
    }

    /// <summary>Keeps the text shown here (the next save overwrites the file on disk).</summary>
    [RelayCommand]
    public void KeepMine() => DiskChanged = false;

    /// <summary>Asks a yes/no question (title, message); set by the window.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks for a text (title, suggestion); set by the window.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Raised after a rename (old path, new path), so the attached data source follows the file.</summary>
    public event EventHandler<(string From, string To)>? Renamed;

    /// <summary>Drops the unsaved changes and shows the file as it is on disk (after asking).</summary>
    [RelayCommand]
    public async Task Revert()
    {
        if (Path is null || !IsModified
            || (Confirm is { } ask && !await ask(Loc.Instance["File.Revert"], Loc.Instance.Format("File.RevertAsk", System.IO.Path.GetFileName(Path))).ConfigureAwait(true)))
        {
            return;
        }

        Load(EncodingName);
    }

    /// <summary>Renames the file on disk (in its folder); the tab follows it.</summary>
    [RelayCommand]
    public async Task Rename()
    {
        if (Path is null || AskText is null || await AskText(Loc.Instance["File.Rename"], System.IO.Path.GetFileName(Path)).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, System.IO.Path.GetFileName(name.Trim()));
        if (target == Path)
        {
            return;
        }

        if (File.Exists(target))
        {
            Error = Loc.Instance.Format("File.Exists", System.IO.Path.GetFileName(target));
            return;
        }

        File.Move(Path, target);
        var from = Path;
        Path = target;
        _stamp = Stamp(target);
        SetDefaultTitle(FrontMatter.Title ?? System.IO.Path.GetFileName(target));
        OnPropertyChanged(nameof(Path));
        Renamed?.Invoke(this, (from, target));
    }

    /// <summary>Exports files to a folder the user picks; set by the window.</summary>
    public Func<IReadOnlyList<string>, Task>? ExportFiles { get; set; }

    /// <summary>Exports the file (with the changes not saved yet) to a folder the user picks.</summary>
    [RelayCommand]
    public Task ExportToFolder() => Path is { } path && ExportFiles is { } export ? export([path]) : Task.CompletedTask;

    // ---- Markdown and reader mode -----------------------------------------------------------------

    /// <summary>A Markdown file: it shows a live preview beside the text.</summary>
    public bool IsMarkdown => Path is { } path
        && (AssociationOf(path) ?? (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase) ? FileEditorKind.Markdown : FileEditorKind.Text)) == FileEditorKind.Markdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPreview), nameof(EditorSpan))]
    public partial bool ShowPreview { get; set; } = true;

    public bool ShowsPreview => IsMarkdown && ShowPreview && !ReaderMode;

    /// <summary>Columns the editor spans: one beside the preview, all three without it.</summary>
    public int EditorSpan => ShowsPreview ? 1 : 3;

    /// <summary>Reader mode: the file shown for reading (Markdown rendered, other text wrapped in a larger font), without editing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPreview), nameof(IsEditing), nameof(EditorSpan))]
    public partial bool ReaderMode { get; set; }

    public bool IsEditing => !ReaderMode;

    /// <summary>The text the preview and reader mode render.</summary>
    public string PreviewText => Text;

    [RelayCommand]
    public void ToggleReaderMode() => ReaderMode = !ReaderMode;

    /// <summary>The selection in the text (the view follows it both ways).</summary>
    [ObservableProperty]
    public partial int SelectionStart { get; set; }

    [ObservableProperty]
    public partial int SelectionEnd { get; set; }

    /// <summary>Marks the selection as highlighted (==…==), or unmarks it, keeping it selected (the highlight shortcut).</summary>
    public void ToggleHighlight()
    {
        var start = Math.Min(SelectionStart, SelectionEnd);
        var (text, newStart, newLength) = Core.Files.Markdown.ToggleHighlight(Text, start, Math.Abs(SelectionEnd - SelectionStart));
        Text = text;
        SelectionStart = newStart;
        SelectionEnd = newStart + newLength;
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
        source.Icon ?? ConnectionTypes.Find(source.ConnectionType, services.DataSources.ConnectionTypes).Icon ?? CloudHosts.DefaultIcon(source);
}
