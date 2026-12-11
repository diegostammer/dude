using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>One connection type in the manager's list.</summary>
public sealed record ConnectionTypeItem(ConnectionType Type, int DataSources)
{
    public string Name => Type.Name;

    public string Color => Type.Color;

    public string Icon => Type.Icon ?? "Database";

    public string Usage => DataSources.ToString(CultureInfo.CurrentCulture);
}

/// <summary>
/// The connection types manager: the user's own list of types (Development, Test and Production to start with) with
/// the colour, icon, transaction mode, statement guard and watermark each gives its data sources.
/// </summary>
public sealed partial class ConnectionTypesViewModel : DudeDocument
{
    public const string KindName = "connection-types";

    private readonly AppServices _services;
    private bool _loading;

    public ConnectionTypesViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Types.Title"], "Types.Title")
    {
        _services = services;
        services.DataSources.Changed += (_, _) => Reload();
        Reload();
    }

    public override string? TabIcon => "Tag";

    public ObservableCollection<ConnectionTypeItem> Types { get; } = [];

    public IReadOnlyList<TransactionMode> TransactionModes { get; } = Enum.GetValues<TransactionMode>();

    public IReadOnlyList<SafeModeLevel> SafeModes { get; } = Enum.GetValues<SafeModeLevel>();

