using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;

namespace Dude.App.Services;

/// <summary>Registers the global commands of the main window.</summary>
public static class AppCommands
{
    public static void Register(AppServices services, MainWindowViewModel main)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(main);
        var loc = Loc.Instance;
        void Add(string id, string titleKey, string categoryKey, Action run, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc[categoryKey], run) { Keywords = keywords });

        Add(CommandIds.CommandPalette, "Cmd.CommandPalette", "Cat.View", () => main.OpenPalette(PaletteMode.All), "commands", "actions");
        Add(CommandIds.SearchEverywhere, "Cmd.SearchEverywhere", "Cat.View", () => main.OpenPalette(PaletteMode.All), "find", "open quickly", "go to");
        Add(CommandIds.FindAction, "Cmd.FindAction", "Cat.View", () => main.OpenPalette(PaletteMode.Actions), "feature search");
        Add(CommandIds.OpenSettings, "Cmd.OpenSettings", "Cat.App", main.OpenSettings, "preferences", "options", "configuration");
        Add(CommandIds.Switcher, "Cmd.Switcher", "Cat.View", () => main.OpenPalette(PaletteMode.All), "tabs", "windows");
        Add(CommandIds.ToggleFullScreen, "Cmd.FullScreen", "Cat.View", main.RequestFullScreen);
        Add(CommandIds.ToggleFocusMode, "Cmd.FocusMode", "Cat.View", main.ToggleFocusMode, "zen", "distraction free");
        Add(CommandIds.TogglePresenterMode, "Cmd.PresenterMode", "Cat.View", main.TogglePresenterMode, "presentation", "demo");
        Add(CommandIds.ZoomIn, "Cmd.ZoomIn", "Cat.View", main.ZoomIn, "bigger");
        Add(CommandIds.ZoomOut, "Cmd.ZoomOut", "Cat.View", main.ZoomOut, "smaller");
        Add(CommandIds.ZoomReset, "Cmd.ZoomReset", "Cat.View", main.ZoomReset);
        Add(CommandIds.ShowNotifications, "Cmd.ShowNotifications", "Cat.View", () => main.ShowTool("notifications"));
        Add(CommandIds.ShowLog, "Cmd.ShowLog", "Cat.View", () => main.ShowTool("log"), "logs", "diagnostics");
        Add(CommandIds.ShowTasks, "Cmd.ShowTasks", "Cat.View", () => main.ShowTool("tasks"), "background", "jobs");
        Add(CommandIds.ShowWelcome, "Cmd.ShowWelcome", "Cat.Help", main.ShowWelcome, "home", "start");
        Add(CommandIds.OpenWorkspace, "Cmd.OpenWorkspace", "Cat.File", main.RequestOpenWorkspace, "project", "folder");
        Add(CommandIds.QuickList, "Cmd.QuickList", "Cat.View", () => main.OpenPalette(PaletteMode.Actions));
        Add(CommandIds.Exit, "Cmd.Exit", "Cat.App", main.RequestExit, "quit", "close");
        Add("app.settings.keymap", "Cmd.Keymap", "Cat.App", () => main.Settings.Open("keymap"), "shortcuts", "hotkeys");
        Add("app.settings.appearance", "Cmd.Appearance", "Cat.App", () => main.Settings.Open("appearance"), "theme", "dark", "light", "font");
        Add("app.diagnostics.bundle", "Cmd.SupportBundle", "Cat.Help", main.Settings.CreateSupportBundle, "troubleshooting", "logs");
        Add("app.diagnostics.clearCaches", "Cmd.ClearCaches", "Cat.Help", main.Settings.ClearCaches, "invalidate", "repair");
    }
}
