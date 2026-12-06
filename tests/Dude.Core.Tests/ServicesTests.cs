using System.IO.Compression;
using Dude.Core.Diagnostics;
using Dude.Core.Instance;
using Dude.Core.Logging;
using Dude.Core.Notifications;
using Dude.Core.Platform;
using Dude.Core.Settings;
using Dude.Core.Tasks;
using Dude.Core.Workspaces;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Tests;

public class NotificationTests
{
    [Fact]
    [Feature("UIUX-0042", "UIUX-0071")]
    public void Posts_keep_history_and_unread_count()
    {
        var settings = new NotificationSettings();
        var center = new NotificationCenter(() => settings);
        (Notification, bool)? posted = null;
        center.Posted += (_, p) => posted = p;
        var n = center.Post("Saved", "All good", NotificationSeverity.Success, "files");
        n.Group.ShouldBe("files");
        n.Actions.ShouldBeEmpty();
        n.Id.ShouldNotBe(Guid.Empty);
        posted.ShouldBe((n, true));
        center.History.ShouldBe([n]);
        center.UnreadCount.ShouldBe(1);
        center.MarkAllRead();
        center.UnreadCount.ShouldBe(0);
        center.Clear();
        center.History.ShouldBeEmpty();
        var trusted = false;
        var withAction = center.Post("Untrusted", "Trust it?", NotificationSeverity.Warning, "workspace", [new("Trust", () => trusted = true)]);
        withAction.Actions.Single().Key.ShouldBe("Trust");
        withAction.Actions.Single().Value();
        trusted.ShouldBeTrue();
    }

    [Fact]
    public void Muted_groups_and_disabled_toasts_suppress_popups()
    {
        var settings = new NotificationSettings { MutedGroups = ["noisy"] };
        var center = new NotificationCenter(() => settings);
        var toasts = new List<bool>();
        center.Posted += (_, p) => toasts.Add(p.ShowToast);
        center.Post("a", "b", group: "noisy");
        settings.ShowToasts = false;
        center.Post("a", "b");
        toasts.ShouldBe([false, false]);
    }

    [Fact]
    [Feature("UIUX-0004")]
    public void Informational_toasts_auto_close_but_problems_stay()
    {
        var settings = new NotificationSettings { AutoCloseSeconds = 4 };
        var center = new NotificationCenter(() => settings);
        center.AutoCloseAfter(center.Post("i", "m")).ShouldBe(TimeSpan.FromSeconds(4));
        center.AutoCloseAfter(center.Post("w", "m", NotificationSeverity.Warning)).ShouldBeNull();
        center.AutoCloseAfter(center.Post("e", "m", NotificationSeverity.Error)).ShouldBeNull();
        settings.AutoCloseSeconds = 0;
        center.AutoCloseAfter(center.Post("i", "m")).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => center.AutoCloseAfter(null!));
    }

    [Fact]
    public void History_is_capped()
    {
        var center = new NotificationCenter(() => new NotificationSettings());
        for (var i = 0; i < 505; i++)
        {
            center.Post($"n{i}", "m");
        }

        center.History.Count.ShouldBe(500);
        center.History[0].Title.ShouldBe("n504");
        center.UnreadCount.ShouldBe(500);
    }
}

public class BackgroundTaskTests
{
    [Fact]
    [Feature("UIUX-0056")]
    public async Task Tasks_report_progress_and_complete()
    {
        var manager = new BackgroundTaskManager();
        var events = 0;
        manager.Changed += (_, _) => Interlocked.Increment(ref events);
        var task = manager.Run("Export", (progress, _) =>
        {
            progress.Report(0.5);
            progress.Report(7);
            return Task.CompletedTask;
        });
        await task.Completion;
        task.Title.ShouldBe("Export");
        task.Id.ShouldNotBe(Guid.Empty);
        task.State.ShouldBe(BackgroundTaskState.Completed);
        task.Progress.ShouldBe(1);
        events.ShouldBeGreaterThanOrEqualTo(3);
        manager.Tasks.ShouldContain(task);
        manager.ClearFinished();
        manager.Tasks.ShouldBeEmpty();
    }

