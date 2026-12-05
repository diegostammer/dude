using System.Text.Json;
using Avalonia.Headless.XUnit;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>Writes the commands and settings a user can operate, for the end-to-end coverage check (scripts/e2e_coverage.py).</summary>
public class UiInventoryTests
{
    [AvaloniaFact]
    public void Writes_the_commands_and_settings_a_user_can_operate()
    {
        using var h = new Harness();
        var inventory = new
        {
            commands = h.Services.Commands.All.Select(c => c.Id).Order(StringComparer.Ordinal).ToList(),
            settings = UiCoverage.SettingPaths(UiCoverage.Snapshot(new AppSettings())).Order(StringComparer.Ordinal).ToList(),
        };
        inventory.commands.ShouldNotBeEmpty();
        inventory.settings.ShouldNotBeEmpty();
        var folder = Path.GetDirectoryName(UiCoverage.Folder)!;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "inventory.json"), JsonSerializer.Serialize(inventory, new JsonSerializerOptions { WriteIndented = true }));
    }
}
