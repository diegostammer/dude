using System.Globalization;
using System.Text.Json.Nodes;

namespace Dude.Core.Scripting;

/// <summary>Why a debugged script paused ("breakpoint", "step", "pause", …) and on which thread.</summary>
public sealed record DebugStopped(string Reason, int ThreadId);

/// <summary>A frame of the paused script's call stack; <see cref="Line"/> is 1-based.</summary>
public sealed record DebugFrameInfo(int Id, string Name, string? Path, int Line);

/// <summary>A group of variables of a frame (local, script, global…); <see cref="Expensive"/> ones are slow to read.</summary>
public sealed record DebugScopeInfo(string Name, int Reference, bool Expensive);

/// <summary>A variable: its value as text, its type, and a reference to its members (0 when it has none).</summary>
public sealed record DebugVariableInfo(string Name, string Value, string? Type, int Reference);

/// <summary>
/// DUDE's small Debug Adapter Protocol client: launch a script, set breakpoints, continue and step, read the call
/// stack, scopes and variables, and end the session — what the PowerShell debugger needs from PowerShell Editor
/// Services. Lines and columns are 1-based. Requests the adapter sends (such as running in a terminal) are refused.
/// </summary>
public sealed class DebugAdapterClient : RpcClient
{
    private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DebugAdapterClient(Stream fromAdapter, Stream toAdapter, IDisposable? owner = null)
        : base(fromAdapter, toAdapter, owner)
    {
        Closed += (_, _) => _initialized.TrySetException(new ScriptServiceException("The connection was closed."));
        StartReading();
    }

    /// <summary>The script paused (raised on a background thread).</summary>
    public event EventHandler<DebugStopped>? Stopped;

    /// <summary>The script ended (raised on a background thread).</summary>
    public event EventHandler? Terminated;

    /// <summary>Text the script or the adapter wrote: its category ("stdout", "console", …) and the text.</summary>
    public event EventHandler<(string Category, string Output)>? Output;

    /// <summary>Completes when the adapter says it is ready for breakpoints.</summary>
    public Task Initialized => _initialized.Task;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => CallAsync("initialize", new JsonObject
    {
        ["clientID"] = "dude",
        ["clientName"] = "DUDE",
        ["adapterID"] = "powershell",
        ["linesStartAt1"] = true,
        ["columnsStartAt1"] = true,
        ["pathFormat"] = "path",
        ["supportsVariableType"] = true,
    }, cancellationToken);

    /// <summary>Starts <paramref name="script"/> in <paramref name="folder"/> (it waits for the configuration to be done).</summary>
    public Task LaunchAsync(string script, string folder, CancellationToken cancellationToken = default) => CallAsync("launch", new JsonObject
    {
        ["name"] = "DUDE",
        ["type"] = "PowerShell",
        ["request"] = "launch",
        ["script"] = script,
        ["cwd"] = folder,
        ["args"] = new JsonArray(),
        ["createTemporaryIntegratedConsole"] = false,
    }, cancellationToken);

