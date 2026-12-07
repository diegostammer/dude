using Dude.Core.Scripting;

namespace Dude.Core.Tests;

/// <summary>Finding PowerShell 7 and PowerShell Editor Services, and real sessions with PSES as language server and debug adapter.</summary>
public class PowerShellToolsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Folder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dude-ps-tests", Guid.NewGuid().ToString("N"))).FullName;

    private static PowerShellSetup Real => new(PowerShellForTests.Pwsh, PowerShellForTests.EditorServices);

    [Fact]
    [Feature("EDIT-0014")]
    public void PowerShell_is_found_where_configured_or_on_the_path()
    {
        var folder = Folder();
        var pwsh = Path.Combine(folder, "pwsh");
        File.WriteAllText(pwsh, string.Empty);
        File.WriteAllText(Path.Combine(folder, "pwsh.exe"), string.Empty);
        PowerShellTools.FindExecutable(pwsh, null, windows: false).ShouldBe(pwsh);
        PowerShellTools.FindExecutable(Path.Combine(folder, "missing"), folder, windows: false).ShouldBeNull("a configured path is not second-guessed");
        PowerShellTools.FindExecutable(" ", "/nowhere" + Path.PathSeparator + folder, windows: false).ShouldBe(pwsh);
        PowerShellTools.FindExecutable(null, folder, windows: true).ShouldBe(Path.Combine(folder, "pwsh.exe"));
        PowerShellTools.FindExecutable(null, null, windows: false).ShouldBeNull();
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Editor_services_are_found_from_the_release_folder_or_its_module_folder()
    {
        var bundle = Folder();
        var module = Directory.CreateDirectory(Path.Combine(bundle, "PowerShellEditorServices")).FullName;
        File.WriteAllText(Path.Combine(module, "Start-EditorServices.ps1"), string.Empty);
        PowerShellTools.FindEditorServices(bundle + Path.DirectorySeparatorChar).ShouldBe(bundle);
        PowerShellTools.FindEditorServices(module).ShouldBe(bundle);
        PowerShellTools.FindEditorServices(Folder()).ShouldBeNull();
        PowerShellTools.FindEditorServices(null).ShouldBeNull();
        PowerShellTools.FindEditorServices(string.Empty).ShouldBeNull();
        PowerShellTools.StartScript(bundle).ShouldBe(Path.Combine(module, "Start-EditorServices.ps1"));
        new PowerShellSetup("pwsh", null).IsComplete.ShouldBeFalse();
        new PowerShellSetup(null, bundle).IsComplete.ShouldBeFalse();
    }

    [Fact]
    [Feature("EDIT-0014")]
    public void Editor_services_start_over_standard_input_and_output()
    {
        PowerShellTools.Quote("it's").ShouldBe("'it''s'");
        Should.Throw<InvalidOperationException>(() => PowerShellTools.StartInfo(new PowerShellSetup("pwsh", null), "/logs", debugOnly: false));
        var language = PowerShellTools.StartInfo(new PowerShellSetup("/bin/pwsh", "/pses"), "/logs", debugOnly: false);
        language.FileName.ShouldBe("/bin/pwsh");
        language.WorkingDirectory.ShouldBeEmpty();
        language.ArgumentList.Take(4).ShouldBe(["-NoLogo", "-NoProfile", "-NonInteractive", "-Command"]);
        language.ArgumentList[4].ShouldStartWith("& '" + PowerShellTools.StartScript("/pses") + "'");
        language.ArgumentList[4].ShouldEndWith("-Stdio");
        var debug = PowerShellTools.StartInfo(new PowerShellSetup("/bin/pwsh", "/pses"), "/logs", debugOnly: true, "/work");
        debug.ArgumentList[4].ShouldEndWith("-Stdio -DebugServiceOnly");
        debug.WorkingDirectory.ShouldBe("/work");
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task What_editor_services_write_to_standard_error_never_fills_its_pipe()
    {
        // A stand-in for PSES that writes far more to standard error than a pipe holds, then leaves a mark: it gets there
        // only when its standard error is read.
        var folder = Folder();
        var module = Directory.CreateDirectory(Path.Combine(folder, "PowerShellEditorServices")).FullName;
        var mark = Path.Combine(folder, "done");
        File.WriteAllText(Path.Combine(module, "Start-EditorServices.ps1"),
            $"1..2000 | ForEach-Object {{ [Console]::Error.WriteLine('x' * 100) }}\nSet-Content -LiteralPath {PowerShellTools.Quote(mark)} -Value done\n");
        await using var client = PowerShellTools.StartLanguageServer(new PowerShellSetup(PowerShellForTests.Pwsh, folder), Path.Combine(folder, "logs"), folder);
        for (var i = 0; i < 600 && !File.Exists(mark); i++)
        {
            await Task.Delay(100, Ct);
        }

        File.Exists(mark).ShouldBeTrue("standard error was read");
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_language_server_completes_explains_and_finds_problems()
    {
        var folder = Folder();
        var script = Path.Combine(folder, "s.ps1");
        File.WriteAllText(script, string.Empty);
        await using var client = PowerShellTools.StartLanguageServer(Real, Path.Combine(folder, "logs"), folder);
        var published = new List<PublishedDiagnostics>();
        client.DiagnosticsPublished += (_, d) =>
        {
            lock (published)
            {
                published.Add(d);
            }
        };
        await client.InitializeAsync(folder, Ct);
        await client.OpenAsync(script, "Write-Output 1\nGet-Ch\ngci\n");

        var items = await client.CompleteAsync(script, 1, 6, Ct);
        items.Any(i => i.Label == "Get-ChildItem" && i.Range == (1, 0, 1, 6)).ShouldBeTrue();
        (await client.HoverAsync(script, 0, 3, Ct))!.ShouldContain("Write-Output");
        for (var i = 0; i < 300 && !Has(); i++)
        {
            await Task.Delay(100, Ct);
        }

        Has().ShouldBeTrue("PSScriptAnalyzer warns about the alias");
        await client.ShutdownAsync(Ct);

        bool Has()
        {
            lock (published)
            {
                return published.Any(p => p.Path == script && p.Diagnostics.Any(d => d.Code == "PSAvoidUsingCmdletAliases" && d.Line == 2));
            }
        }
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_debug_adapter_stops_at_breakpoints_steps_and_shows_variables()
    {
        var folder = Folder();
        var script = Path.Combine(folder, "d.ps1");
        File.WriteAllText(script, "function Twice($n) {\n  $n * 2\n}\n$greeting = 'hello'\n$y = Twice 21\nWrite-Output \"$greeting $y\"\n");
        await using var client = PowerShellTools.StartDebugAdapter(Real, Path.Combine(folder, "logs"), folder);
        var stopped = new SemaphoreSlim(0);
        var ended = new TaskCompletionSource();
        client.Stopped += (_, _) => stopped.Release();
        client.Terminated += (_, _) => ended.TrySetResult();
        await client.InitializeAsync(Ct);
        await client.LaunchAsync(script, folder, Ct);
        await client.Initialized.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        (await client.SetBreakpointsAsync(script, [5], Ct)).ShouldBe([5]);
        await client.ConfigurationDoneAsync(Ct);
        (await stopped.WaitAsync(TimeSpan.FromSeconds(60), Ct)).ShouldBeTrue();

        var top = (await client.StackTraceAsync(1, Ct))[0];
        top.Line.ShouldBe(5);
        top.Path.ShouldBe(script);
        var local = (await client.ScopesAsync(top.Id, Ct)).First(s => s.Name == "Local");
        var variables = await client.VariablesAsync(local.Reference, Ct);
        variables.Any(v => v.Name == "$greeting" && v.Value == "\"hello\"").ShouldBeTrue(string.Join(", ", variables));

        await client.StepIntoAsync(1, Ct);
        (await stopped.WaitAsync(TimeSpan.FromSeconds(60), Ct)).ShouldBeTrue();
        (await client.StackTraceAsync(1, Ct))[0].Line.ShouldBeLessThan(4, "inside Twice");
        await client.StepOverAsync(1, Ct);
        (await stopped.WaitAsync(TimeSpan.FromSeconds(60), Ct)).ShouldBeTrue();
        await client.StepOutAsync(1, Ct);
        (await stopped.WaitAsync(TimeSpan.FromSeconds(60), Ct)).ShouldBeTrue();
        await client.ContinueAsync(1, Ct);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await client.DisconnectAsync(Ct);
    }
}
