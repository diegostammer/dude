using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Design;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>One field of a design form as the user edits it.</summary>
public sealed partial class DesignFieldViewModel : ObservableObject
{
    public DesignFieldViewModel(DesignField field)
    {
        Field = field;
        Value = field.Value;
    }

    public DesignField Field { get; }

    public string Id => Field.Id;

    public string Label => Loc.Instance["Design.Field." + Field.Id];

    public bool IsText => Field.Type == DesignFieldType.Text;

    public bool IsMultiline => Field.Type == DesignFieldType.Multiline;

    public bool IsChoice => Field.Type == DesignFieldType.Choice;

    public bool IsCheck => Field.Type == DesignFieldType.Check;

    public IReadOnlyList<string> Choices => Field.Choices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecked))]
    public partial string Value { get; set; }

    /// <summary>The value of a check box field.</summary>
    public bool IsChecked
    {
        get => Value == "true";
        set => Value = value ? "true" : "false";
    }

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;
}

/// <summary>
/// A form that creates or changes a database object (database, schema, materialized view, function, trigger,
/// partitioned table, partition): the fields, the statement they make, and a button that runs it on its own connection.
/// </summary>
public sealed partial class DesignDocumentViewModel : SourceDocument
{
    public const string KindName = "design";

    private readonly IObjectDesigner _designer;

    public DesignDocumentViewModel(AppServices services, DataSource source, IObjectDesigner designer, DesignForm form, string? id = null)
        : base(services, source, KindName, id ?? IdFor(source, form), TitleOf(form))
    {
        _designer = designer;
        Form = form;
        foreach (var field in form.Fields)
        {
            var model = new DesignFieldViewModel(field);
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DesignFieldViewModel.Value))
                {
                    Update();
                }
            };
            Fields.Add(model);
        }

        Update();
    }

    private static string TitleOf(DesignForm form) => form.Target is { } target
        ? Loc.Instance.Format("Design.EditTitle", target.Name)
        : Loc.Instance.Format("Design.NewTitle", Loc.Instance["Design.Kind." + form.Kind]);

    public DesignForm Form { get; }

    public ObservableCollection<DesignFieldViewModel> Fields { get; } = [];

    /// <summary>The statement the form makes now (empty while a required field is empty).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    public partial string Sql { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    public partial bool IsRunning { get; set; }

    public bool CanRun => Sql.Length > 0 && !IsRunning;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Raised after the statement ran (the explorer refreshes).</summary>
    public event EventHandler? Finished;

    /// <summary>Raised to open the statement in a console instead of running it here.</summary>
    public event EventHandler<string>? ConsoleRequested;

    public Dictionary<string, string> Values() => Fields.ToDictionary(f => f.Id, f => f.Value, StringComparer.Ordinal);

    private void Update()
    {
        var values = Values();
        foreach (var field in Fields)
        {
            field.IsVisible = field.Field.IsVisible(values);
        }

        Sql = _designer.BuildSql(Form, values);
    }

    /// <summary>Runs the statement on the data source (in the database the object belongs to).</summary>
    [RelayCommand]
    public async Task Run()
    {
        if (!CanRun
            || (Form.Kind is "function" or "trigger" && !await Services.ConfirmCodeObjectAsync(Loc.Instance["Permissions.Save"], Form.Target?.Name ?? Loc.Instance["Design.Kind." + Form.Kind]).ConfigureAwait(true)))
        {
            return;
        }

        IsRunning = true;
        IsBusy = true;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            await connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
            foreach (var batch in Batches(Sql, Services.Drivers.Get(Source.DriverId).Dialect))
            {
                await foreach (var e in connection.Session.ExecuteAsync(batch, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
                {
                    if (e is RequestCompleted { Error: { } error })
                    {
                        throw new InvalidOperationException(error.Text);
                    }
                }
            }

            Status = Loc.Instance["Design.Done"];
            StatusIsError = false;
            Finished?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = Loc.Instance.Format("Backup.Failed", e.Message);
            StatusIsError = true;
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>The requests a statement runs as: its batches where the engine has a batch separator (SQL Server's GO), else the whole text.</summary>
    internal static IEnumerable<string> Batches(string sql, Sdk.Dialects.SqlDialect dialect) => dialect.BatchSeparator is null
        ? [sql]
        : Dude.Sql.Scripts.ScriptSplitter.Split(sql, dialect).Select(s => s.Text);

    /// <summary>Opens the statement in a query console.</summary>
    [RelayCommand]
    public void OpenInConsole()
    {
        if (Sql.Length > 0)
        {
            ConsoleRequested?.Invoke(this, Sql);
        }
    }

    public override string ObjectKey => Id!;

    /// <summary>
    /// The tab's id: data source, a unique part and, for a new object, the form's kind and where the object goes (so the
    /// tab can come back with the session).
    /// </summary>
    public static string IdFor(DataSource source, DesignForm form)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(form);
        var id = $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}";
        if (form.IsEdit)
        {
            return id;
        }

        var state = new Dictionary<string, string>(StringComparer.Ordinal) { ["kind"] = form.Kind };
        if (form.Context is { } context)
        {
            state["context"] = string.Join('\u001f', context.Path);
            state["contextKind"] = context.Kind.ToString();
            state["contextSubtype"] = context.Subtype ?? string.Empty;
            state["partitionKey"] = context.Properties.GetValueOrDefault("partition_key") ?? string.Empty;
        }

        return id + ":" + Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(state)).Replace('/', '_').Replace('+', '-');
    }

    public override Dictionary<string, string> CaptureState() => Values().ToDictionary(p => "field." + p.Key, p => p.Value, StringComparer.Ordinal);

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (var field in Fields)
        {
            if (state.TryGetValue("field." + field.Id, out var value))
            {
                field.Value = value;
            }
        }
    }

    /// <summary>
    /// Rebuilds the form of a saved tab: its kind and a stand-in for the object it was created in (database, schema,
    /// table), from the names in its id. Tabs that changed an existing object do not come back.
    /// </summary>
    public static DesignForm? FormFromId(IObjectDesigner designer, string id)
    {
        ArgumentNullException.ThrowIfNull(designer);
        ArgumentNullException.ThrowIfNull(id);
        Dictionary<string, string>? state;
        try
        {
            state = id.Split(':') is [_, _, _, var payload]
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(Convert.FromBase64String(payload.Replace('_', '/').Replace('-', '+')))
                : null;
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException)
        {
            state = null;
        }

        if (state?.GetValueOrDefault("kind") is not { } kind)
        {
            return null;
        }

        DbObject? context = null;
        if (state.TryGetValue("context", out var path) && Enum.TryParse<ObjectKind>(state.GetValueOrDefault("contextKind"), out var contextKind))
        {
            var names = path.Split('\u001f');
            DbObject? parent = null;
            for (var i = 0; i < names.Length; i++)
            {
                var kindAt = i == names.Length - 1 ? contextKind : i == 0 ? ObjectKind.Database : ObjectKind.Schema;
                var node = new DbObject(kindAt, names[i]) { Subtype = i == names.Length - 1 && state.GetValueOrDefault("contextSubtype") is { Length: > 0 } s ? s : null };
                parent?.Add(node);
                parent = node;
            }

            context = parent;
            if (state.GetValueOrDefault("partitionKey") is { Length: > 0 } key)
            {
                context!.Properties["partition_key"] = key;
            }
        }

        return designer.NewForm(kind, context);
    }
}
