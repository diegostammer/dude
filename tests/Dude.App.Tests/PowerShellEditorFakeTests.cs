using System.ComponentModel;
using System.IO.Pipelines;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Scripting;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The other end of a language server or debug adapter connection, in the test: each message the client sends is
/// handed to <c>handle</c> (on its own task, so a handler may wait), and what the test sends reaches the client.
/// </summary>
internal sealed class FakeScriptPeer : IDisposable
{
    private readonly Pipe _toClient = new();
    private readonly Pipe _toServer = new();
    private readonly MessageChannel _channel;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stream _clientInput;
    private readonly Stream _clientOutput;

    public FakeScriptPeer(Func<FakeScriptPeer, JsonObject, Task> handle)
    {
        _clientInput = _toClient.Reader.AsStream();
        _clientOutput = _toServer.Writer.AsStream();
        _channel = new MessageChannel(_toServer.Reader.AsStream(), _toClient.Writer.AsStream());
        _ = Task.Run(async () =>
        {
            try
            {
                while (await _channel.ReadAsync(_stop.Token) is { } message)
                {
                    Received.Enqueue(message);
                    _ = Task.Run(() => handle(this, message));
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>Every message the client sent, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<JsonObject> Received { get; } = new();

    /// <summary>The client sent a request or notification of this method (language server) or command (debug adapter).</summary>
    public bool Got(string name) => Received.Any(m => (string?)m["method"] == name || (string?)m["command"] == name);

    /// <summary>Waits (off the UI thread) until the client sent <paramref name="name"/>.</summary>
    public async Task WaitFor(string name)
    {
        for (var i = 0; i < 2000 && !Got(name); i++)
        {
            await Task.Delay(10);
        }
    }

    public LanguageClient Language() => new(_clientInput, _clientOutput, this);

    public DebugAdapterClient Adapter() => new(_clientInput, _clientOutput, this);

    public async Task Send(JsonObject message)
    {
        await _writing.WaitAsync();
        try
        {
            await _channel.WriteAsync(message);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>A language server's answer to a request.</summary>
    public Task Result(JsonObject request, JsonNode? result) =>
        Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result });

    /// <summary>A language server's notification.</summary>
    public Task Notify(string method, JsonObject parameters) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    /// <summary>A debug adapter's answer to a request.</summary>
    public Task Reply(JsonObject request, JsonObject? body = null, bool success = true) => Send(new JsonObject
    {
        ["seq"] = 0,
        ["type"] = "response",
        ["request_seq"] = request["seq"]!.DeepClone(),
        ["command"] = request["command"]!.DeepClone(),
        ["success"] = success,
        ["message"] = success ? null : "refused",
        ["body"] = body,
    });

    /// <summary>A debug adapter's event.</summary>
    public Task Event(string name, JsonObject? body = null) => Send(new JsonObject { ["seq"] = 0, ["type"] = "event", ["event"] = name, ["body"] = body });

    /// <summary>The server goes away: the client reads the end of its input.</summary>
    public void End() => _toClient.Writer.Complete();

    /// <summary>The client let go of the connection (it owns the peer, as it owns a server's process).</summary>
    public void Dispose()
    {
        _stop.Cancel();
        End();
    }
}

/// <summary>
/// The PowerShell editor against fake PowerShell Editor Services: a language server that cannot start, ends or
/// answers, problems of other files, and debugging sessions that fail, pause early or are stopped while starting.
/// </summary>
public class PowerShellEditorFakeTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    /// <summary>A debug adapter that answers everything; <paramref name="special"/> handles a request first (true: handled).</summary>
    private static FakeScriptPeer Adapter(string otherPath, Func<FakeScriptPeer, JsonObject, Task<bool>>? special = null) => new(async (p, m) =>
    {
        if (special is not null && await special(p, m))
        {
            return;
        }

        switch ((string?)m["command"])
        {
            case "launch":
                await p.Reply(m);
                await p.Event("initialized");
                break;
            case "setBreakpoints":
                await p.Reply(m, new JsonObject { ["breakpoints"] = new JsonArray() });
                break;
            case "stackTrace":
                await p.Reply(m, new JsonObject
                {
                    ["stackFrames"] = new JsonArray(new JsonObject { ["id"] = 1, ["name"] = "Helper", ["source"] = new JsonObject { ["path"] = otherPath }, ["line"] = 3 }),
                });
                break;
            case "scopes":
                await p.Reply(m, new JsonObject { ["scopes"] = new JsonArray(new JsonObject { ["name"] = "Script", ["variablesReference"] = 5 }) });
                break;
            case "variables":
                await p.Reply(m, new JsonObject { ["variables"] = new JsonArray(new JsonObject { ["name"] = "$answer", ["value"] = "42", ["type"] = "int" }) });
                break;
            default:
                await p.Reply(m);
                break;
        }
    });

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_language_server_that_cannot_start_or_ends_at_once_leaves_the_script_without_help()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var language = h.Services.PowerShell;
        language.StartServer = _ => throw new Win32Exception("pwsh cannot be started");
        var u = new User(h);
        var file = h.OpenScript("lonely.ps1", "Get-Date\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        await Until(() => script.LanguageStatus == T("PowerShell.ServerFailed"), "the failed start");

        // Without a server there is no help under the pointer, and no completion.
        u.Hover(view.Editor.TextArea.TextView, view.At(1, 3));
        Harness.Pump();
        view.FindControl<Popup>("HoverPopup")!.IsOpen.ShouldBeFalse();
        (await script.HoverAsync(2)).ShouldBeNull();

        // The settings change: the next server ends before it answers, while the editor shows another script.
        using var gone = new FakeScriptPeer((_, _) => Task.CompletedTask);
        gone.End();
        var started = 0;
        language.StartServer = _ =>
        {
            started++;
            return gone.Language();
        };
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        u.Fill(T("Settings.EditorServicesPath"), Path.Combine(PowerShellForTests.EditorServices, "PowerShellEditorServices"));
        await Until(() => started == 1 && script.LanguageStatus == T("PowerShell.ServerFailed"), "the server that ended");
        script.Problems.ShouldBeEmpty();

        // An editor that let its script go shows no help; the script still follows a restarted server.
        h.ViewModel.Factory.Show(file);
        var detached = h.ScriptView();
        language.Restart();
        await Until(() => started == 2 && script.LanguageStatus == T("PowerShell.ServerFailed"), "the restarted server that ended");
        detached.DataContext = null;
        await detached.ShowHoverAsync(new Point(5, 5));
        detached.FindControl<Popup>("HoverPopup")!.IsOpen.ShouldBeFalse();

        // A script open in no editor at all follows a restarted server too.
        var alone = new PowerShellScriptViewModel(new FileDocumentViewModel("alone", file.Path), h.Services, (_, _) => { });
        await alone.OpenAsync();
        language.Restart();
        await Until(() => started == 3 && script.LanguageStatus == T("PowerShell.ServerFailed") && alone.LanguageStatus == T("PowerShell.ServerFailed"), "the second server that ended");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task Help_and_problems_come_from_the_language_server_for_this_script_only()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        using var server = new FakeScriptPeer(async (p, m) =>
        {
            switch ((string?)m["method"])
            {
                case "initialize":
                    await p.Result(m, new JsonObject());
                    break;
                case "textDocument/completion":
                    // Items without a text edit: the word before the caret is what they replace.
                    await p.Result(m, new JsonArray(new JsonObject { ["label"] = "Get-Date" }, new JsonObject { ["label"] = "Get-Disk" }));
                    break;
                case "textDocument/hover":
                    await p.Result(m, new JsonObject { ["contents"] = "Gets the date." });
                    break;
            }
        });
        h.Services.PowerShell.StartServer = _ => server.Language();
        var u = new User(h);
        var file = h.OpenScript("helped.ps1", "Get-Date\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        await Until(() => script.LanguageStatus is null && server.Got("textDocument/didOpen"), "the language server");

        // Problems of another file are not this script's; its own are listed.
        JsonObject Problems(string path, string message) => new()
        {
            ["uri"] = LanguageClient.UriOf(path),
            ["diagnostics"] = new JsonArray(new JsonObject
            {
                ["range"] = new JsonObject { ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 }, ["end"] = new JsonObject { ["line"] = 0, ["character"] = 3 } },
                ["severity"] = 2,
                ["message"] = message,
            }),
        };
        var other = Path.Combine(h.Root, "other.ps1");
        File.WriteAllText(other, "gci\n");
        var alone = new PowerShellScriptViewModel(new FileDocumentViewModel("alone", other), h.Services, (_, _) => { });
        await alone.OpenAsync();
        await server.Notify("textDocument/publishDiagnostics", Problems(other, "elsewhere"));
        await server.Notify("textDocument/publishDiagnostics", Problems(file.Path!, "here"));
        await Until(() => script.Problems.Count == 1 && alone.Problems.Count == 1, "the scripts' problems");
        script.Problems.Single().Message.ShouldBe("here");
        alone.Problems.Single().Message.ShouldBe("elsewhere");

        // Ctrl+Space lists what fits the word; a second Ctrl+Space opens the list again.
        u.ClickToEnd(view);
        u.Type("Get-D");
        u.Press(PhysicalKey.Space, Ctrl);
        await Until(() => view.CompletionList() is { } list && list.CompletionData.Count == 2, "the completion list");
        var first = view.Completion;
        u.Press(PhysicalKey.Space, Ctrl);
        await Until(() => view.Completion is { } again && again != first, "the completion list again");
        view.Completion!.StartOffset.ShouldBe(file.Text.LastIndexOf("Get-D", StringComparison.Ordinal));
        u.Press(PhysicalKey.Escape);

        // Help under the pointer: the server's text; below the last line there is nothing to explain.
        var popup = view.FindControl<Popup>("HoverPopup")!;
        u.Hover(view.Editor.TextArea.TextView, view.At(1, 3));
        await Until(() => popup.IsOpen, "the hover help");
        view.FindControl<SelectableTextBlock>("HoverText")!.Text!.ShouldContain("Gets the date.");
        popup.IsOpen = false;
        var textView = view.Editor.TextArea.TextView;
        u.Hover(textView, new Point(5, textView.Bounds.Height - 2));
        await view.ShowHoverAsync(new Point(5, textView.Bounds.Height - 2));
        popup.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_debug_adapter_that_cannot_start_or_launch_ends_the_session_with_the_reason()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var language = h.Services.PowerShell;
        var u = new User(h);
        var file = h.OpenScript("fails.ps1", "'one'\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;

        // The debug adapter's process cannot start.
        language.StartDebugger = (_, _) => throw new Win32Exception("no adapter here");
        u.Click(view.Editor);
        u.Press(PhysicalKey.F5);
        await Until(() => script.DebugStatus == "no adapter here", "the start failure");
        script.DebugStatusIsError.ShouldBeTrue();
        script.IsDebugging.ShouldBeFalse();

        // The adapter refuses to launch the script.
        using var refusing = Adapter(file.Path!, async (p, m) =>
        {
            if ((string?)m["command"] != "launch")
            {
                return false;
            }

            await p.Reply(m, success: false);
            return true;
        });
        language.StartDebugger = (_, _) => refusing.Adapter();
        u.Click(T("PowerShell.Debug"));
        await Until(() => !script.IsDebugging && script.DebugStatus == T("PowerShell.DebugFailed"), "the refused launch");
        script.DebugStatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_debugged_script_paused_in_another_file_shows_its_scope_and_a_failed_step_ends_the_session()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("main.ps1", "'one'\n'two'\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        var helper = Path.Combine(h.Root, "helper.ps1");
        using var adapter = Adapter(helper, async (p, m) =>
        {
            if ((string?)m["command"] != "next")
            {
                return false;
            }

            await p.Reply(m, success: false);
            return true;
        });
        h.Services.PowerShell.StartDebugger = (_, _) => adapter.Adapter();

        // Not debugging: the step keys do nothing.
        u.Click(view.Editor);
        u.Press(PhysicalKey.F10);
        script.IsDebugging.ShouldBeFalse();

        // Running: F5 does not start a second session, and a step waits for a pause.
        u.Press(PhysicalKey.F5);
        await Until(() => script.IsDebugging && script.DebugStatus == T("PowerShell.DebugRunning"), "the running script");
        u.Press(PhysicalKey.F5);
        u.Press(PhysicalKey.F10);
        Harness.Pump();
        adapter.Received.Count(m => (string?)m["command"] == "launch").ShouldBe(1);
        adapter.Got("next").ShouldBeFalse();

        // Paused in another file: no line of this one is marked, and the scope is the first there is.
        await adapter.Event("stopped", new JsonObject { ["reason"] = "breakpoint", ["threadId"] = 1 });
        await Until(() => script.IsPaused && script.Variables.Count == 1, "the pause");
        script.CurrentLine.ShouldBeNull();
        script.SelectedScope!.Name.ShouldBe("Script");
        script.Variables.Single().Name.ShouldBe("$answer");

        // The adapter refuses the step: the session ends with the failure.
        u.Click(view.Editor);
        u.Press(PhysicalKey.F10);
        await Until(() => !script.IsDebugging, "the failed step");
        script.DebugStatus.ShouldBe(T("PowerShell.DebugFailed"));
        script.DebugStatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_script_that_pauses_before_its_start_completes_stays_paused()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("early.ps1", "'one'\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        using var adapter = Adapter(file.Path!, async (p, m) =>
        {
            if ((string?)m["command"] != "configurationDone")
            {
                return false;
            }

            // The pause arrives, and is shown, before the configuration is acknowledged.
            await p.Event("stopped", new JsonObject { ["reason"] = "entry", ["threadId"] = 1 });
            await p.WaitFor("variables");
            await p.Reply(m);
            return true;
        });
        h.Services.PowerShell.StartDebugger = (_, _) => adapter.Adapter();
        u.Click(T("PowerShell.Debug"));
        await Until(() => script.IsPaused && adapter.Received.Any(m => (string?)m["command"] == "configurationDone"), "the early pause");
        await Until(() => script.CurrentLine == 3 && script.DebugStatus == Dude.App.Localization.Loc.Instance.Format("PowerShell.Paused", "entry"), "the paused line");
        u.Click(view.Editor);
        u.Press(PhysicalKey.F5, RawInputModifiers.Shift);
        await Until(() => !script.IsDebugging, "the stopped session");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_session_stopped_while_it_starts_ignores_what_the_adapter_still_reports()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("stopped.ps1", "'one'\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        var launch = new TaskCompletionSource();
        var configured = new TaskCompletionSource();
        using var adapter = Adapter(file.Path!, async (p, m) =>
        {
            switch ((string?)m["command"])
            {
                case "launch":
                    // The launch is answered only once the session is being stopped.
                    await launch.Task;
                    return false;
                case "configurationDone":
                    await p.Reply(m);
                    configured.TrySetResult();
                    return true;
                case "disconnect":
                    launch.TrySetResult();
                    await configured.Task;

                    // A pause reported after the stop is not shown.
                    await p.Event("stopped", new JsonObject { ["reason"] = "breakpoint", ["threadId"] = 1 });
                    await p.WaitFor("stackTrace");
                    await Task.Delay(200);
                    await p.Reply(m);
                    return true;
                default:
                    return false;
            }
        });
        h.Services.PowerShell.StartDebugger = (_, _) => adapter.Adapter();
        u.Click(T("PowerShell.Debug"));
        await Until(() => script.IsDebugging && adapter.Got("launch"), "the launch");
        u.Click(view.Editor);
        u.Press(PhysicalKey.F5, RawInputModifiers.Shift);
        await Until(() => adapter.Got("disconnect") && configured.Task.IsCompleted && adapter.Got("stackTrace"), "the stop");
        await Task.Delay(500);
        Harness.Pump();
        script.IsDebugging.ShouldBeFalse();
        script.IsPaused.ShouldBeFalse();
        script.Stack.ShouldBeEmpty();
        script.DebugStatus.ShouldBe(T("PowerShell.DebugStopped"));
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_script_without_a_session_or_a_path_ignores_frames_scopes_and_debugging()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var file = h.OpenScript("idle.ps1", "'one'\n'two'\n");
        var script = file.PowerShell!;

        // A frame or scope chosen with no session: the frame's line in this file is marked, nothing is asked.
        script.SelectedFrame = new ScriptFrameRow(new DebugFrameInfo(1, "<ScriptBlock>", file.Path, 2));
        script.CurrentLine.ShouldBe(2);
        script.Scopes.ShouldBeEmpty();
        script.SelectedScope = new DebugScopeInfo("Local", 1, false);
        script.Variables.ShouldBeEmpty();

        // A script of a file that has no path yet cannot be debugged.
        var untitled = new PowerShellScriptViewModel(new FileDocumentViewModel("untitled", null), h.Services, (_, _) => { });
        await untitled.StartDebuggingAsync();
        untitled.IsDebugging.ShouldBeFalse();
        untitled.DebugStatus.ShouldBeNull();
    }
}
