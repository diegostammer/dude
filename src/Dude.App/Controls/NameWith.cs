using Avalonia.Data.Converters;
using Dude.App.Localization;

namespace Dude.App.Controls;

/// <summary>
/// Accessible names that carry what they act on: "Close tab: Welcome", "Auto-hide: Log". The converter parameter is
/// the string table key of the action; the value is the tab or tool window title.
/// </summary>
public static class NameWith
{
    public static readonly IValueConverter Title =
        new FuncValueConverter<object?, string?, string>((title, key) => $"{Loc.Instance[key ?? string.Empty]}: {title}");
}
