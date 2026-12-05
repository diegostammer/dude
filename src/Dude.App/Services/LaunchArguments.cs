namespace Dude.App.Services;

/// <summary>
/// The arguments a second launch hands to the running instance (which carries them out with
/// <see cref="ViewModels.MainWindowViewModel.HandleCommandLineAsync"/>).
/// </summary>
public static class LaunchArguments
{
    /// <summary>
    /// Makes the paths in <paramref name="args"/> absolute against <paramref name="workingDirectory"/>, so the running
    /// instance (which has its own working directory) finds them.
    /// </summary>
    public static IReadOnlyList<string> Absolute(IReadOnlyList<string> args, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var isPath = !arg.StartsWith('-') && (i == 0 || args[i - 1] is not ("--config-dir" or "--lang" or "--log-level" or "--screenshot" or "--diagram"));
            result.Add(isPath ? Path.GetFullPath(arg, workingDirectory) : arg);
        }

        return result;
    }
}
