using CommunityToolkit.Mvvm.ComponentModel;

namespace Dude.App.ViewModels;

/// <summary>The line breaks a file is saved with: its own when opened (or its .editorconfig's), else the one chosen.</summary>
public sealed partial class FileDocumentViewModel
{
    public static IReadOnlyList<string> LineBreakChoices { get; } = ["LF", "CRLF", "CR"];

    /// <summary>"LF", "CRLF" or "CR".</summary>
    [ObservableProperty] public partial string LineBreak { get; set; } = "LF";

    partial void OnLineBreakChanged(string value)
    {
        if (!_loading)
        {
            IsModified = true;
        }
    }

    /// <summary>The line breaks a text uses (the first kind found), LF when it has none.</summary>
    public static string LineBreakOf(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "CRLF" : text.Contains('\r', StringComparison.Ordinal) ? "CR" : "LF";
}
