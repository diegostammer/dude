using Avalonia;
using Avalonia.Controls;
using Dude.App.Localization;
using Dude.App.ViewModels;

namespace Dude.App.Controls;

/// <summary>
/// Marks a settings control with the settings path it edits (<c>c:SettingLock.Path="appearance.theme"</c>). When the
/// administrator's policy fixes that path, the control is disabled, says so in its tooltip and gets the "locked" class.
/// </summary>
public static class SettingLock
{
    public static readonly AttachedProperty<string?> PathProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Path", typeof(SettingLock));

    static SettingLock() => PathProperty.Changed.AddClassHandler<Control>((control, _) =>
    {
        control.DataContextChanged -= OnDataContextChanged;
        control.DataContextChanged += OnDataContextChanged;
        Apply(control);
    });

    public static string? GetPath(Control control) => control.GetValue(PathProperty);

    public static void SetPath(Control control, string? value) => control.SetValue(PathProperty, value);

    private static void OnDataContextChanged(object? sender, EventArgs e) => Apply((Control)sender!);

    private static void Apply(Control control)
    {
        if (control.DataContext is SettingsDocumentViewModel settings && GetPath(control) is { } path && settings.IsLocked(path))
        {
            control.IsEnabled = false;
            control.Classes.Add("locked");
            ToolTip.SetTip(control, Loc.Instance["Settings.Locked"]);
            ToolTip.SetShowOnDisabled(control, true);
        }
    }
}