    /// <summary>Replaces the breakpoints of <paramref name="path"/>; returns the lines the adapter accepted.</summary>
    public async Task<IReadOnlyList<int>> SetBreakpointsAsync(string path, IEnumerable<int> lines, CancellationToken cancellationToken = default)
    {
        var body = await CallAsync("setBreakpoints", new JsonObject
        {
            ["source"] = new JsonObject { ["path"] = path },
            ["breakpoints"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject { ["line"] = l })]),
        }, cancellationToken).ConfigureAwait(false);
        return [.. Items(body, "breakpoints").Where(b => (bool?)b["verified"] ?? false).Select(b => (int)b["line"]!)];
    }

    public Task ConfigurationDoneAsync(CancellationToken cancellationToken = default) => CallAsync("configurationDone", null, cancellationToken);

    public Task ContinueAsync(int threadId, CancellationToken cancellationToken = default) => CallAsync("continue", Thread(threadId), cancellationToken);

    public Task StepOverAsync(int threadId, CancellationToken cancellationToken = default) => CallAsync("next", Thread(threadId), cancellationToken);

    public Task StepIntoAsync(int threadId, CancellationToken cancellationToken = default) => CallAsync("stepIn", Thread(threadId), cancellationToken);

    public Task StepOutAsync(int threadId, CancellationToken cancellationToken = default) => CallAsync("stepOut", Thread(threadId), cancellationToken);

    public async Task<IReadOnlyList<DebugFrameInfo>> StackTraceAsync(int threadId, CancellationToken cancellationToken = default)
    {
        var body = await CallAsync("stackTrace", Thread(threadId), cancellationToken).ConfigureAwait(false);
        return [.. Items(body, "stackFrames").Select(f => new DebugFrameInfo((int)f["id"]!, (string?)f["name"] ?? string.Empty, (string?)f["source"]?["path"], (int?)f["line"] ?? 0))];
    }

    public async Task<IReadOnlyList<DebugScopeInfo>> ScopesAsync(int frameId, CancellationToken cancellationToken = default)
    {
        var body = await CallAsync("scopes", new JsonObject { ["frameId"] = frameId }, cancellationToken).ConfigureAwait(false);
        return [.. Items(body, "scopes").Select(s => new DebugScopeInfo((string?)s["name"] ?? string.Empty, (int)s["variablesReference"]!, (bool?)s["expensive"] ?? false))];
    }

    public async Task<IReadOnlyList<DebugVariableInfo>> VariablesAsync(int reference, CancellationToken cancellationToken = default)
    {
        var body = await CallAsync("variables", new JsonObject { ["variablesReference"] = reference }, cancellationToken).ConfigureAwait(false);
        return [.. Items(body, "variables").Select(v => new DebugVariableInfo((string?)v["name"] ?? string.Empty, (string?)v["value"] ?? string.Empty, (string?)v["type"], (int?)v["variablesReference"] ?? 0))];
    }

    /// <summary>Ends the session (and the script, when it still runs).</summary>
    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        CallAsync("disconnect", new JsonObject { ["terminateDebuggee"] = true }, cancellationToken);

    private static JsonObject Thread(int threadId) => new() { ["threadId"] = threadId };

    private static IEnumerable<JsonObject> Items(JsonNode? body, string name) => (body?[name] as JsonArray ?? []).OfType<JsonObject>();

    private async Task<JsonNode?> CallAsync(string command, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var seq = NextId();
        return await RequestAsync(seq, new JsonObject { ["seq"] = seq, ["type"] = "request", ["command"] = command, ["arguments"] = arguments }, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task HandleAsync(JsonObject message)
    {
        switch ((string?)message["type"])
        {
            case "response":
                var success = (bool?)message["success"] ?? false;
                Complete(((int?)message["request_seq"] ?? 0).ToString(CultureInfo.InvariantCulture), message["body"], success ? null : (string?)message["message"] ?? "error");
                break;
            case "request":
                await SendAsync(new JsonObject
                {
                    ["seq"] = NextId(),
                    ["type"] = "response",
                    ["request_seq"] = message["seq"]?.DeepClone(),
                    ["command"] = message["command"]?.DeepClone(),
                    ["success"] = false,
                    ["message"] = "DUDE does not support this request.",
                }).ConfigureAwait(false);
                break;
            case "event":
                OnEvent((string?)message["event"], message["body"]);
                break;
        }
    }

    private void OnEvent(string? name, JsonNode? body)
    {
        switch (name)
        {
            case "initialized":
                _initialized.TrySetResult();
                break;
            case "stopped":
                Stopped?.Invoke(this, new DebugStopped((string?)body?["reason"] ?? string.Empty, (int?)body?["threadId"] ?? 1));
                break;
            case "terminated" or "exited":
                Terminated?.Invoke(this, EventArgs.Empty);
                break;
            case "output":
                Output?.Invoke(this, ((string?)body?["category"] ?? "console", (string?)body?["output"] ?? string.Empty));
                break;
        }
    }
}
