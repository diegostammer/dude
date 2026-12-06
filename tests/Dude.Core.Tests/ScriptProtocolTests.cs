using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dude.Core.Scripting;

namespace Dude.Core.Tests;

/// <summary>The other end of a protocol client: what the client sends arrives here, and what this sends the client reads.</summary>
internal sealed class FakeScriptServer
{
    private readonly Pipe _toClient = new();
    private readonly Pipe _toServer = new();
    private readonly MessageChannel _channel;

    public FakeScriptServer()
    {
        ClientInput = _toClient.Reader.AsStream();
        ClientOutput = _toServer.Writer.AsStream();
        _channel = new MessageChannel(_toServer.Reader.AsStream(), _toClient.Writer.AsStream());
    }

    public Stream ClientInput { get; }

    public Stream ClientOutput { get; }

    public async Task<JsonObject> Receive()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return (await _channel.ReadAsync(timeout.Token))!;
    }

    public Task Send(JsonObject message) => _channel.WriteAsync(message);

    public async Task SendRaw(string text) => await _toClient.Writer.WriteAsync(Encoding.UTF8.GetBytes(text));

    /// <summary>The server goes away: the client reads the end of its input.</summary>
    public void End() => _toClient.Writer.Complete();
}

/// <summary>A stream whose writes fail, as a pipe to a process that ended.</summary>
internal sealed class BrokenStream : MemoryStream
{
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new IOException("broken pipe");

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("broken pipe");
}

/// <summary>A stream whose reads never end and ignore cancellation, as some pipes do.</summary>
internal sealed class StuckStream : MemoryStream
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(new TaskCompletionSource<int>().Task);
}

internal sealed class Owner : IDisposable
{
    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}