    [Fact]
    [Feature("UIUX-0056")]
    public async Task Tasks_can_be_cancelled()
    {
        var manager = new BackgroundTaskManager();
        var started = new TaskCompletionSource();
        var task = manager.Run("Long", async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        await started.Task;
        task.State.ShouldBe(BackgroundTaskState.Running);
        manager.ClearFinished();
        manager.Tasks.ShouldContain(task);
        task.Cancel();
        await task.Completion;
        task.State.ShouldBe(BackgroundTaskState.Cancelled);
    }

    [Fact]
    public async Task Progress_without_listeners_is_fine()
    {
        var task = new BackgroundTaskManager().Run("Quiet", (progress, _) =>
        {
            progress.Report(0.25);
            return Task.CompletedTask;
        });
        await task.Completion;
        task.State.ShouldBe(BackgroundTaskState.Completed);
    }

    [Fact]
    public async Task Failures_are_captured()
    {
        var manager = new BackgroundTaskManager();
        var task = manager.Run("Bad", (_, _) => throw new InvalidOperationException("boom"));
        await task.Completion;
        task.State.ShouldBe(BackgroundTaskState.Failed);
        task.Error.ShouldBe("boom");
        Should.Throw<ArgumentNullException>(() => manager.Run("x", null!));
    }
}

public class LoggingTests
{
    [Fact]
    [Feature("UIUX-0136", "UIUX-0091")]
    public void Logger_writes_file_and_live_buffer_respecting_level()
    {
        using var temp = new TempDir();
        using var provider = new DudeLoggerProvider(temp.Path, LogLevel.Information, capacity: 3);
        var seen = new List<LogEntry>();
        provider.EntryWritten += (_, e) => seen.Add(e);
        var logger = provider.CreateLogger("Test");
        logger.BeginScope("scope").ShouldBeNull();
        logger.IsEnabled(LogLevel.None).ShouldBeFalse();
        logger.LogDebug("hidden");
        logger.LogInformation("one");
        logger.LogWarning(new InvalidOperationException("bad"), "two");
        provider.MinimumLevel = LogLevel.Debug;
        logger.LogDebug("three");
        logger.LogError("four");
        provider.Recent.Select(e => e.Message).ShouldBe(["two", "three", "four"]);
        seen.Count.ShouldBe(4);
        var text = File.ReadAllText(provider.CurrentFile);
        text.ShouldContain("[Information] Test: one");
        text.ShouldContain("InvalidOperationException: bad");
        text.ShouldNotContain("hidden");
    }

    [Fact]
    public void Old_log_files_are_pruned()
    {
        using var temp = new TempDir();
        for (var day = 1; day <= 5; day++)
        {
            File.WriteAllText(temp.Combine($"dude-2026010{day}.log"), "x");
        }

        using var provider = new DudeLoggerProvider(temp.Path, LogLevel.Information, retainDays: 2);
        Directory.GetFiles(temp.Path, "dude-*.log").Length.ShouldBe(2);
        provider.CreateLogger("NoListener").LogInformation("written without subscribers");
        provider.Recent.Single().Message.ShouldBe("written without subscribers");
        File.Exists(temp.Combine("dude-20260105.log")).ShouldBeTrue();
    }
}

public class DiagnosticsTests
{
    [Fact]
    [Feature("PLAT-0017")]
    public void Support_bundle_has_info_settings_and_logs_but_no_secrets()
    {
        using var temp = new TempDir();
        var paths = AppPaths.Resolve(new FakePlatform(), temp.Path);
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, "{}");
        File.WriteAllText(paths.VaultFile, "secret");
        File.WriteAllText(Path.Combine(paths.Logs, "dude-20260101.log"), "log");
        var zipFile = temp.Combine("bundle.zip");
        File.WriteAllText(zipFile, "old");
        DiagnosticsTools.CreateSupportBundle(paths, "0.1.0", zipFile);
        using var zip = ZipFile.OpenRead(zipFile);
        zip.Entries.Select(e => e.FullName).ShouldBe(["system-info.txt", "settings.json", "logs/dude-20260101.log"], ignoreOrder: true);
    }

