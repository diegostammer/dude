using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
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
        vm.OpenWorkspaceRequested += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.Instance["Cmd.OpenWorkspace"] });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            {
                vm.OpenWorkspaceFolder(path);
            }
        };
        vm.Palette.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && vm.Palette.IsOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("PaletteQuery")?.Focus());
            }
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is { Palette.IsOpen: true })
        {
            return; // the palette handles its own keys
        }

        if (_keys?.Handle(e.Key, e.KeyModifiers) == true)
        {
            e.Handled = true;
        }
    }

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
}
