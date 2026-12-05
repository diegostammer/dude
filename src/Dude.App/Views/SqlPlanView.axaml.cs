using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.Controls;
using Dude.App.Localization;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>A showplan tab: the plan, and the plan it is compared with beside it or below it.</summary>
public sealed partial class SqlPlanView : UserControl
{
    private SqlPlanViewModel? _plan;

    public SqlPlanView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            _plan?.PropertyChanged -= Changed;
            _plan = DataContext as SqlPlanViewModel;
            _plan?.PropertyChanged += Changed;
            Arrange();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _plan?.Shown(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _plan?.Shown(false);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SqlPlanViewModel.Plan) or nameof(SqlPlanViewModel.Other) or nameof(SqlPlanViewModel.Stacked))
        {
            Arrange();
        }
    }

    /// <summary>One plan fills the tab; two share it in columns (side by side) or rows (stacked), each under its title.</summary>
    private void Arrange()
    {
        var grid = this.FindControl<Grid>("Plans")!;
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        if (_plan is not { } tab)
        {
            return;
        }

        var shown = tab.Other is { } other ? new[] { (tab.Title, tab.Plan), (tab.OtherTitle, other) } : [(tab.Title, tab.Plan)];
        for (var i = 0; i < shown.Length; i++)
        {
            var (title, plan) = shown[i];
            var panel = new DockPanel();
            if (shown.Length > 1)
            {
                var header = new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(6, 4) };
                DockPanel.SetDock(header, Avalonia.Controls.Dock.Top);
                panel.Children.Add(header);
            }

            var view = new PlanView { DataContext = plan };
            view.CopyRequested += (_, _) => tab.CopyRaw(plan);
            view.SaveRequested += async (_, _) =>
            {
                if (tab.SaveFile is { } ask && await ask(Loc.Instance["Plan.SavePng"], "plan.png").ConfigureAwait(true) is { Length: > 0 } file)
                {
                    PlanDiagram.SavePng(plan, file);
                    tab.Status = Loc.Instance.Format("Plan.Saved", file);
                }
            };
            panel.Children.Add(view);
            if (tab.Stacked)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                Grid.SetRow(panel, i);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                Grid.SetColumn(panel, i);
            }

            grid.Children.Add(panel);
        }
    }
}
