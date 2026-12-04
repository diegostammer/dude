namespace Dude.App.ViewModels;

/// <summary>A console result (rows or a plan) in a document tab of its own.</summary>
public sealed class ResultDocumentViewModel(ResultTabViewModel result, string sourceName)
    : DudeDocument(KindName, $"{KindName}:{Guid.NewGuid():N}", $"{sourceName} · {result.Title}")
{
    public const string KindName = "result";

    public ResultTabViewModel Result => result;

    /// <summary>Each result opens a tab of its own.</summary>
    public override string ObjectKey => Id;
}
