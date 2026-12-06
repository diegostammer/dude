namespace Dude.App.ViewModels;

/// <summary>Where a console's results go.</summary>
public enum ResultDestination
{
    /// <summary>Into result grids.</summary>
    Grid,

    /// <summary>As aligned text into Output (and the grids).</summary>
    Text,

    /// <summary>Into a file chosen at each run.</summary>
    File,
}
