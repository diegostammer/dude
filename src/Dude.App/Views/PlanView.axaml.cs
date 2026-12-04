using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>
/// An execution plan: the operation tree, a diagram, a table, indented text, statistics, detected issues and the raw
/// output, with the selected node's details beside them.
/// </summary>
public sealed partial class PlanView : UserControl
{
    public PlanView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Button>("CopyPlan")!.Click += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);
        this.FindControl<Button>("SavePlan")!.Click += (_, _) => SaveRequested?.Invoke(this, this.FindControl<PlanDiagram>("Diagram")!);
        this.FindControl<ListBox>("IssueList")!.SelectionChanged += (sender, _) =>
        {
            if (sender is ListBox { SelectedItem: PlanIssue issue } && DataContext is PlanViewModel plan)
            {
                plan.SelectedRow = issue.Row;
            }
        };
    }

    /// <summary>The user asked to copy the raw plan.</summary>
    public event EventHandler? CopyRequested;

    /// <summary>The user asked to save the diagram as a PNG picture.</summary>
    public event EventHandler<PlanDiagram>? SaveRequested;
}
