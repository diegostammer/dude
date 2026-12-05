using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dude.Core.Scripting;

/// <summary>How serious a problem in a script is.</summary>
public enum ScriptSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3,
    Hint = 4,
}

/// <summary>A problem a language server found in a script; lines and columns are 0-based.</summary>
public sealed record ScriptDiagnostic(int Line, int Column, int EndLine, int EndColumn, ScriptSeverity Severity, string Message, string? Source, string? Code);

/// <summary>The problems of one file, as the server published them (they replace the file's earlier ones).</summary>
public sealed record PublishedDiagnostics(string Path, IReadOnlyList<ScriptDiagnostic> Diagnostics);

/// <summary>
/// A completion suggestion: <see cref="Label"/> to show, <see cref="InsertText"/> to insert. When the server says what
/// it replaces, <see cref="Range"/> holds it as 0-based (line, column, end line, end column).
/// </summary>
public sealed record CompletionEntry(string Label, string InsertText, string? Detail, int Kind, (int Line, int Column, int EndLine, int EndColumn)? Range);

/// <summary>
/// DUDE's small Language Server Protocol client: initialize, open, change and close documents (whole text), completion,
/// hover and published diagnostics — what the PowerShell editor needs from PowerShell Editor Services. Requests the
/// server sends are answered with empty results.
/// </summary>
public sealed class LanguageClient : RpcClient
{
    private readonly ConcurrentDictionary<string, int> _versions = new(StringComparer.Ordinal);

    public LanguageClient(Stream fromServer, Stream toServer, IDisposable? owner = null)
        : base(fromServer, toServer, owner) => StartReading();

    /// <summary>The server published a file's problems (raised on a background thread).</summary>
    public event EventHandler<PublishedDiagnostics>? DiagnosticsPublished;

    public static string UriOf(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

    /// <summary>Starts the session: the client's capabilities, then "initialized".</summary>
    public async Task InitializeAsync(string? rootFolder, CancellationToken cancellationToken = default)
    {
        var parameters = new JsonObject
        {
            ["processId"] = Environment.ProcessId,
            ["clientInfo"] = new JsonObject { ["name"] = "DUDE" },
            ["rootUri"] = rootFolder is null ? null : UriOf(rootFolder),
            ["capabilities"] = new JsonObject
            {
                ["workspace"] = new JsonObject { ["configuration"] = true },
                ["textDocument"] = new JsonObject
                {
                    ["synchronization"] = new JsonObject { ["didSave"] = false },
                    ["completion"] = new JsonObject { ["completionItem"] = new JsonObject { ["snippetSupport"] = false } },
                    ["hover"] = new JsonObject { ["contentFormat"] = new JsonArray("plaintext", "markdown") },
                    ["publishDiagnostics"] = new JsonObject(),
                },
            },
        };
        await CallAsync("initialize", parameters, cancellationToken).ConfigureAwait(false);
        await NotifyAsync("initialized", new JsonObject()).ConfigureAwait(false);
    }

    /// <summary>The script is open in the editor with this text.</summary>
    public Task OpenAsync(string path, string text)
    {
        _versions[path] = 1;
        return NotifyAsync("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = UriOf(path), ["languageId"] = "powershell", ["version"] = 1, ["text"] = text },
        });
    }

