using Dude.App.Services;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>The data editor section of Settings: page size, counting on open, long values. Saved at once; tables opened later use them.</summary>
public sealed class DataEditorSettingsViewModel(AppServices services) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private DataEditorSettings S => services.Settings.Current.DataEditor;

    public decimal PageSize
    {
        get => S.PageSize;
        set
        {
            S.PageSize = (int)Math.Max(0, value);
            services.Settings.Save();
        }
    }

    public bool CountOnOpen
    {
        get => S.CountOnOpen;
        set
        {
            S.CountOnOpen = value;
            services.Settings.Save();
        }
    }

    public decimal MaxValueLength
    {
        get => S.MaxValueLength;
        set
        {
            S.MaxValueLength = (int)Math.Max(100, value);
            services.Settings.Save();
        }
    }
}