/// <summary>The message framing and DUDE's Language Server and Debug Adapter protocol clients, against a fake server.</summary>
public class ScriptProtocolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(20);
        }

        done().ShouldBeTrue();
    }

    private static MessageChannel Reading(string raw) => new(new MemoryStream(Encoding.UTF8.GetBytes(raw)), Stream.Null);

    [Fact]
    [Feature("EDIT-0014")]
    public async Task Messages_are_framed_with_their_length()
    {
        var written = new MemoryStream();
        await new MessageChannel(Stream.Null, written).WriteAsync(new JsonObject { ["a"] = "é" }, Ct);
        Encoding.UTF8.GetString(written.ToArray()).ShouldBe("Content-Length: 10\r\n\r\n{\"a\":\"é\"}");

        var channel = Reading("Content-Type: x\r\ncontent-length : 7\r\nnoise\r\n:x\r\n\r\n{\"b\":1}Content-Length: 2\n\n{}");
        (await channel.ReadAsync(Ct))!["b"]!.GetValue<int>().ShouldBe(1);
        (await channel.ReadAsync(Ct))!.Count.ShouldBe(0, "bare LF line ends are read too");
        (await channel.ReadAsync(Ct)).ShouldBeNull("the end of the stream");
        (await Reading("Content-Le").ReadAsync(Ct)).ShouldBeNull("the stream ends inside a header");
        await Should.ThrowAsync<InvalidDataException>(() => Reading("\r\n{}").ReadAsync(Ct));
        await Should.ThrowAsync<JsonException>(() => Reading("Content-Length: 2\r\n\r\n[]").ReadAsync(Ct));
    }

    private static async Task<(FakeScriptServer Server, LanguageClient Client, Owner Owner)> Language()
    {
        var server = new FakeScriptServer();
        var owner = new Owner();
        return (server, new LanguageClient(server.ClientInput, server.ClientOutput, owner), owner);
    }

    private static JsonObject Response(JsonObject request, JsonNode? result) => new() { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result };

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_language_client_initializes_and_keeps_documents_in_step()
    {
        var (server, client, owner) = await Language();
        var root = Path.GetTempPath();
        var initializing = client.InitializeAsync(root, Ct);
        var initialize = await server.Receive();
        initialize["method"]!.GetValue<string>().ShouldBe("initialize");
        initialize["params"]!["rootUri"]!.GetValue<string>().ShouldBe(LanguageClient.UriOf(root));
        await server.Send(Response(initialize, new JsonObject()));
        await initializing;
        (await server.Receive())["method"]!.GetValue<string>().ShouldBe("initialized");

        var second = client.InitializeAsync(null, Ct);
        (await server.Receive())["params"]!["rootUri"].ShouldBeNull();

        var path = Path.Combine(root, "s.ps1");
        await client.OpenAsync(path, "1");
        await client.ChangeAsync(path, "2");
        await client.ChangeAsync(path, "3");
        await client.CloseAsync(path);
        await client.ChangeAsync(path, "4");
        var open = await server.Receive();
        open["params"]!["textDocument"]!["version"]!.GetValue<int>().ShouldBe(1);
        open["params"]!["textDocument"]!["uri"]!.GetValue<string>().ShouldBe(new Uri(path).AbsoluteUri);
        (await server.Receive())["params"]!["textDocument"]!["version"]!.GetValue<int>().ShouldBe(2);
        var change = await server.Receive();
        change["params"]!["textDocument"]!["version"]!.GetValue<int>().ShouldBe(3);
        change["params"]!["contentChanges"]![0]!["text"]!.GetValue<string>().ShouldBe("3");
        (await server.Receive())["method"]!.GetValue<string>().ShouldBe("textDocument/didClose");
        (await server.Receive())["params"]!["textDocument"]!["version"]!.GetValue<int>().ShouldBe(1, "a closed document starts again");

        var shutdown = client.ShutdownAsync(Ct);
        var request = await server.Receive();
        request["method"]!.GetValue<string>().ShouldBe("shutdown");
        await server.Send(Response(request, null));
        await shutdown;
        (await server.Receive())["method"]!.GetValue<string>().ShouldBe("exit");

        // The server ends: waiting and later requests fail, and the client says it closed.
        var closed = false;
        client.Closed += (_, _) => closed = true;
        server.End();
        await Should.ThrowAsync<ScriptServiceException>(() => second);
        await Until(() => closed && client.IsClosed);
        await Should.ThrowAsync<ScriptServiceException>(() => client.HoverAsync(path, 0, 0, Ct));
        await client.DisposeAsync();
        owner.Disposed.ShouldBeTrue();
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task Completion_and_hover_read_every_shape_of_answer()
    {
        var (server, client, _) = await Language();
        await using var _ = client;
        var path = Path.Combine(Path.GetTempPath(), "s.ps1");

        async Task<T> Ask<T>(Task<T> asking, JsonNode? result)
        {
            var request = await server.Receive();
            request["params"]!["position"]!["line"]!.GetValue<int>().ShouldBe(4);
            await server.Send(Response(request, result));
            return await asking;
        }

        var items = await Ask(client.CompleteAsync(path, 4, 5, Ct), new JsonArray(
            new JsonObject
            {
                ["label"] = "Get-ChildItem",
                ["kind"] = 3,
                ["detail"] = "help",
                ["insertText"] = "ignored",
                ["textEdit"] = new JsonObject
                {
                    ["newText"] = "Get-ChildItem",
                    ["range"] = new JsonObject { ["start"] = new JsonObject { ["line"] = 4, ["character"] = 0 }, ["end"] = new JsonObject { ["line"] = 4, ["character"] = 5 } },
                },
            },
            new JsonObject { ["label"] = "$x", ["insertText"] = "$xyz", ["textEdit"] = new JsonObject() },
            new JsonObject(),
            "not an item"));
        items.ShouldBe(
        [
            new CompletionEntry("Get-ChildItem", "Get-ChildItem", "help", 3, (4, 0, 4, 5)),
            new CompletionEntry("$x", "$xyz", null, 0, null),
            new CompletionEntry(string.Empty, string.Empty, null, 0, null),
        ]);
        (await Ask(client.CompleteAsync(path, 4, 0, Ct), new JsonObject { ["items"] = new JsonArray(new JsonObject { ["label"] = "a" }) })).Single().InsertText.ShouldBe("a");
        (await Ask(client.CompleteAsync(path, 4, 0, Ct), null)).ShouldBeEmpty();
        (await Ask(client.CompleteAsync(path, 4, 0, Ct), new JsonObject())).ShouldBeEmpty();

        (await Ask(client.HoverAsync(path, 4, 1, Ct), new JsonObject { ["contents"] = " text " })).ShouldBe("text");
        (await Ask(client.HoverAsync(path, 4, 1, Ct), new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = "**bold**" } })).ShouldBe("**bold**");
        (await Ask(client.HoverAsync(path, 4, 1, Ct), new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["language"] = "PowerShell", ["value"] = "Write-Output" }, "more", 5, new JsonObject(), "  "),
        })).ShouldBe("Write-Output\n\nmore");
        (await Ask(client.HoverAsync(path, 4, 1, Ct), null)).ShouldBeNull();
        (await Ask(client.HoverAsync(path, 4, 1, Ct), new JsonObject { ["contents"] = string.Empty })).ShouldBeNull();

        // A refused request, an answer to nothing, and a cancelled request.
        var refused = client.HoverAsync(path, 4, 1, Ct);
        var request = await server.Receive();
        await server.Send(new JsonObject { ["id"] = request["id"]!.DeepClone(), ["error"] = new JsonObject { ["message"] = "no" } });
        (await Should.ThrowAsync<ScriptServiceException>(() => refused)).Message.ShouldBe("no");
        var bare = client.HoverAsync(path, 4, 1, Ct);
        request = await server.Receive();
        await server.Send(new JsonObject { ["id"] = 999, ["result"] = null });
        await server.Send(new JsonObject { ["result"] = null });
        await server.Send(new JsonObject { ["id"] = request["id"]!.DeepClone(), ["error"] = new JsonObject() });
        (await Should.ThrowAsync<ScriptServiceException>(() => bare)).Message.ShouldBe("error");
        using var cancel = new CancellationTokenSource();
        var cancelled = client.HoverAsync(path, 4, 1, cancel.Token);
        await server.Receive();
        await cancel.CancelAsync();
        await Should.ThrowAsync<TaskCanceledException>(() => cancelled);
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_servers_requests_are_answered_and_its_diagnostics_published()
    {
        var (server, client, _) = await Language();
        await using var _ = client;
        var published = new List<PublishedDiagnostics>();

        // Diagnostics nobody listens to yet go nowhere; the answer to the next request shows they were read.
        await server.Send(new JsonObject { ["method"] = "textDocument/publishDiagnostics", ["params"] = new JsonObject { ["uri"] = LanguageClient.UriOf(Path.Combine(Path.GetTempPath(), "early.ps1")) } });
        await server.Send(new JsonObject { ["id"] = "c1", ["method"] = "workspace/configuration", ["params"] = new JsonObject { ["items"] = new JsonArray(new JsonObject(), new JsonObject()) } });
        var answer = await server.Receive();
        answer["id"]!.GetValue<string>().ShouldBe("c1");
        answer["result"]!.AsArray().Count.ShouldBe(2);
        client.DiagnosticsPublished += (_, d) => published.Add(d);
        await server.Send(new JsonObject { ["id"] = 7, ["method"] = "workspace/configuration" });
        (await server.Receive())["result"]!.AsArray().ShouldBeEmpty();
        await server.Send(new JsonObject { ["id"] = 8, ["method"] = "client/registerCapability", ["params"] = new JsonObject() });
        var empty = await server.Receive();
        empty.ContainsKey("result").ShouldBeTrue();
        empty["result"].ShouldBeNull();

        var path = Path.Combine(Path.GetTempPath(), "d.ps1");
        JsonObject Range(int line) => new() { ["start"] = new JsonObject { ["line"] = line, ["character"] = 1 }, ["end"] = new JsonObject { ["line"] = line, ["character"] = 3 } };
        await server.Send(new JsonObject { ["method"] = "window/logMessage", ["params"] = new JsonObject() });
        await server.Send(new JsonObject { ["method"] = "textDocument/publishDiagnostics", ["params"] = "odd" });
        await server.Send(new JsonObject
        {
            ["method"] = "textDocument/publishDiagnostics",
            ["params"] = new JsonObject
            {
                ["uri"] = LanguageClient.UriOf(path),
                ["diagnostics"] = new JsonArray(
                    new JsonObject { ["range"] = Range(0), ["severity"] = 2, ["message"] = "alias", ["source"] = "PSScriptAnalyzer", ["code"] = "PSAvoidUsingCmdletAliases" },
                    new JsonObject { ["range"] = Range(1), ["code"] = 0 },
                    new JsonObject { ["range"] = Range(2), ["severity"] = 3, ["message"] = "m" }),
            },
        });
        await server.Send(new JsonObject { ["method"] = "textDocument/publishDiagnostics", ["params"] = new JsonObject { ["uri"] = LanguageClient.UriOf(path) } });
        await Until(() => published.Count == 2);
        published[0].Path.ShouldBe(path);
        published[0].Diagnostics.ShouldBe(
        [
            new ScriptDiagnostic(0, 1, 0, 3, ScriptSeverity.Warning, "alias", "PSScriptAnalyzer", "PSAvoidUsingCmdletAliases"),
            new ScriptDiagnostic(1, 1, 1, 3, ScriptSeverity.Error, string.Empty, null, "0"),
            new ScriptDiagnostic(2, 1, 2, 3, ScriptSeverity.Information, "m", null, null),
        ]);
        published[1].Diagnostics.ShouldBeEmpty();
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task A_broken_server_closes_the_session()
    {
        var (server, client, _) = await Language();
        var closed = false;
        client.Closed += (_, _) => closed = true;
        await server.SendRaw("Content-Length: 3\r\n\r\n{x}");
        await Until(() => closed);
        await client.DisposeAsync();
        await client.DisposeAsync(); // a second time does nothing

        // Writing to a server that went away fails as the protocol's own error.
        await using var broken = new LanguageClient(new FakeScriptServer().ClientInput, new BrokenStream());
        (await Should.ThrowAsync<ScriptServiceException>(() => broken.OpenAsync("/x.ps1", string.Empty))).InnerException.ShouldBeOfType<IOException>();

        // A stream that never ends and ignores cancellation is not waited for forever.
        var stuck = new LanguageClient(new StuckStream(), Stream.Null);
        var started = DateTime.UtcNow;
        await stuck.DisposeAsync();
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(30));
    }

    private static JsonObject Answer(JsonObject request, JsonNode? body, bool success = true) => new()
    {
        ["seq"] = 100,
        ["type"] = "response",
        ["request_seq"] = request["seq"]!.DeepClone(),
        ["command"] = request["command"]!.DeepClone(),
        ["success"] = success,
        ["body"] = body,
    };

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_debug_client_launches_steps_and_reads_frames_scopes_and_variables()
    {
        var server = new FakeScriptServer();
        var owner = new Owner();
        var client = new DebugAdapterClient(server.ClientInput, server.ClientOutput, owner);
        var stops = new List<DebugStopped>();
        var output = new List<(string, string)>();
        var terminated = 0;
        client.Stopped += (_, s) => stops.Add(s);
        client.Output += (_, o) => output.Add(o);
        client.Terminated += (_, _) => terminated++;

        async Task<JsonObject> Expect(Task asking, string command, JsonNode? body = null)
        {
            var request = await server.Receive();
            request["command"]!.GetValue<string>().ShouldBe(command);
            await server.Send(Answer(request, body));
            await asking;
            return request;
        }

        (await Expect(client.InitializeAsync(Ct), "initialize"))["arguments"]!["linesStartAt1"]!.GetValue<bool>().ShouldBeTrue();
        var launch = await Expect(client.LaunchAsync("/s.ps1", "/", Ct), "launch");
        launch["arguments"]!["script"]!.GetValue<string>().ShouldBe("/s.ps1");
        client.Initialized.IsCompleted.ShouldBeFalse();
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "initialized" });
        await client.Initialized;

        var setting = client.SetBreakpointsAsync("/s.ps1", [2, 5, 9], Ct);
        var request = await server.Receive();
        request["arguments"]!["breakpoints"]!.AsArray().Select(b => b!["line"]!.GetValue<int>()).ShouldBe([2, 5, 9]);
        await server.Send(Answer(request, new JsonObject
        {
            ["breakpoints"] = new JsonArray(
                new JsonObject { ["verified"] = true, ["line"] = 2 },
                new JsonObject { ["verified"] = false, ["line"] = 5 },
                new JsonObject { ["line"] = 9 }),
        }));
        (await setting).ShouldBe([2]);
        await Expect(client.ConfigurationDoneAsync(Ct), "configurationDone");

        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "stopped", ["body"] = new JsonObject { ["reason"] = "breakpoint", ["threadId"] = 3 } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "stopped" });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "output", ["body"] = new JsonObject { ["category"] = "stdout", ["output"] = "hi" } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "output" });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "output", ["body"] = new JsonObject { ["category"] = "stderr" } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "stopped", ["body"] = new JsonObject { ["reason"] = "step" } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "module" });
        await server.Send(new JsonObject { ["type"] = "event" });
        await server.Send(new JsonObject { ["type"] = "other" });
        await server.Send(new JsonObject());
        await Until(() => stops.Count == 3 && output.Count == 3);
        stops.ShouldBe([new DebugStopped("breakpoint", 3), new DebugStopped(string.Empty, 1), new DebugStopped("step", 1)]);
        output.ShouldBe([("stdout", "hi"), ("console", string.Empty), ("stderr", string.Empty)]);

        var stack = client.StackTraceAsync(3, Ct);
        request = await server.Receive();
        request["arguments"]!["threadId"]!.GetValue<int>().ShouldBe(3);
        await server.Send(Answer(request, new JsonObject
        {
            ["stackFrames"] = new JsonArray(
                new JsonObject { ["id"] = 0, ["name"] = "<ScriptBlock>", ["source"] = new JsonObject { ["path"] = "/s.ps1" }, ["line"] = 2 },
                new JsonObject { ["id"] = 1 }),
        }));
        (await stack).ShouldBe([new DebugFrameInfo(0, "<ScriptBlock>", "/s.ps1", 2), new DebugFrameInfo(1, string.Empty, null, 0)]);

        var scopes = client.ScopesAsync(0, Ct);
        request = await server.Receive();
        await server.Send(Answer(request, new JsonObject
        {
            ["scopes"] = new JsonArray(new JsonObject { ["name"] = "Auto", ["variablesReference"] = 7, ["expensive"] = false }, new JsonObject { ["variablesReference"] = 8 }),
        }));
        (await scopes).ShouldBe([new DebugScopeInfo("Auto", 7, false), new DebugScopeInfo(string.Empty, 8, false)]);

        var variables = client.VariablesAsync(7, Ct);
        request = await server.Receive();
        request["arguments"]!["variablesReference"]!.GetValue<int>().ShouldBe(7);
        await server.Send(Answer(request, new JsonObject
        {
            ["variables"] = new JsonArray(new JsonObject { ["name"] = "$x", ["value"] = "42", ["type"] = "int", ["variablesReference"] = 0 }, new JsonObject()),
        }));
        (await variables).ShouldBe([new DebugVariableInfo("$x", "42", "int", 0), new DebugVariableInfo(string.Empty, string.Empty, null, 0)]);
        (await Expect(client.VariablesAsync(9, Ct), "variables", null)).ShouldNotBeNull();

        await Expect(client.StepOverAsync(3, Ct), "next");
        await Expect(client.StepIntoAsync(3, Ct), "stepIn");
        await Expect(client.StepOutAsync(3, Ct), "stepOut");
        await Expect(client.ContinueAsync(3, Ct), "continue");
        (await Expect(client.DisconnectAsync(Ct), "disconnect"))["arguments"]!["terminateDebuggee"]!.GetValue<bool>().ShouldBeTrue();

        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "terminated" });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "exited" });
        await Until(() => terminated == 2);
        await client.DisposeAsync();
        owner.Disposed.ShouldBeTrue();
    }

    [Fact]
    [Feature("EDIT-0014")]
    public async Task The_debug_client_reports_refusals_and_refuses_the_adapters_requests()
    {
        var server = new FakeScriptServer();
        var client = new DebugAdapterClient(server.ClientInput, server.ClientOutput);

        var launching = client.LaunchAsync("/s.ps1", "/", Ct);
        var request = await server.Receive();
        var refusal = Answer(request, null, success: false);
        refusal["message"] = "no script";
        await server.Send(refusal);
        (await Should.ThrowAsync<ScriptServiceException>(() => launching)).Message.ShouldBe("no script");

        var continuing = client.ContinueAsync(1, Ct);
        request = await server.Receive();
        await server.Send(new JsonObject { ["type"] = "response", ["request_seq"] = request["seq"]!.DeepClone() });
        (await Should.ThrowAsync<ScriptServiceException>(() => continuing)).Message.ShouldBe("error");
        await server.Send(new JsonObject { ["type"] = "response" });

        await server.Send(new JsonObject { ["seq"] = 5, ["type"] = "request", ["command"] = "runInTerminal" });
        var answer = await server.Receive();
        answer["request_seq"]!.GetValue<int>().ShouldBe(5);
        answer["command"]!.GetValue<string>().ShouldBe("runInTerminal");
        answer["success"]!.GetValue<bool>().ShouldBeFalse();
        // Events nobody listens to (an answered request shows they were read).
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "stopped", ["body"] = new JsonObject { ["threadId"] = 2 } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "terminated" });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "output", ["body"] = new JsonObject { ["output"] = "x" } });
        await server.Send(new JsonObject { ["type"] = "request" });
        (await server.Receive())["request_seq"].ShouldBeNull();

        // Parts of events left out.
        var stopped = new TaskCompletionSource<DebugStopped>();
        var printed = new TaskCompletionSource<(string, string)>();
        client.Stopped += (_, s) => stopped.TrySetResult(s);
        client.Output += (_, o) => printed.TrySetResult(o);
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "stopped", ["body"] = new JsonObject { ["threadId"] = 2 } });
        await server.Send(new JsonObject { ["type"] = "event", ["event"] = "output", ["body"] = new JsonObject { ["output"] = "x" } });
        (await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct)).ShouldBe(new DebugStopped(string.Empty, 2));
        (await printed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct)).ShouldBe(("console", "x"));
        new ScriptServiceException().Message.ShouldNotBeEmpty();

        // The adapter goes away before it is ready.
        server.End();
        await Should.ThrowAsync<ScriptServiceException>(() => client.Initialized);
        await client.DisposeAsync();
    }
}