    [Fact]
    public void Support_bundle_works_without_settings_or_logs()
    {
        using var temp = new TempDir();
        var paths = AppPaths.Resolve(new FakePlatform(), temp.Combine("empty"));
        var zipFile = temp.Combine("bundle.zip");
        DiagnosticsTools.CreateSupportBundle(paths, "0.1.0", zipFile);
        using var zip = ZipFile.OpenRead(zipFile);
        zip.Entries.Single().FullName.ShouldBe("system-info.txt");
        DiagnosticsTools.SystemInfo(paths, "9.9").ShouldContain("DUDE 9.9");
        Should.Throw<ArgumentNullException>(() => DiagnosticsTools.CreateSupportBundle(null!, "v", zipFile));
        Should.Throw<ArgumentNullException>(() => DiagnosticsTools.SystemInfo(null!, "v"));
    }

    [Fact]
    [Feature("PLAT-0015")]
    public void Clearing_caches_frees_space()
    {
        using var temp = new TempDir();
        var paths = AppPaths.Resolve(new FakePlatform(), temp.Path);
        DiagnosticsTools.ClearCaches(paths).ShouldBe(0);
        Directory.CreateDirectory(Path.Combine(paths.Cache, "sub"));
        File.WriteAllBytes(Path.Combine(paths.Cache, "sub", "a.bin"), new byte[10]);
        DiagnosticsTools.ClearCaches(paths).ShouldBe(10);
        Directory.GetFileSystemEntries(paths.Cache).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => DiagnosticsTools.ClearCaches(null!));
    }
}

public class WorkspaceTests
{
    [Fact]
    [Feature("UIUX-0052")]
    public void Created_workspaces_are_trusted_current_and_recent()
    {
        using var temp = new TempDir();
        var settings = new SettingsStore(temp.Combine("settings.json"));
        var manager = new WorkspaceManager(settings);
        var ws = manager.Create(temp.Combine("ws1"), "Sales");
        ws.Name.ShouldBe("Sales");
        File.Exists(ws.File).ShouldBeTrue();
        manager.Current.ShouldBe(ws);
        manager.TrustOf(ws.Directory).ShouldBe(TrustDecision.Trusted);
        settings.Current.RecentWorkspaces[0].ShouldBe(ws.Directory);
        manager.Distrust(ws.Directory);
        manager.TrustOf(ws.Directory).ShouldBe(TrustDecision.Untrusted);
        manager.Trust(ws.Directory);
        manager.Trust(ws.Directory);
        settings.Current.Security.TrustedWorkspaces.Count.ShouldBe(1);
        Should.Throw<ArgumentException>(() => manager.Create(temp.Combine("x"), " "));
    }

    [Fact]
    public void Opening_a_plain_folder_fails_and_names_fall_back()
    {
        using var temp = new TempDir();
        var manager = new WorkspaceManager(new SettingsStore(temp.Combine("s.json")));
        Should.Throw<FileNotFoundException>(() => manager.Open(temp.Path));
        var dir = temp.Combine("unnamed");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, Workspace.FileName), "{\"name\": \"\", \"version\": 1}");
        manager.Open(dir).Name.ShouldBe("unnamed");
        File.WriteAllText(Path.Combine(dir, Workspace.FileName), "null");
        manager.Open(dir).Name.ShouldBe("unnamed");
        manager.TrustOf(dir).ShouldBe(TrustDecision.Untrusted);
    }

    [Fact]
    public void Recent_list_is_deduplicated_and_capped()
    {
        using var temp = new TempDir();
        var settings = new SettingsStore(temp.Combine("s.json"));
        var manager = new WorkspaceManager(settings);
        for (var i = 0; i < 17; i++)
        {
            manager.Create(temp.Combine($"w{i}"), $"W{i}");
        }

        manager.Open(temp.Combine("w16"));
        settings.Current.RecentWorkspaces.Count.ShouldBe(15);
        settings.Current.RecentWorkspaces[0].ShouldEndWith("w16");
        settings.Current.RecentWorkspaces.Distinct().Count().ShouldBe(15);
    }
}

