using Dude.App.Services;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>The data editor section of Settings: page size, counting on open, long values. Saved at once; tables opened later use them.</summary>
public sealed partial class DataEditorSettingsViewModel(AppServices services) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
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

    public decimal SelectTopRows
    {
        get => S.SelectTopRows;
        set
        {
            S.SelectTopRows = (int)Math.Max(1, value);
            services.Settings.Save();
        }
    }

    public decimal EditTopRows
    {
        get => S.EditTopRows;
        set
        {
            S.EditTopRows = (int)Math.Max(1, value);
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

    public string FontFamily
    {
        get => S.FontFamily;
        set
        {
            S.FontFamily = value.Trim();
            services.Settings.Save();
        }
    }

    public decimal FontSize
    {
        get => (decimal)S.FontSize;
        set
        {
            S.FontSize = (double)Math.Max(0, value);
            services.Settings.Save();
        }
    }

    public bool StripedRows
    {
        get => S.StripedRows;
        set
        {
            S.StripedRows = value;
            services.Settings.Save();
        }
    }

    public bool WrapCellText
    {
        get => S.WrapCellText;
        set
        {
            S.WrapCellText = value;
            services.Settings.Save();
        }
    }

    public bool ColorByType
    {
        get => S.ColorByType;
        set
        {
            S.ColorByType = value;
            services.Settings.Save();
        }
    }

    public bool RightAlignNumbers
    {
        get => S.RightAlignNumbers;
        set
        {
            S.RightAlignNumbers = value;
            services.Settings.Save();
        }
    }

    public bool ShowColumnTypes
    {
        get => S.ShowColumnTypes;
        set
        {
            S.ShowColumnTypes = value;
            services.Settings.Save();
        }
    }

    public bool ShowHints
    {
        get => S.ShowHints;
        set
        {
            S.ShowHints = value;
            services.Settings.Save();
        }
    }

    public bool SuggestValues
    {
        get => S.SuggestValues;
        set
        {
            S.SuggestValues = value;
            services.Settings.Save();
        }
    }

    public bool AutoRecordMode
    {
        get => S.AutoRecordMode;
        set
        {
            S.AutoRecordMode = value;
            services.Settings.Save();
        }
    }

    /// <summary>The online map's address template ({lat}, {lon}, {zoom}); empty uses OpenStreetMap.</summary>
    public string MapUrl
    {
        get => S.MapUrl;
        set
        {
            S.MapUrl = value.Trim();
            services.Settings.Save();
        }
    }

    public static string DefaultMapUrl => Tools.Values.GeoColumns.DefaultMapUrl;

    public string DecimalSeparator
    {
        get => S.DecimalSeparator;
        set
        {
            S.DecimalSeparator = value;
            services.Settings.Save();
        }
    }

    public string GroupSeparator
    {
        get => S.GroupSeparator;
        set
        {
            S.GroupSeparator = value;
            services.Settings.Save();
        }
    }

    public string DateFormat
    {
        get => S.DateFormat;
        set
        {
            S.DateFormat = value.Trim();
            services.Settings.Save();
        }
    }

    public string NumberFormat
    {
        get => S.NumberFormat;
        set
        {
            S.NumberFormat = value.Trim();
            services.Settings.Save();
        }
    }

    public static IReadOnlyList<PagerPlace> PagerPlaces { get; } = Enum.GetValues<PagerPlace>();

    public PagerPlace Pager
    {
        get => S.Pager;
        set
        {
            S.Pager = value;
            services.Settings.Save();
        }
    }

    /// <summary>Double-click actions in the order shown.</summary>
    public static IReadOnlyList<GridDoubleClick> DoubleClickChoices { get; } = Enum.GetValues<GridDoubleClick>();

    /// <summary>The cell border colour: a "#RRGGBB" colour, or empty for the theme's; anything else is not kept.</summary>
    public string BorderColor
    {
        get => S.BorderColor;
        set
        {
            var color = value.Trim();
            if (color.Length == 0 || AppearanceViewModel.IsHex(color))
            {
                S.BorderColor = color.ToUpperInvariant();
                services.Settings.Save();
            }
        }
    }

    public bool DetectJsonInText
    {
        get => S.DetectJsonInText;
        set
        {
            S.DetectJsonInText = value;
            services.Settings.Save();
        }
    }

    public GridDoubleClick DoubleClick
    {
        get => S.DoubleClick;
        set
        {
            S.DoubleClick = value;
            services.Settings.Save();
        }
    }

    /// <summary>Names of the saved format profiles.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> Profiles { get; } = [.. services.Settings.Current.DataEditor.Profiles.Select(p => p.Name)];

    /// <summary>The profile chosen in the list: choosing one makes its formats the current ones.</summary>
    public string? Profile
    {
        get;
        set
        {
            field = value;
            if (S.Profiles.Find(p => p.Name == value) is { } profile)
            {
                S.Use(profile);
                services.Settings.Save();
                foreach (var name in (string[])[nameof(DecimalSeparator), nameof(GroupSeparator), nameof(DateFormat), nameof(NumberFormat)])
                {
                    OnPropertyChanged(name);
                }
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Name under which "Save as profile" stores the current formats.</summary>
    public string ProfileName { get; set; } = string.Empty;

    /// <summary>Saves the current formats as a profile named <see cref="ProfileName"/>.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void SaveProfile()
    {
        var name = ProfileName.Trim();
        if (name.Length == 0)
        {
            return;
        }

        S.SaveProfile(name);
        services.Settings.Save();
        if (!Profiles.Contains(name))
        {
            Profiles.Add(name);
        }

        Profile = name;
    }

    /// <summary>Deletes the chosen profile (the current formats stay).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void DeleteProfile()
    {
        if (Profile is { } name)
        {
            S.Profiles.RemoveAll(p => p.Name == name);
            services.Settings.Save();
            Profiles.Remove(name);
            Profile = null;
        }
    }
}
