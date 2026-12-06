using System.Net;
using System.Text.Json.Nodes;
using Dude.Core.Containers;
using Dude.Core.Platform;

namespace Dude.Core.Tests;

/// <summary>The Docker Engine API client: requests it sends and how it reads the engine's answers.</summary>
public class DockerEngineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Engine(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.PathAndQuery, body));
            var (status, text) = answer(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text) };
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("connection refused");
    }

    [Fact]
    [Feature("CONN-0309", "PLAT-0001")]
    public async Task Containers_are_pulled_created_started_inspected_stopped_and_removed()
    {
        var handler = new Engine((request, body) => request.RequestUri!.AbsolutePath switch
        {
            "/_ping" => (HttpStatusCode.OK, "OK"),
            "/images/create" => (HttpStatusCode.OK, "{\"status\":\"Pulling from mssql/server\"}\n{\"progress\":\"[==>  ]\"}\n{\"status\":\"Downloaded newer image\"}\n"),
            "/images/mcr.microsoft.com/mssql/server:2022-latest/json" => (HttpStatusCode.OK, "{}"),
            "/images/missing:1/json" => (HttpStatusCode.NotFound, "{\"message\":\"No such image\"}"),
            "/containers/create" => (HttpStatusCode.Created, "{\"Id\":\"c1\"}"),
            "/containers/dude-a/start" => (HttpStatusCode.NoContent, string.Empty),
            "/containers/dude-a/stop" => (HttpStatusCode.NotModified, string.Empty),
            "/containers/dude-a" => (HttpStatusCode.NoContent, string.Empty),
            "/volumes/data" => (HttpStatusCode.NoContent, string.Empty),
            "/containers/dude-a/json" => (HttpStatusCode.OK, """
                {"Name":"/dude-a","Config":{"Image":"mcr.microsoft.com/mssql/server:2022-latest","Labels":{"io.github.diegostammer.dude.kind":"sql-server"}},
                 "State":{"Status":"running"},"HostConfig":{"PortBindings":{"1433/tcp":[{"HostIp":"127.0.0.1","HostPort":"14330"}]}}}
                """),
            "/containers/bare/json" => (HttpStatusCode.OK, "{}"),
            "/containers/gone/json" => (HttpStatusCode.NotFound, "{\"message\":\"No such container\"}"),
            "/containers/json" => (HttpStatusCode.OK, """
                [{"Names":["/dude-a"],"Image":"mcr.microsoft.com/mssql/server:2022-latest","State":"running","Ports":[{"PrivatePort":1433},{"PrivatePort":1433,"PublicPort":14330}],
                  "Labels":{"io.github.diegostammer.dude.kind":"sql-server"}},
                 {"Names":[],"Labels":{"other":null},"Ports":[{"PrivatePort":1}]},{}]
                """),
            _ => (HttpStatusCode.InternalServerError, "{\"message\":\"unexpected " + request.RequestUri + "\"}"),
        });
        var docker = new DockerEngine(handler);
        (await docker.PingAsync(Ct)).ShouldBeTrue();
        (await docker.HasImageAsync("mcr.microsoft.com/mssql/server:2022-latest", Ct)).ShouldBeTrue();
        (await docker.HasImageAsync("missing:1", Ct)).ShouldBeFalse();

        var progress = new List<string>();
        await docker.PullAsync("mcr.microsoft.com/mssql/server:2022-latest", progress.Add, Ct);
        progress.ShouldBe(["Pulling from mssql/server", "Downloaded newer image"]);
        handler.Requests[^1].Path.ShouldBe("/images/create?fromImage=mcr.microsoft.com%2Fmssql%2Fserver&tag=2022-latest");
        await docker.PullAsync("localhost:5000/tools", cancellationToken: Ct);
        handler.Requests[^1].Path.ShouldBe("/images/create?fromImage=localhost%3A5000%2Ftools&tag=latest");

        await docker.CreateAsync(SqlContainers.Spec(SqlContainerKind.SqlServer, "2022", "dude-a", 14330, "Pass-word1", "data", 1536), Ct);
        var created = JsonNode.Parse(handler.Requests[^1].Body)!;
        handler.Requests[^1].Path.ShouldBe("/containers/create?name=dude-a");
        ((string)created["HostConfig"]!["PortBindings"]!["1433/tcp"]![0]!["HostPort"]!).ShouldBe("14330");
        ((string)created["HostConfig"]!["Binds"]![0]!).ShouldBe("data:/var/opt/mssql");
        ((long)created["HostConfig"]!["Memory"]!).ShouldBe(2048L * 1024 * 1024);
        created["Env"]!.AsArray().Select(e => (string)e!).ShouldContain("ACCEPT_EULA=Y");
        await docker.CreateAsync(new ContainerSpec("dude-b", "img") { ContainerPort = 1, HostPort = 2 }, Ct);
        JsonNode.Parse(handler.Requests[^1].Body)!["HostConfig"]!.AsObject().ContainsKey("Binds").ShouldBeFalse();

        await docker.StartAsync("dude-a", Ct);
        await docker.StopAsync("dude-a", Ct);
        await docker.RemoveAsync("dude-a", cancellationToken: Ct);
        handler.Requests[^1].Path.ShouldBe("/containers/dude-a?force=true&v=false");
        await docker.RemoveAsync("dude-a", volumes: true, Ct);
        handler.Requests[^1].Path.ShouldEndWith("v=true");
        await docker.RemoveVolumeAsync("data", Ct);

        var info = (await docker.InspectAsync("dude-a", Ct)).ShouldNotBeNull();
        info.ShouldSatisfyAllConditions(i => i.Name.ShouldBe("dude-a"), i => i.Running.ShouldBeTrue(), i => i.HostPort.ShouldBe(14330), i => SqlContainers.KindOf(i).ShouldBe(SqlContainerKind.SqlServer));
        var bare = (await docker.InspectAsync("bare", Ct)).ShouldNotBeNull();
        (bare.Name, bare.Image, bare.State, bare.HostPort, bare.Labels.Count).ShouldBe(("bare", string.Empty, "unknown", (int?)null, 0));
        (await docker.InspectAsync("gone", Ct)).ShouldBeNull();

        var listed = await docker.ListAsync(Ct);
        listed.Select(c => (c.Name, c.HostPort)).ShouldBe([("dude-a", (int?)14330), (string.Empty, null), (string.Empty, null)]);
        listed[1].Labels["other"].ShouldBeEmpty();
        listed[1].State.ShouldBe("unknown");
        handler.Requests[^1].Path.ShouldContain("filters=");

        // The engine's refusals and a missing engine are reported, never Docker Desktop started.
        (await Should.ThrowAsync<DockerException>(() => docker.StartAsync("other", Ct))).Message.ShouldContain("unexpected");
        var broken = new DockerEngine(new Engine((_, _) => (HttpStatusCode.OK, "{\"error\":\"manifest unknown\"}\nnot json\n")));
        (await Should.ThrowAsync<DockerException>(() => broken.PullAsync("x:1", null, Ct))).Message.ShouldContain("manifest unknown");
        var plain = new DockerEngine(new Engine((_, _) => (HttpStatusCode.Conflict, "plain text")));
        (await Should.ThrowAsync<DockerException>(() => plain.StartAsync("x", Ct))).Message.ShouldContain("plain text");
        var nameless = new DockerEngine(new Engine((_, _) => (HttpStatusCode.Conflict, "{\"other\":1}")));
        (await Should.ThrowAsync<DockerException>(() => nameless.StartAsync("x", Ct))).Message.ShouldContain("{\"other\":1}");
        var odd = new DockerEngine(new Engine((_, _) => (HttpStatusCode.OK, "null")));
        (await odd.ListAsync(Ct)).ShouldBeEmpty();
        var away = new DockerEngine(new Unreachable());
        (await away.PingAsync(Ct)).ShouldBeFalse();
        (await Should.ThrowAsync<DockerException>(() => away.StartAsync("x", Ct))).Message.ShouldContain("Docker Desktop");
        await Should.ThrowAsync<ArgumentNullException>(() => docker.PullAsync(null!, null, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => docker.CreateAsync(null!, Ct));
    }

    [Fact]
    [Feature("CONN-0309")]
    public async Task The_engine_is_found_from_docker_host_or_the_platform_socket()
    {
        var platform = new FakePlatform();
        Should.Throw<ArgumentNullException>(() => DockerEngine.FromEnvironment(null!));

        // The local engine (the one Testcontainers uses) answers on its socket.
        if (File.Exists("/var/run/docker.sock"))
        {
            (await DockerEngine.FromEnvironment(platform).PingAsync(Ct)).ShouldBeTrue();
        }

        platform.Environment["DOCKER_HOST"] = "unix:///nonexistent/docker.sock";
        (await DockerEngine.FromEnvironment(platform).PingAsync(Ct)).ShouldBeFalse();
        platform.Environment["DOCKER_HOST"] = "/nonexistent/docker.sock";
        (await DockerEngine.FromEnvironment(platform).PingAsync(Ct)).ShouldBeFalse();
        platform.Environment["DOCKER_HOST"] = "tcp://127.0.0.1:1/";
        (await DockerEngine.FromEnvironment(platform).PingAsync(Ct)).ShouldBeFalse();
        platform.Environment.Remove("DOCKER_HOST");
        platform.Os = OsFamily.Windows;
        DockerEngine.FromEnvironment(platform).ShouldNotBeNull();
    }
}
