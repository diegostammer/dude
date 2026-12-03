using Avalonia.Controls;
using Avalonia.Input;
using Dude.App.Services;

namespace Dude.App.Tests;

/// <summary>
/// The operating system's file pickers, answered by the test the way a user would answer them: the next file(s) or
/// folder to choose, or nothing (cancelled). Every question asked is remembered.
/// </summary>
public sealed class FakeFileDialogs : IFileDialogs
{
    public Queue<IReadOnlyList<string>> Files { get; } = new();

    public Queue<string?> Folders { get; } = new();

    public Queue<string?> SaveAs { get; } = new();

    public List<string> Asked { get; } = [];

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool multiple)
    {
        Asked.Add(title);
        return Task.FromResult(Files.Count > 0 ? Files.Dequeue() : []);
    }

    public Task<string?> OpenFolderAsync(string title)
    {
        Asked.Add(title);
        return Task.FromResult(Folders.Count > 0 ? Folders.Dequeue() : null);
    }

    public Task<string?> SaveFileAsync(string title, string suggestedName)
    {
        Asked.Add(title + ": " + suggestedName);
        return Task.FromResult(SaveAs.Count > 0 ? SaveAs.Dequeue() : null);
    }
}

/// <summary>User steps shared by the shell, keyboard and settings end-to-end tests.</summary>
public static class ShellUserExtensions
{
    /// <summary>Opens the palette with its shortcut, types <paramref name="text"/> and presses Enter on the first result.</summary>
    public static void RunFromPalette(this User u, string text)
    {
        u.Press(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.Type(text);
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Types a number into a number box and confirms it with Enter.</summary>
    public static void SetNumber(this User u, string name, double value)
    {
        u.TypeInto(u.Find<NumericUpDown>(name), value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Types into a text box and moves on with Tab, as a user leaves a field.</summary>
    public static void Fill(this User u, string name, string text)
    {
        u.TypeInto(u.Find<TextBox>(name), text);
        u.Press(PhysicalKey.Tab);
    }

    /// <summary>Opens the settings tab with its shortcut and clicks the page called <paramref name="page"/>.</summary>
    public static void OpenSettingsPage(this User u, string page)
    {
        u.Press(PhysicalKey.Comma, RawInputModifiers.Control);
        var list = u.Find<ListBox>(Localization.Loc.Instance["Settings.Tab"]);
        var index = list.Items.Cast<ViewModels.SettingsPage>().ToList().FindIndex(p => p.Title == page);
        u.Click(list.ContainerFromIndex(index) ?? throw new InvalidOperationException($"No settings page \"{page}\"."));
    }
}
