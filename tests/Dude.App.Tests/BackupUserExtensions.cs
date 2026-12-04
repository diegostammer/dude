using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Npgsql;

namespace Dude.App.Tests;

/// <summary>
/// Helpers of the backup and restore end-to-end tests: the PostgreSQL client tools of the test container behind a
/// local folder, scratch databases, and hovering a control to read its tooltip.
/// </summary>
internal static class BackupUserExtensions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The name of the test server's container (found by its published port).</summary>
    public static string ContainerName(PostgresUi pg)
    {
        var info = new ProcessStartInfo("docker") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { "ps", "--format", "{{.Names}} {{.Ports}}" })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var name = process.StandardOutput.ReadToEnd().Split('\n')
            .FirstOrDefault(l => l.Contains($":{pg.Port}->5432/tcp", StringComparison.Ordinal))?.Split(' ')[0] ?? string.Empty;
        process.WaitForExit();
        name.ShouldNotBeEmpty("the test container should be running");
        return name;
    }

    /// <summary>
    /// A folder with pg_dump, pg_restore, psql and pg_dumpall that run the real tools inside the test container: this
    /// machine has no PostgreSQL client installed. Used only by tests. Local files named by --file= or as the last
    /// argument are copied into the container and dump files back out; the tools reach the server on its own port.
    /// <paramref name="delay"/> seconds are waited first (to cancel a slow run).
    /// </summary>
    public static string ToolsFolder(PostgresUi pg, int delay = 0)
    {
        var folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-tools", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var script = $$"""
            #!/bin/bash
            # Test wrapper: runs this PostgreSQL client inside the test container.
            C="{{ContainerName(pg)}}"; TOOL="$(basename "$0")"; sleep {{delay}}
            args=(); outs=()
            for a in "$@"; do
              if [[ "$a" == --file=* ]]; then
                p="${a#--file=}"; r="/tmp/dude-$$-$(basename "$p")"
                [ -e "$p" ] && docker cp "$p" "$C:$r" >/dev/null
                outs+=("$p" "$r"); args+=("--file=$r")
              elif [[ "$a" == /* && -e "$a" ]]; then
                r="/tmp/dude-$$-$(basename "$a")"; docker cp "$a" "$C:$r" >/dev/null; args+=("$r")
              else
                args+=("$a")
              fi
            done
            docker exec -i -e PGUSER -e PGPASSWORD -e PGDATABASE -e PGHOST=localhost -e PGPORT=5432 -e PGSSLMODE=disable "$C" "$TOOL" "${args[@]}"
            code=$?
            if [[ $TOOL == pg_dump || $TOOL == pg_dumpall ]]; then
              for ((i = 0; i < ${#outs[@]}; i += 2)); do docker cp "$C:${outs[i+1]}" "${outs[i]}" >/dev/null 2>&1; done
            fi
            exit $code
            """;
        foreach (var tool in new[] { "pg_dump", "pg_restore", "psql", "pg_dumpall" })
        {
            var path = Path.Combine(folder, tool);
            File.WriteAllText(path, script.Replace("\r\n", "\n", StringComparison.Ordinal));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        return folder;
    }

    /// <summary>A new folder for dump files under artifacts/.</summary>
    public static string DumpFolder()
    {
        var folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-dumps", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Creates an empty database on the test server and returns its name.</summary>
    public static async Task<string> NewDatabase(PostgresUi pg, string prefix)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];
        await ExplorerUiTests.Sql(pg, $"CREATE DATABASE {name}");
        return name;
    }

    public static Task DropDatabase(PostgresUi pg, string name) => ExplorerUiTests.Sql(pg, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");

    /// <summary>One value from the test server.</summary>
    public static async Task<object?> Scalar(PostgresUi pg, string sql, string database = "shop")
    {
        await using var connection = new NpgsqlConnection(ExplorerUiTests.Connection(pg, database));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>Rests the pointer on a control until its tooltip opens, and returns the tooltip's text.</summary>
    public static async Task<string?> Hover(this User u, Harness h, Control control)
    {
        control.BringIntoView();
        ToolTip.SetShowDelay(control, 0); // the user rests the pointer long enough; the test does not wait for the delay
        h.Window.MouseMove(new Point(1, 1));
        Harness.Pump();
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), h.Window)!.Value;
        h.Window.MouseMove(point);
        await ExplorerUserExtensions.Until(() => ToolTip.GetIsOpen(control), "the tooltip", 5);
        var tip = ToolTip.GetTip(control)?.ToString();
        h.Window.MouseMove(new Point(1, 1));
        Harness.Pump();
        return tip;
    }


    /// <summary>Waits (pumping the UI) until an asynchronous check, such as a query on the server, holds.</summary>
    public static async Task UntilAsync(Func<Task<bool>> done, string what, int seconds = 60)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!await done())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            Harness.Pump();
            await Task.Delay(50);
        }

        Harness.Pump();
    }

    /// <summary>Whether the explorer shows a row with this label.</summary>
    public static bool TryFindRow(this User u, string label)
    {
        try
        {
            u.TreeRow(label);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Types a value into a number box.</summary>
    public static void Number(this User u, string name, decimal value)
    {
        var box = u.Find<NumericUpDown>(name).GetVisualDescendants().OfType<TextBox>().First();
        u.TypeInto(box, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.Press(PhysicalKey.Tab);
    }
}