public class SingleInstanceTests
{
    [Fact]
    [Feature("UIUX-0090")]
    public async Task Second_launch_forwards_arguments_to_the_first()
    {
        using var temp = new TempDir();
        File.WriteAllText(SingleInstance.SocketPathFor(temp.Path), "stale");
        using var primary = SingleInstance.Acquire(temp.Path, []);
        primary.IsPrimary.ShouldBeTrue();
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        primary.ArgumentsReceived += (_, args) => received.TrySetResult(args);

        using var secondary = SingleInstance.Acquire(temp.Path, ["--workspace", "/w"]);
        secondary.IsPrimary.ShouldBeFalse();
        (await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBe(["--workspace", "/w"]);
    }

    [Fact]
    public async Task Malformed_messages_do_not_stop_the_listener()
    {
        using var temp = new TempDir();
        using var primary = SingleInstance.Acquire(temp.Path, []);
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        primary.ArgumentsReceived += (_, args) => received.TrySetResult(args);
        using (var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            client.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(SingleInstance.SocketPathFor(temp.Path)));
            client.Send("not json"u8.ToArray());
        }

        SingleInstance.Forward(SingleInstance.SocketPathFor(temp.Path), ["ok"]).ShouldBeTrue();
        (await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBe(["ok"]);
    }

    /// <summary>Sends a message and waits until the listener has handled it (it closes the connection then).</summary>
    private static void SendAndWait(string socketPath, byte[] message)
    {
        using var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified) { ReceiveTimeout = 10_000 };
        client.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
        client.Send(message);
        client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
        client.Receive(new byte[1]).ShouldBe(0);
    }

    [Fact]
    [Feature("UIUX-0090")]
    public async Task Messages_nobody_listens_to_and_empty_ones_are_handled_and_disposing_stops_the_listener()
    {
        using var temp = new TempDir();
        var socket = SingleInstance.SocketPathFor(temp.Path);
        var primary = SingleInstance.Acquire(temp.Path, []);
        SendAndWait(socket, "[\"unheard\"]"u8.ToArray());
        var received = new List<IReadOnlyList<string>>();
        primary.ArgumentsReceived += (_, args) => received.Add(args);
        SendAndWait(socket, "null"u8.ToArray());
        received.ShouldHaveSingleItem().ShouldBeEmpty("a JSON null carries no arguments");

        primary.Dispose();
        await primary.Listening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var next = SingleInstance.Acquire(temp.Path, []);
        next.IsPrimary.ShouldBeTrue("the next launch becomes the primary");
    }

    [Fact]
    public void Forward_without_listener_returns_false()
    {
        using var temp = new TempDir();
        SingleInstance.Forward(temp.Combine("none.sock"), []).ShouldBeFalse();
    }

    [Fact]
    public async Task Long_data_folders_use_a_short_socket_in_the_temp_folder()
    {
        using var temp = new TempDir();
        var deep = temp.Combine(new string('d', 60), new string('e', 60));
        var socket = SingleInstance.SocketPathFor(deep);
        socket.ShouldStartWith(Path.GetTempPath());
        socket.ShouldNotBe(SingleInstance.SocketPathFor(temp.Path));
        var shortDir = Directory.CreateTempSubdirectory("d");
        try
        {
            SingleInstance.SocketPathFor(shortDir.FullName).ShouldBe(Path.Combine(shortDir.FullName, "instance.sock"));
        }
        finally
        {
            shortDir.Delete();
        }

        using var primary = SingleInstance.Acquire(deep, []);
        primary.IsPrimary.ShouldBeTrue();
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        primary.ArgumentsReceived += (_, args) => received.TrySetResult(args);
        using var secondary = SingleInstance.Acquire(deep, ["x"]);
        (await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBe(["x"]);
    }
}
