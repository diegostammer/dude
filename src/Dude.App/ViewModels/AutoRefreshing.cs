namespace Dude.App.ViewModels;

/// <summary>A document that reads its server again on a timer (a table, a monitor, a console's results).</summary>
public interface IAutoRefreshing
{
    /// <summary>Turns every automatic refresh off: the window holding the document is closing (also on exit).</summary>
    void EndAutoRefresh();
}
