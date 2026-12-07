using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Tools.Backup;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The MySQL Enterprise documents' edge cases that need no server: nothing chosen, answers declined, unreachable servers.</summary>
public class MySqlEnterpriseUnitTests
{
    /// <summary>A MySQL data source nothing listens for.</summary>
    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource
        {
            Name = "Nowhere",
            DriverId = "mysql",
            Host = "127.0.0.1",
            Port = 1,
            Database = "shop",
            User = "root",
            PasswordSource = PasswordSource.None,
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });

    private static DataSourceNode Node(Harness h, DataSource source) => new(h.ViewModel.Factory.Explorer, source);

    private static T Open<T>(Harness h, DataSource source, string kind)
        where T : DudeDocument => h.ViewModel.OpenAdmin(kind, Node(h, source)).ShouldBeOfType<T>();

    private static Task<bool> No(string title, string message) => Task.FromResult(false);

    private static BackupHistoryEntry Entry(string format = "BACKUP-DIR", string binlog = "") =>
        new(7, "2026-12-07 10:00:00", "2026-12-07 10:01:00", "FULL", format, "/backups/full", "SUCCESS", "NO_ERROR", binlog, 0, "/var/lib/mysql/", "mysqlbackup backup");

    [AvaloniaFact]
    public void The_views_start_their_own_document_only()
    {
        using var h = new Harness();
        var source = Unreachable(h);
        var views = new (Func<UserControl> View, Func<object> Document)[]
        {
            (() => new EnterpriseBackupHistoryView(), () => new EnterpriseBackupHistoryViewModel(h.Services, source)),
            (() => new MySqlAuditView(), () => new MySqlAuditViewModel(h.Services, source)),
            (() => new MySqlFirewallView(), () => new MySqlFirewallViewModel(h.Services, source)),
        };
        var main = h.Window.Content;
        foreach (var (view, document) in views)
        {
            foreach (var context in new[] { "not a document", document() })
            {
                var shown = view();
                shown.DataContext = context;
                h.Window.Content = shown;
                Harness.Pump();
                h.Window.Content = main;
                Harness.Pump();
            }
        }
    }

    [AvaloniaFact]
    public void Tabs_come_back_from_the_session_for_their_data_source_only()
    {
        using var h = new Harness();
        var source = Unreachable(h);
        foreach (var kind in new[] { EnterpriseBackupHistoryViewModel.KindName, MySqlAuditViewModel.KindName, MySqlFirewallViewModel.KindName })
        {
            h.ViewModel.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}").ShouldBeNull(kind);
            h.ViewModel.CreateDocument(kind, $"{kind}:{source.Id:N}").ShouldNotBeNull(kind);
        }

        foreach (var kind in new[] { EnterpriseBackupViewModel.KindName, EnterpriseRestoreViewModel.KindName })
        {
            h.ViewModel.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}:{Guid.NewGuid():N}").ShouldBeNull(kind);
            h.ViewModel.CreateDocument(kind, $"{kind}:{source.Id:N}:{Guid.NewGuid():N}").ShouldNotBeNull(kind);
        }

        // The explorer's menu asks with the data source selected; without a listener nothing opens.
        var explorer = new ExplorerToolViewModel(h.Services) { Selected = Node(h, source) };
        explorer.OpenEnterpriseRestore();
    }

    [AvaloniaFact]
    public async Task Backup_profiles_copy_choose_folders_and_have_no_built_in_engine()
    {
        using var h = new Harness();
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var backup = Open<EnterpriseBackupViewModel>(h, Unreachable(h), EnterpriseBackupViewModel.KindName);
        var copied = new List<string>();
        backup.CopyRequested += (_, text) => copied.Add(text);

        new EnterpriseBackupViewModel(h.Services, Unreachable(h)).CopyCommand(); // nobody listens
        backup.CopyCronLine(); // not scheduled: nothing to copy
        backup.CopyCommand();
        copied.Single().ShouldContain("mysqlbackup");

        dialogs.Folders.Enqueue("/backups/picked");
        await backup.Browse();
        backup.FilePath.ShouldBe("/backups/picked");

        backup.ApplyLog = true;
        backup.Options("/f", f => f).ApplyLog.ShouldBeTrue();
        backup.BackupKind = backup.Kinds[1];
        backup.Options("/f", f => f).ApplyLog.ShouldBeFalse();

        var builtIn = typeof(EnterpriseBackupViewModel).GetMethod("RunBuiltInAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Should.Throw<TargetInvocationException>(() => builtIn.Invoke(backup, ["f", (Action<double>)(_ => { }), (Action<string>)(_ => { }), CancellationToken.None])).InnerException.ShouldBeOfType<NotSupportedException>();
    }

    [AvaloniaFact]
    public async Task The_recovery_wizard_checks_folders_here_and_says_what_is_missing()
    {
        using var h = new Harness();
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var restore = Open<EnterpriseRestoreViewModel>(h, Unreachable(h), EnterpriseRestoreViewModel.KindName);
        restore.ChecksPassed.ShouldBeFalse(); // not checked yet

        // A folder backup of the history (without a binary log) is taken as a folder.
        restore.SourceKind = restore.Sources[1];
        restore.Use(Entry());
        restore.IsImage.ShouldBeFalse();
        restore.BinlogFiles.ShouldBeEmpty();
        restore.Use(Entry("IMAGE", "binlog.000002"));
        restore.BinlogFiles.ShouldBe("/var/lib/mysql/binlog.000002");
        restore.Backups.Add(Entry());
        restore.SelectedBackup = restore.Backups[0];
        restore.FilePath.ShouldBe("/backups/full");
        restore.SelectedBackup = null;
        Entry().ToString().ShouldBe("2026-12-07 10:00:00 · FULL · /backups/full");
        BackupHistoryEntry.From(["1", "s", "e", "FULL", "IMAGE", "/w", "SUCCESS", "NO_ERROR", "", "", "/d/", "mysqlbackup --backup-image=/i.mbi"]).Location.ShouldBe("/i.mbi");

        // Browsing: an image is a file, a folder a folder.
        dialogs.Files.Enqueue(["/backups/one.mbi"]);
        restore.SourceKind = restore.Sources[1];
        await restore.Browse();
        restore.FilePath.ShouldBe("/backups/one.mbi");
        dialogs.Folders.Enqueue("/backups/folder");
        restore.SourceKind = restore.Sources[0];
        await restore.Browse();
        restore.FilePath.ShouldBe("/backups/folder");

        // Previewing a folder here lists it; one that is not there says so.
        var folder = Directory.CreateTempSubdirectory("dude-meb-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "backup-my.cnf"), "[mysqld]");
            restore.FilePath = folder;
            await restore.Preview();
            restore.Contents.ShouldContain("backup-my.cnf");
            restore.FilePath = Path.Combine(folder, "missing");
            await restore.Preview();
            restore.StatusIsError.ShouldBeTrue();

            // Checks here: the backup is missing, the data folder is empty, the server cannot say where its data is.
            restore.DataDir = Path.Combine(folder, "data");
            await restore.RunChecks();
            restore.Checks.Select(c => c.Passed).ShouldBe([false, true, true]);
            restore.Checks[0].Mark.ShouldBe("✗");
            restore.Checks[2].Detail.ShouldBe(T("MebRestore.ServerDown"));
            restore.ChecksPassed.ShouldBeFalse();
            restore.Force = true;
            restore.ChecksPassed.ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // A replay needs binary log files and a position; the server must be reachable.
        restore.BinlogFiles = string.Empty;
        await restore.Replay();
        restore.Status.ShouldBe(T("MebRestore.NoBinlog"));
        restore.BinlogFiles = "/var/lib/mysql/binlog.000002";
        restore.StartPosition = "4";
        await restore.Replay();
        restore.StatusIsError.ShouldBeTrue();
        restore.Status.ShouldNotBe(T("MebRestore.NoBinlog"));

        var builtIn = typeof(EnterpriseRestoreViewModel).GetMethod("RunBuiltInAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Should.Throw<TargetInvocationException>(() => builtIn.Invoke(restore, ["f", (Action<double>)(_ => { }), (Action<string>)(_ => { }), CancellationToken.None])).InnerException.ShouldBeOfType<NotSupportedException>();

        // The wizard's options come back with the tab.
        restore.ReplayPort = 3307;
        var again = (EnterpriseRestoreViewModel)h.ViewModel.CreateDocument(EnterpriseRestoreViewModel.KindName, restore.Id)!;
        again.RestoreState(restore.CaptureState());
        again.ReplayPort.ShouldBe(3307);
        again.RestoreState(new Dictionary<string, string>(StringComparer.Ordinal) { ["replayPort"] = "x" });
        again.ReplayPort.ShouldBe(3307);
    }

    [AvaloniaFact]
    public void The_history_restores_only_with_a_backup_chosen_and_says_why_details_fail()
    {
        using var h = new Harness();
        var history = new EnterpriseBackupHistoryViewModel(h.Services, Unreachable(h));
        history.RestoreSelected(); // nothing chosen
        history.Selected = Entry();
        history.RestoreSelected(); // nobody listens
        Harness.Pump();
        history.StatusIsError.ShouldBeTrue();
        history.Details.ShouldBeEmpty();
        history.Selected = null;
    }

    [AvaloniaFact]
    public async Task Audit_commands_need_a_choice_can_be_declined_and_report_failures()
    {
        using var h = new Harness();
        var audit = new MySqlAuditViewModel(h.Services, Unreachable(h)) { Confirm = No };
        await audit.RemoveFilter();
        await audit.Assign();
        await audit.Unassign();
        audit.Status.ShouldBeNull();

        audit.SelectedFilter = new AuditFilter("f", "{}");
        audit.FilterName.ShouldBe("f");
        audit.SelectedFilter = null;
        audit.Preset = null;
        await audit.SaveFilter(); // declined
        audit.Status.ShouldBeNull();
        audit.Confirm = null;
        await audit.SaveFilter(); // the server cannot be reached
        audit.StatusIsError.ShouldBeTrue();
        audit.SelectedFilter.ShouldBeNull();
        new AuditFilter("f", "{}").ToString().ShouldBe("f");
        new AuditAssignment("u", "", "f").Account.ShouldBe("u");

        // Events of every kind, with what the log leaves out, exported with quoting where CSV needs it.
        foreach (var json in new[]
        {
            """{"timestamp":"t1","class":"connection","event":"connect","connection_id":3,"login":{"user":"app","host":"h"},"connection_data":{"status":0}}""",
            """{"timestamp":"t2","class":"table_access","account":{"user":"app","host":"h"},"table_access_data":{"query":"SELECT \"a\", 1"}}""",
            """{"timestamp":"t3","class":"query","query_data":{"query":"line\nbreak"}}""",
            """{"timestamp":"t4","class":"audit"}""",
        })
        {
            audit.Events.Add(AuditEvent.From(JsonNode.Parse(json)!.AsObject()));
        }

        audit.Events[0].Status.ShouldBe("0");
        audit.Events[3].User.ShouldBeEmpty();
        var csv = audit.Export(json: false);
        csv.ShouldContain("t2,table_access,,,app,h,\"SELECT \"\"a\"\", 1\",");
        csv.ShouldContain("\"line\nbreak\"");
        JsonNode.Parse(audit.Export(json: true))!.AsArray().Count.ShouldBe(4);

        // Without a file chooser, nothing is exported.
        h.ViewModel.FileDialogs = null;
        var opened = Open<MySqlAuditViewModel>(h, Unreachable(h), MySqlAuditViewModel.KindName);
        (await opened.SaveFile!("t", "audit.csv")).ShouldBeNull();
        audit.SaveFile = null;
        await audit.ExportEvents();
    }

    [AvaloniaFact]
    public async Task Firewall_commands_need_a_choice_can_be_declined_and_report_failures()
    {
        using var h = new Harness();
        var firewall = new MySqlFirewallViewModel(h.Services, Unreachable(h)) { Confirm = No };
        await firewall.SetMode("OFF");
        await firewall.AddMember();
        await firewall.RemoveMember();
        await firewall.AddRule();
        await firewall.RemoveRule();
        firewall.Status.ShouldBeNull();

        var account = new FirewallProfile("app@%", false, "OFF");
        account.ToString().ShouldBe("app@%");
        firewall.Selected = account; // its rules cannot be read
        Harness.Pump();
        firewall.StatusIsError.ShouldBeTrue();
        await firewall.AddMember(); // an account has no members
        firewall.SelectedMember = "x@%";
        await firewall.RemoveMember();
        firewall.SelectedRule = "SELECT ?";
        await firewall.RemoveRule(); // declined
        firewall.NewRule = "SELECT 1";
        await firewall.AddRule(); // declined
        var group = new FirewallProfile("g", true, "OFF");
        firewall.Selected = group;
        firewall.NewMember = " ";
        await firewall.AddMember();
        firewall.SelectedMember = null;
        await firewall.RemoveMember();
        firewall.SelectedRule = null;
        await firewall.RemoveRule();
        firewall.NewRule = " ";
        await firewall.AddRule();
        firewall.ModeStatements(account, "RESET").ShouldContain("DELETE FROM `mysql`.firewall_whitelist WHERE USERHOST = 'app@%'");
        firewall.ModeStatements(group, "RECORDING").Count.ShouldBe(2);
    }
}
