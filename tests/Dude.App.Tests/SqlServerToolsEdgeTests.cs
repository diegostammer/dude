using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the SQL Server log, dependency and permission tabs, on a scripted server: an error log without archives,
/// a retention the server keeps or ignores, audits named or missing, a dependency query refused, no principals and
/// effective permissions that cannot be read.
/// </summary>
public sealed class SqlServerToolsEdgeTests
{
    private static readonly string[] One = ["value"];

    [AvaloniaFact]
    public async Task The_error_log_without_archives_and_its_retention_kept_or_ignored()
    {
        var driver = new ScriptedSqlServerDriver().Answer("xp_instance_regread", One, ["12"]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var log = new MsLogViewModel(h.Services, driver.Source(h));
        log.EnsureStarted();
        await Until(() => !log.IsBusy && log.Retention == "12", "the error log");
        log.Archive.ShouldBeNull();
        driver.Executed.ShouldContain(s => s.Contains("EXEC xp_readerrorlog 0, 1", StringComparison.Ordinal));

        // The server keeps what was asked.
        log.Retention = "12";
        await log.ApplyRetention();
        log.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("MsLog.RetentionSet", 12));
        log.StatusIsError.ShouldBeFalse();

        // The server takes its retention from elsewhere (and does not say what it is).
        driver.Instead("xp_instance_regread", One, [""]);
        log.Retention = "20";
        await log.ApplyRetention();
        log.Status.ShouldBe(T("MsLog.RetentionElsewhere"));
        log.StatusIsError.ShouldBeTrue();
        log.Retention.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Audit_logs_of_a_named_audit_or_of_a_server_without_audits()
    {
        var driver = new ScriptedSqlServerDriver()
            .Answer("FROM sys.server_audits a JOIN", ["name", "path"], ["second", "/audit/"], ["named", "/audit/"])
            .Answer("sys.fn_get_audit_file", ["event_time", "action_id"], ["2026-01-01 00:00:00.000", "LGIS"]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = driver.Source(h);
        var named = new MsLogViewModel(h.Services, source, MsLogKind.Audit, "named");
        named.EnsureStarted();
        await Until(() => !named.IsBusy && named.Table.Rows.Count == 1, "the named audit");
        named.Audit.ShouldBe("named");
        named.AuditFiles.ShouldBe("/audit/named_*.sqlaudit");

        driver.Instead("FROM sys.server_audits a JOIN", ["name", "path"]);
        var none = new MsLogViewModel(h.Services, source, MsLogKind.Audit, id: "none");
        none.EnsureStarted();
        await Until(() => !none.IsBusy && none.Status is not null, "the server without audits");
        none.Audit.ShouldBeNull();
        none.Table.ShouldBe(TextTable.Empty);
    }

    [AvaloniaFact]
    public async Task A_dependency_query_the_server_refuses_leaves_the_branch_empty_with_the_error()
    {
        var driver = new ScriptedSqlServerDriver().Refuse("sys.sql_expression_dependencies", "VIEW DEFINITION permission denied");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var dependencies = new MsDependenciesViewModel(h.Services, driver.Source(h, "shop"), "dbo", "orders");
        dependencies.EnsureStarted();
        await Until(() => dependencies.StatusIsError, "the refusal");
        dependencies.Status.ShouldBe("VIEW DEFINITION permission denied");
        dependencies.Roots.ShouldAllBe(r => r.Children.Count == 0);
    }

    [AvaloniaFact]
    public async Task Permissions_without_principals_or_a_securable_and_effective_permissions_refused()
    {
        var driver = new ScriptedSqlServerDriver().Refuse("fn_my_permissions", "Cannot execute as the server principal");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = driver.Source(h);

        // No principal to show: nothing to read.
        var empty = new MsPermissionsViewModel(h.Services, source);
        empty.EnsureStarted();
        await Until(() => !empty.IsBusy && empty.Scopes.Count > 0, "the permissions");
        empty.Principal.ShouldBeNull();
        await empty.ShowEffective();
        empty.Effective.ShouldBe(TextTable.Empty);

        // A principal, then no securable; then effective permissions the server cannot read.
        driver.Answer("FROM sys.server_principals", One, ["app"]);
        var permissions = new MsPermissionsViewModel(h.Services, source, id: "app");
        permissions.EnsureStarted();
        await Until(() => !permissions.IsBusy && permissions.Principal == "app", "the principal");
        permissions.Securable = null;
        await Until(() => !permissions.IsBusy, "the reload");
        permissions.Permissions.ShouldBeEmpty();
        await permissions.ShowEffective();
        permissions.Effective.ShouldBe(TextTable.Empty);
        permissions.Securable = MsPermissionsViewModel.ServerScope;
        await Until(() => !permissions.IsBusy, "the server securable");
        await permissions.ShowEffective();
        permissions.StatusIsError.ShouldBeTrue();
        permissions.Status.ShouldBe("Cannot execute as the server principal");
    }
}
