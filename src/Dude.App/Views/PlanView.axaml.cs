using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>An execution plan: the operation tree with costs, rows and times, the selected node's details, and the raw output.</summary>
public sealed partial class PlanView : UserControl
{
    public PlanView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Button>("CopyPlan")!.Click += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user asked to copy the raw plan.</summary>
    public event EventHandler? CopyRequested;
}