    /// <summary>Asks a yes/no question; null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks for a colour and icon (title, colour, icon, default icon); null when cancelled.</summary>
    public Func<string, string?, string?, string, Task<Appearance?>>? AskAppearance { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ConnectionTypeItem? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string Color { get; set; } = ConnectionTypes.NeutralColor;
    [ObservableProperty] public partial string? Icon { get; set; }
    [ObservableProperty] public partial TransactionMode TransactionMode { get; set; }
    [ObservableProperty] public partial SafeModeLevel SafeMode { get; set; }
    [ObservableProperty] public partial bool Watermark { get; set; }
    [ObservableProperty] public partial string WatermarkText { get; set; } = string.Empty;
    [ObservableProperty] public partial double WatermarkSize { get; set; } = 44;
    [ObservableProperty] public partial string WatermarkColor { get; set; } = string.Empty;
    [ObservableProperty] public partial string IdleTransactionMinutes { get; set; } = "0";
    [ObservableProperty] public partial string IdleDisconnectMinutes { get; set; } = "0";

    /// <summary>The type the data sources of a deleted type move to.</summary>
    [ObservableProperty] public partial string? Replacement { get; set; }

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    /// <summary>Types the selected one's data sources can move to when it is deleted.</summary>
    public IReadOnlyList<string> ReplacementNames => [.. Types.Where(t => t != Selected).Select(t => t.Name)];

    public string PreviewIcon => Icon ?? "Database";

    partial void OnIconChanged(string? value) => OnPropertyChanged(nameof(PreviewIcon));

    partial void OnSelectedChanged(ConnectionTypeItem? value)
    {
        if (value is null)
        {
            return;
        }

        var type = value.Type;
        Name = type.Name;
        Color = type.Color;
        Icon = type.Icon;
        TransactionMode = type.TransactionMode;
        SafeMode = type.SafeMode;
        Watermark = type.Watermark;
        WatermarkText = type.WatermarkText ?? string.Empty;
        WatermarkSize = type.WatermarkSize;
        WatermarkColor = type.WatermarkColor ?? string.Empty;
        IdleTransactionMinutes = type.IdleTransactionMinutes.ToString(CultureInfo.InvariantCulture);
        IdleDisconnectMinutes = type.IdleDisconnectMinutes.ToString(CultureInfo.InvariantCulture);
        ResetReplacement();
        if (!_loading)
        {
            Status = null;
        }
    }

    /// <summary>Reads the list again (after any change to the data sources), keeping the selection.</summary>
    public void Reload()
    {
        _loading = true;
        try
        {
            var selected = Selected?.Name;
            var store = _services.DataSources;
            Types.Clear();
            foreach (var type in store.AllConnectionTypes)
            {
                Types.Add(new ConnectionTypeItem(type, store.All.Count(d => string.Equals(d.ConnectionType, type.Name, StringComparison.OrdinalIgnoreCase))));
            }

            Selected = Types.FirstOrDefault(t => string.Equals(t.Name, selected, StringComparison.OrdinalIgnoreCase)) ?? Types.FirstOrDefault();
            ResetReplacement();
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Adds a type with neutral defaults and selects it for editing.</summary>
    [RelayCommand]
    public void Add()
    {
        var name = Loc.Instance["Types.NewName"];
        for (var i = 2; Types.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{Loc.Instance["Types.NewName"]} ({i})";
        }

        _services.DataSources.SaveConnectionType(new ConnectionType { Name = name, Color = "#58A6FF" });
        Selected = Types.FirstOrDefault(t => t.Name == name);
        Status = null;
    }

    /// <summary>Saves the form into the selected type (renaming it moves its data sources along).</summary>
    [RelayCommand]
    public void Save()
    {
        if (Selected is not { } item)
        {
            return;
        }

        if (!AppearanceViewModel.IsHex(Color) || string.IsNullOrWhiteSpace(Color))
        {
            Fail(Loc.Instance["Types.BadColor"]);
            return;
        }

        if (!int.TryParse(IdleTransactionMinutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) || minutes < 0
            || !int.TryParse(IdleDisconnectMinutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idle) || idle < 0)
        {
            Fail(Loc.Instance["Types.BadMinutes"]);
            return;
        }

        try
        {
            var saved = _services.DataSources.SaveConnectionType(
                new ConnectionType
                {
                    Name = Name,
                    Color = Color.Trim().ToUpperInvariant(),
                    Icon = Icon,
                    TransactionMode = TransactionMode,
                    SafeMode = SafeMode,
                    Watermark = Watermark,
                    WatermarkText = WatermarkText.Trim().Length == 0 ? null : WatermarkText.Trim(),
                    WatermarkSize = Math.Clamp(WatermarkSize, 12, 200),
                    WatermarkColor = WatermarkColor.Trim().Length == 0 ? null : WatermarkColor.Trim().ToUpperInvariant(),
                    IdleTransactionMinutes = minutes,
                    IdleDisconnectMinutes = idle,
                },
                item.Name);
            Selected = Types.FirstOrDefault(t => t.Name == saved.Name);
            Status = Loc.Instance["Types.Saved"];
            StatusIsError = false;
        }
        catch (ArgumentException e)
        {
            Fail(e.Message);
        }
    }

    /// <summary>Deletes the selected type after asking; its data sources take <see cref="Replacement"/>.</summary>
    [RelayCommand]
    public async Task Delete()
    {
        if (Selected is not { } item)
        {
            return;
        }

        if (Replacement is not { Length: > 0 } replacement)
        {
            Fail(Loc.Instance["Types.LastType"]);
            return;
        }

        var message = string.Format(CultureInfo.CurrentCulture, Loc.Instance["Types.DeleteConfirm"], item.Name, item.DataSources, replacement);
        if (Confirm is null || await Confirm(Loc.Instance["Types.Delete"], message).ConfigureAwait(true))
        {
            _services.DataSources.RemoveConnectionType(item.Name, replacement);
            Status = null;
        }
    }

    [RelayCommand]
    public async Task ChooseAppearance()
    {
        if (AskAppearance is not null && await AskAppearance(Name, Color, Icon, "Database").ConfigureAwait(true) is { } chosen)
        {
            Color = chosen.Color ?? ConnectionTypes.NeutralColor;
            Icon = chosen.Icon;
        }
    }

    /// <summary>Refreshes the "move its data sources to" list (other types) and picks its first entry.</summary>
    private void ResetReplacement()
    {
        OnPropertyChanged(nameof(ReplacementNames));
        Replacement = ReplacementNames.FirstOrDefault();
    }

    private void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }
}
