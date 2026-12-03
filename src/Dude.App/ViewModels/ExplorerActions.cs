using System.IO.Compression;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>DDL shown in a read-only tab: the data source it came from, a title and the text.</summary>
public sealed record DefinitionRequest(DataSource Source, string Title, string Text);

/// <summary>Which live monitor of a server to open.</summary>
public enum MonitorKind
{
    /// <summary>Sessions with their blocking chains, and locks.</summary>
    Sessions,

    /// <summary>Counters and charts of the server.</summary>
    Dashboard,
}

/// <summary>A file the explorer asks for (export or import of data sources).</summary>
public sealed record FileRequest(string Title, bool Save, string SuggestedName);

/// <summary>A choice in a sub-menu (a connection type for the selected data sources).</summary>
public sealed record MenuChoice(string Title, System.Windows.Input.ICommand Command, string Parameter);

/// <summary>Object actions (DDL, refresh one object, copy names) and data source actions (bulk edit, export, favourites, monitors).</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>A schema name no server has, to load only database- and server-level objects.</summary>
    private const string NoSchema = "\u0001dude-no-schema";

    /// <summary>Kinds that live inside a table or foreign server: refreshing one refreshes its owner.</summary>
    private static readonly HashSet<ObjectKind> SubObjects =
    [
        ObjectKind.Column, ObjectKind.Index, ObjectKind.PrimaryKey, ObjectKind.ForeignKey, ObjectKind.UniqueKey, ObjectKind.CheckConstraint,
        ObjectKind.ExclusionConstraint, ObjectKind.Trigger, ObjectKind.Rule, ObjectKind.Policy, ObjectKind.UserMapping,
    ];

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Raised to show DDL in a read-only tab.</summary>
    public event EventHandler<DefinitionRequest>? DefinitionRequested;

    /// <summary>Raised to open the sessions or dashboard of a data source.</summary>
    public event EventHandler<(DataSource Source, MonitorKind Kind)>? MonitorRequested;

    /// <summary>Reads the clipboard's text (set by the view); null when it cannot.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }

    /// <summary>Asks for a file to write or read (set by the view: the platform's file chooser); null when cancelled.</summary>
    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    /// <summary>Asks for a password (masked); null when cancelled.</summary>
    public Func<string, Task<string?>>? AskSecret { get; set; }

    /// <summary>Some selected data sources are not starred yet (the menu offers to star them).</summary>
    public bool CanStar => SelectedSourceNodes.Count > 0 && !IsStarredSelected;

    /// <summary>Connection types for the "Connection type" sub-menu of the selected data sources.</summary>
    public IReadOnlyList<MenuChoice> ConnectionTypeChoices =>
        [.. Services.DataSources.AllConnectionTypes.Select(t => new MenuChoice(t.Name, SetConnectionTypeCommand, t.Name))];

    private void Notify(string title, string message, NotificationSeverity severity = NotificationSeverity.Info) =>
        Services.Notifications.Post(title, message, severity, "explorer");

    // ---- Objects ------------------------------------------------------------------------------

    /// <summary>The selected object or database with what is needed to ask its server about it.</summary>
    private (DataSourceNode Source, string? Database, DbObject Model)? SelectedObject => Selected switch
    {
        ObjectNode o => (o.Source, o.Database, o.Model),
        DatabaseNode d => (d.Source, d.Database, d.Info),
        _ => null,
    };

    /// <summary>The server's DDL of the selected object, or null (with a notification) when there is none.</summary>
    private async Task<string?> DefinitionAsync()
    {
        if (SelectedObject is not { } target)
        {
            return null;
        }

        var title = Loc.Instance["Explorer.ShowDdl"];
        try
        {
            var connection = await MetadataConnectionAsync(target.Source.Source, target.Database).ConfigureAwait(true);
            if (await ((ISchemaInspector)connection.Session).GetDefinitionAsync(target.Model).ConfigureAwait(true) is { } ddl)
            {
                return ddl;
            }

            Notify(title, Loc.Instance.Format("Explorer.NoDdl", target.Model.Name));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }

        return null;
    }

    /// <summary>Opens the selected object's DDL in a read-only tab.</summary>
    [RelayCommand]
    public async Task ShowDefinition()
    {
        if (SelectedObject is { } target && await DefinitionAsync().ConfigureAwait(true) is { } ddl)
        {
            DefinitionRequested?.Invoke(this, new DefinitionRequest(target.Source.Source, target.Model.Name, ddl));
        }
    }

    /// <summary>Copies the selected object's DDL to the clipboard.</summary>
    [RelayCommand]
    public async Task CopyDefinition()
    {
        if (await DefinitionAsync().ConfigureAwait(true) is { } ddl)
        {
            CopyRequested?.Invoke(this, ddl);
        }
    }

    /// <summary>Copies the qualified name of the selected object (schema.table).</summary>
    [RelayCommand]
    public void CopyReference()
    {
        if (SelectedReference is { } reference)
        {
            CopyRequested?.Invoke(this, reference);
        }
    }

    /// <summary>Copies the plain name of the selected object, database or data source.</summary>
    [RelayCommand]
    public void CopyName()
    {
        if (CanCopyName)
        {
            CopyRequested?.Invoke(this, Selected!.Label);
        }
    }

    /// <summary>
    /// Reloads only the selected object (a table with its columns and keys, a routine, a schema, a role) without
    /// reloading the whole data source; a column or key refreshes its table. A database reloads its schemas.
    /// </summary>
    [RelayCommand]
    public async Task RefreshObject()
    {
        switch (Selected)
        {
            case DatabaseNode { IsCurrent: false } database:
                database.Invalidate();
                database.IsExpanded = true;
                await database.LoadAsync().ConfigureAwait(true);
                break;
            case DatabaseNode database:
                await database.Source.RefreshAsync().ConfigureAwait(true);
                break;
            case ObjectNode node:
                try
                {
                    await RefreshObjectAsync(node).ConfigureAwait(true);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Notify(Loc.Instance["Explorer.RefreshObject"], e.Message, NotificationSeverity.Error);
                }

                break;
        }
    }

    private async Task RefreshObjectAsync(ObjectNode node)
    {
        // A column, key or index is refreshed with its table (the server reloads tables as a whole).
        var target = node;
        while (SubObjects.Contains(target.Model.Kind) && OwnerOf(target) is { } owner)
        {
            target = owner;
        }

        var model = target.Model;
        var inspector = (ISchemaInspector)(await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true)).Session;
        var scope = ScopeFor(node.Source.Source);
        var fresh = model.Kind == ObjectKind.Schema
            ? (await inspector.InspectAsync(scope with { Schemas = [model.Name] }).ConfigureAwait(true)).Find(ObjectKind.Schema, model.Name)
            : model.Ancestor(ObjectKind.Schema) is not null
                ? await inspector.InspectObjectAsync(model).ConfigureAwait(true)
                : (await inspector.InspectAsync(scope with { Schemas = [NoSchema], Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true)).Find(model.Kind, model.Name);
        var container = target.Parent!;
        if (fresh is null)
        {
            // Dropped since the last load.
            model.Parent?.Remove(model);
            container.Children.Remove(target);
            Notify(Loc.Instance["Explorer.RefreshObject"], Loc.Instance.Format("Explorer.ObjectGone", model.Name));
            return;
        }

        model.Parent?.Replace(fresh);
        var expanded = target.SelfAndDescendants().Where(n => n.IsExpanded).Select(n => n.PathBelow(target)).ToHashSet(StringComparer.Ordinal);
        var replacement = new ObjectNode(node.Source, node.Database, fresh);
        foreach (var child in replacement.SelfAndDescendants().Where(n => expanded.Contains(n.PathBelow(replacement))))
        {
            child.IsExpanded = true;
        }

        container.Children[container.Children.IndexOf(target)] = replacement;
        var path = node.PathBelow(target);
        Selected = replacement.SelfAndDescendants().FirstOrDefault(n => n.PathBelow(replacement) == path) ?? replacement;
    }

    /// <summary>The object node a sub-object (column, key) is shown under, skipping its group node.</summary>
    private static ObjectNode? OwnerOf(ObjectNode node) => node.Parent?.Parent as ObjectNode;

    // ---- Data sources: favourites, passwords, bulk edit -----------------------------------------

    private IReadOnlyList<DataSource> SelectedSources() => [.. SelectedSourceNodes.Select(n => n.Source)];

    /// <summary>Stars the selected data sources, or unstars them when all are starred.</summary>
    [RelayCommand]
    public void ToggleStar()
    {
        var sources = SelectedSources();
        if (sources.Count > 0)
        {
            var star = !IsStarredSelected;
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { Starred = star });
        }
    }

    /// <summary>Removes the saved passwords (database and SSH) of the selected data sources.</summary>
    [RelayCommand]
    public void ForgetPassword()
    {
        var sources = SelectedSources();
        foreach (var source in sources)
        {
            DataSourceStore.ForgetSecrets(source, Services.Secrets);
        }

        if (sources.Count > 0)
        {
            Notify(Loc.Instance["Explorer.ForgetPassword"], Loc.Instance.Format("Explorer.PasswordForgotten", string.Join(", ", sources.Select(s => s.Name))));
        }
    }

    /// <summary>Gives the selected data sources another connection type.</summary>
    [RelayCommand]
    public void SetConnectionType(string? type)
    {
        var sources = SelectedSources();
        if (type is not null && sources.Count > 0)
        {
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { ConnectionType = type });
        }
    }

    /// <summary>Makes the selected data sources read-only ("true") or writable again ("false").</summary>
    [RelayCommand]
    public void SetReadOnly(string? value)
    {
        var sources = SelectedSources();
        if (bool.TryParse(value, out var readOnly) && sources.Count > 0)
        {
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { ReadOnly = readOnly });
        }
    }

    /// <summary>Moves a dragged data source just before <paramref name="before"/>, in that data source's folder.</summary>
    public void MoveDataSourceBefore(Guid id, DataSource before)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (id != before.Id)
        {
            Services.DataSources.Move(id, before.Id, before.Folder);
        }
    }

    // ---- Data sources: export and import ------------------------------------------------------

    /// <summary>Copies the selected data sources (without passwords) as text, to paste into another DUDE.</summary>
    [RelayCommand]
    public void ExportToClipboard()
    {
        var sources = SelectedSources();
        if (sources.Count > 0)
        {
            CopyRequested?.Invoke(this, Services.DataSources.ExportText(sources.Select(s => s.Id)));
        }
    }

    /// <summary>Adds the data sources found in the clipboard's text.</summary>
    [RelayCommand]
    public async Task ImportFromClipboard()
    {
        var title = Loc.Instance["Explorer.ImportClipboard"];
        if (ReadClipboard is null || await ReadClipboard().ConfigureAwait(true) is not { Length: > 0 } text)
        {
            Notify(title, Loc.Instance["Explorer.ClipboardEmpty"], NotificationSeverity.Warning);
            return;
        }

        try
        {
            Imported(title, Services.DataSources.ImportText(text));
        }
        catch (FormatException e)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>
    /// Writes the selected data sources (or all, when none is selected) to a ZIP file; with a password, their saved
    /// passwords go in too, encrypted with it.
    /// </summary>
    [RelayCommand]
    public async Task ExportToFile()
    {
        var title = Loc.Instance["Explorer.ExportFile"];
        var sources = SelectedSources();
        if (PickFile is null || await PickFile(new FileRequest(title, true, "data-sources.zip")).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        if (AskSecret is null || await AskSecret(Loc.Instance["Explorer.ExportPassword"]).ConfigureAwait(true) is not { } password)
        {
            return;
        }

        try
        {
            File.Delete(path);
            Services.DataSources.ExportZip(path, sources.Count == 0 ? null : sources.Select(s => s.Id), Services.Secrets, password);
            Notify(title, Loc.Instance.Format("Explorer.Exported", sources.Count == 0 ? Services.DataSources.All.Count : sources.Count, path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>Adds the data sources of a ZIP export; when it holds saved passwords, asks for the password they were encrypted with.</summary>
    [RelayCommand]
    public async Task ImportFromFile()
    {
        var title = Loc.Instance["Explorer.ImportFile"];
        if (PickFile is null || await PickFile(new FileRequest(title, false, "data-sources.zip")).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        try
        {
            string? password = null;
            if (HasSecrets(path) && AskSecret is not null)
            {
                password = await AskSecret(Loc.Instance["Explorer.ImportPassword"]).ConfigureAwait(true);
            }

            Imported(title, Services.DataSources.ImportZip(path, Services.Secrets, password));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
            or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    private static bool HasSecrets(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry("secrets.bin") is not null;
    }

    private void Imported(string title, IReadOnlyList<DataSource> added) =>
        Notify(title, Loc.Instance.Format("Explorer.Imported", added.Count, string.Join(", ", added.Select(s => s.Name))));

    // ---- Monitoring -----------------------------------------------------------------------------

    /// <summary>Opens the sessions and locks of the selected data source's server.</summary>
    [RelayCommand]
    public void OpenSessions()
    {
        if (SelectedSource is { } node)
        {
            MonitorRequested?.Invoke(this, (node.Source, MonitorKind.Sessions));
        }
    }

    /// <summary>Opens the dashboard of the selected data source's server.</summary>
    [RelayCommand]
    public void OpenDashboard()
    {
        if (SelectedSource is { } node)
        {
            MonitorRequested?.Invoke(this, (node.Source, MonitorKind.Dashboard));
        }
    }
}
