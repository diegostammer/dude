using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class MainWindow : Window
{
    private KeyRouter? _keys;

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(PointerPressedEvent, OnTabPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnTabPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnTabDoubleTapped, RoutingStrategies.Tunnel);
    }

    /// <summary>The document whose tab header holds <paramref name="source"/>, or null.</summary>
    private static DudeDocument? TabOf(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<Dock.Avalonia.Controls.DocumentTabStripItem>().FirstOrDefault()?.DataContext as DudeDocument;

    /// <summary>
    /// Middle and double clicks on a tab are DUDE's to handle: the middle click closes the tab on release when the
    /// settings say so; the second press of a double click does what Settings → Tabs says.
    /// </summary>
    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (TabOf(e.Source) is not { } document)
        {
            return;
        }

        var point = e.GetCurrentPoint(this).Properties;
        if (point.IsMiddleButtonPressed)
        {
            e.Handled = true;
        }
        else if (point.IsLeftButtonPressed && e.ClickCount == 2)
        {
            _doubleClicked = document; // acted on at the release, when the tab strip has let go of the tab
        }
    }

    private DudeDocument? _doubleClicked;

    /// <summary>The tab strip's own reaction to a double tap (floating the tab) gives way to the setting.</summary>
    private static void OnTabDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (TabOf(e.Source) is not null)
        {
            e.Handled = true;
        }
    }

    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_doubleClicked is { } clicked)
        {
            _doubleClicked = null;
            var viewModel = ViewModel!;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => viewModel.TabDoubleClicked(clicked));
        }
        else if (e.InitialPressMouseButton == MouseButton.Middle && TabOf(e.Source) is { } document)
        {
            ViewModel!.TabMiddleClicked(document);
            e.Handled = true;
        }
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is not { } vm)
        {
            return;
        }

        _keys = new KeyRouter(() => vm.Services.Keymap, vm.Services.Commands);
        vm.FullScreenRequested += (_, _) => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        vm.ExitRequested += (_, _) => Close();
        vm.ClipboardRequested += async (_, text) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        };
        vm.FileDialogs ??= new StorageFileDialogs(() => StorageProvider);
        vm.MenuRequested += (_, _) =>
        {
            var menu = this.FindControl<Menu>("ClassicMenu")!;
            if (menu.Items.Count > 0 && menu.Items[0] is MenuItem first)
            {
                first.Focus(NavigationMethod.Tab);
                first.Open();
            }
        };
        vm.ContextMenuRequested += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { ContextMenu: { } menu } control)
            {
                menu.Open(control);
            }
        };
        vm.Palette.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && vm.Palette.IsOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteQuery")?.Focus());
            }
        };
        vm.Prompt.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PromptViewModel.IsOpen) && vm.Prompt.IsOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    var box = this.FindControl<TextBox>("PromptText");
                    box?.Focus();
                    box?.SelectAll();
                });
            }
        };
        vm.Confirm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConfirmViewModel.IsOpen) && vm.Confirm.IsOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<Button>("ConfirmNo")?.Focus());
            }
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || vm.Palette.IsOpen || vm.Prompt.IsOpen)
        {
            return; // popups handle their own keys
        }

        if (vm.Confirm.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                vm.Confirm.No();
                e.Handled = true;
            }

            return; // Enter presses the focused button ("No" first, so nothing is deleted by accident)
        }

        if (vm.Switcher.IsOpen)
        {
            e.Handled = HandleSwitcherKey(vm.Switcher, e.Key, e.KeyModifiers);
            return;
        }

        if (e.Key == Key.Tab && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            vm.Switcher.OpenOrNext(-1);
            e.Handled = true;
            return;
        }

        if (_keys?.Handle(e.Key, e.KeyModifiers) == true)
        {
            e.Handled = true;
        }
    }

    internal static bool HandleSwitcherKey(SwitcherViewModel switcher, Key key, KeyModifiers modifiers)
    {
        switch (key)
        {
            case Key.Tab:
                switcher.Move(modifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                return true;
            case Key.Down:
                switcher.Move(1);
                return true;
            case Key.Up:
                switcher.Move(-1);
                return true;
            case Key.Enter:
                switcher.Commit();
                return true;
            case Key.Escape:
                switcher.Cancel();
                return true;
            default:
                return false;
        }
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        // Releasing Ctrl ends a Ctrl+Tab switch.
        if (ViewModel is { Switcher.IsOpen: true } vm && e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            vm.Switcher.Commit();
            e.Handled = true;
        }
    }

    private void OnSwitcherDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.Switcher.Commit();

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        var palette = ViewModel!.Palette;
        switch (e.Key)
        {
            case Key.Escape:
                palette.Close();
                e.Handled = true;
                break;
            case Key.Down:
                palette.MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                palette.MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                palette.Accept();
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9 when palette.IsQuickList && palette.Query.Length == 0:
                e.Handled = palette.RunNumber(e.Key - Key.D0);
                break;
        }
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        var prompt = ViewModel!.Prompt;
        switch (e.Key)
        {
            case Key.Escape:
                prompt.Cancel();
                e.Handled = true;
                break;
            case Key.Enter:
                prompt.Accept();
                e.Handled = true;
                break;
            case Key.Tab when prompt.Suggestions.Count > 0:
                prompt.Complete();
                if (sender is TextBox box)
                {
                    box.CaretIndex = box.Text?.Length ?? 0;
                }

                e.Handled = true;
                break;
        }
    }

    private void OnPaletteDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.Palette.Accept();

    private void OnOverlayPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source == sender)
        {
            ViewModel?.Palette.Close();
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is not null && ViewModel is { } vm)
        {
            vm.OpenFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
            e.Handled = true;
        }
    }
}