    /// <summary>The script's text is now <paramref name="text"/> (sent whole).</summary>
    public Task ChangeAsync(string path, string text)
    {
        var version = _versions.AddOrUpdate(path, 1, (_, v) => v + 1);
        return NotifyAsync("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = UriOf(path), ["version"] = version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
        });
    }

    /// <summary>The script is no longer open in the editor.</summary>
    public Task CloseAsync(string path)
    {
        _versions.TryRemove(path, out _);
        return NotifyAsync("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = UriOf(path) } });
    }

    /// <summary>What can be typed at the 0-based <paramref name="line"/> and <paramref name="column"/>.</summary>
    public async Task<IReadOnlyList<CompletionEntry>> CompleteAsync(string path, int line, int column, CancellationToken cancellationToken = default)
    {
        var result = await CallAsync("textDocument/completion", Position(path, line, column), cancellationToken).ConfigureAwait(false);
        var items = result as JsonArray ?? result?["items"] as JsonArray ?? [];
        return [.. items.OfType<JsonObject>().Select(Entry)];
    }

    /// <summary>What the server says about what is at the 0-based position (help, a signature), or null.</summary>
    public async Task<string?> HoverAsync(string path, int line, int column, CancellationToken cancellationToken = default)
    {
        var result = await CallAsync("textDocument/hover", Position(path, line, column), cancellationToken).ConfigureAwait(false);
        var hover = result?["contents"];
        IEnumerable<JsonNode?> contents = hover is JsonArray array ? array : new[] { hover };
        var parts = contents.Select(Text).Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => text!.Trim()).ToList();
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>Hover text: a string, or an object's "value" (marked-up content and code parts).</summary>
    private static string? Text(JsonNode? part) => part switch
    {
        JsonObject value => (string?)value["value"],
        JsonValue text when text.GetValueKind() == JsonValueKind.String => (string?)text,
        _ => null,
    };

    /// <summary>Asks the server to end, then tells it to exit.</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await CallAsync("shutdown", null, cancellationToken).ConfigureAwait(false);
        await NotifyAsync("exit", null).ConfigureAwait(false);
    }

    private static JsonObject Position(string path, int line, int column) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = UriOf(path) },
        ["position"] = new JsonObject { ["line"] = line, ["character"] = column },
    };

    private static CompletionEntry Entry(JsonObject item)
    {
        var label = (string?)item["label"] ?? string.Empty;
        var edit = item["textEdit"] as JsonObject;
        var range = edit?["range"] is JsonObject r ? Range(r) : ((int, int, int, int)?)null;
        var insert = (string?)edit?["newText"] ?? (string?)item["insertText"] ?? label;
        return new CompletionEntry(label, insert, (string?)item["detail"], (int?)item["kind"] ?? 0, range);
    }

    private static (int, int, int, int) Range(JsonObject range) =>
        ((int)range["start"]!["line"]!, (int)range["start"]!["character"]!, (int)range["end"]!["line"]!, (int)range["end"]!["character"]!);

    private async Task<JsonNode?> CallAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        var id = NextId();
        return await RequestAsync(id, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, cancellationToken).ConfigureAwait(false);
    }

    private Task NotifyAsync(string method, JsonNode? parameters) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    protected override async Task HandleAsync(JsonObject message)
    {
        var method = (string?)message["method"];
        var id = message["id"];
        if (method is null)
        {
            // A response: to one of our requests.
            Complete(id?.ToJsonString() ?? string.Empty, message["result"], message["error"] is JsonObject error ? (string?)error["message"] ?? "error" : null);
        }
        else if (id is not null)
        {
            // The server asks something: settings get "nothing set", anything else an empty answer.
            JsonNode? result = method == "workspace/configuration"
                ? new JsonArray([.. Enumerable.Range(0, (message["params"]?["items"] as JsonArray)?.Count ?? 0).Select(_ => (JsonNode?)null)])
                : null;
            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }).ConfigureAwait(false);
        }
        else if (method == "textDocument/publishDiagnostics" && message["params"] is JsonObject published)
        {
            var diagnostics = (published["diagnostics"] as JsonArray ?? []).OfType<JsonObject>().Select(Diagnostic).ToList();
            DiagnosticsPublished?.Invoke(this, new PublishedDiagnostics(new Uri((string)published["uri"]!).LocalPath, diagnostics));
        }
    }

    private static ScriptDiagnostic Diagnostic(JsonObject d)
    {
        var (line, column, endLine, endColumn) = Range((JsonObject)d["range"]!);
        var code = d["code"];
        return new ScriptDiagnostic(line, column, endLine, endColumn, (ScriptSeverity)((int?)d["severity"] ?? 1), (string?)d["message"] ?? string.Empty,
            (string?)d["source"], code is null ? null : code.GetValueKind() == JsonValueKind.String ? (string?)code : code.ToJsonString());
    }
}
