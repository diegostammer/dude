using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The maintenance plan designer as a user works it: tasks dragged from the toolbox (and clicked) onto a subplan's
/// canvas, cards moved, arrows drawn from a card's dot to another card for success, failure and completion, an arrow's
/// kind changed, cards and arrows deleted, the flow's problems shown, a second subplan, the schedule, folders and email,
/// the cards arranged; the plan saved as Agent jobs (an arrow that skips ahead a go-to step), loaded back, renamed,
/// a subplan removed; a plan the form editor made opened in the designer and saved to the same T-SQL.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerMaintenanceDesignerUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Operator = "dude_designer_dba";

    private static IDataTransfer Task(string task)
    {
        var item = new DataTransferItem();
        item.Set(MaintenanceCanvas.TaskFormat, task);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    private static IDataTransfer PlainText(string text)
    {
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, text);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    private static async Task<MaintenanceDesignerViewModel> Designer(Harness h)
    {
        var designer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MaintenanceDesignerViewModel>();
        await Until(() => !designer.IsBusy && designer.Subplan is not null, "the designer");
        designer.StatusIsError.ShouldBeFalse(designer.Status);
        return designer;
    }

    /// <summary>Saves (answering yes) and waits for the plan to be loaded again.</summary>
    private static async Task Save(User u, MaintenanceDesignerViewModel designer, int statements)
    {
        u.Click(u.Find<Button>(T("Ms.Designer.Save")));
        u.Click(u.Find<Button>("ConfirmYes"));
        try
        {
            await Until(() => !designer.IsBusy && designer.Status == Format("Admin.Done", statements), "the plan to save", 120);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"{e.Message} (status: {designer.Status})", e);
        }

        designer.StatusIsError.ShouldBeFalse(designer.Status);
    }

    private static MaintenanceTaskNode Card(MaintenanceDesignerViewModel designer, string task) => designer.Subplan!.Nodes.Single(n => n.Task == task);

    private static IEnumerable<(string, string, MaintenanceLinkKind)> Arrows(MaintenanceDesignerViewModel designer) =>
        designer.Subplan!.Arrows.Select(a => (a.From.Task, a.To.Task, a.Kind)).OrderBy(a => a.Item1, StringComparer.Ordinal).ThenBy(a => a.Item2, StringComparer.Ordinal);

    private async Task<string[]> Steps(string job) =>
        [.. ((string)(await Server.ScalarAsync($"""
            SELECT STRING_AGG(CONCAT(s.step_name, ':', s.on_success_action, '/', s.on_success_step_id, ':', s.on_fail_action, '/', s.on_fail_step_id), '|') WITHIN GROUP (ORDER BY s.step_id)
            FROM msdb.dbo.sysjobsteps s JOIN msdb.dbo.sysjobs j ON j.job_id = s.job_id WHERE j.name = N'{job}'
            """))!).Split('|')];

    private async Task<int> Jobs(string plan) => (int)(await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobs WHERE description = N'{MaintenancePlans.Marker}: {plan}'"))!;

    [AvaloniaFact]
    [Feature("UIUX-0124")]
    public async Task A_plan_is_drawn_saved_loaded_renamed_and_a_form_plan_opens_in_the_designer()
    {
        var db = await Server.NewDatabaseAsync("mdes");
        var plan = Unique("dude_flow");
        var renamed = plan + "_r";
        var formPlan = Unique("dude_form");
        await Server.ExecuteAsync($"IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'{Operator}') EXEC msdb.dbo.sp_add_operator @name = N'{Operator}', @email_address = N'dba@example.com';");
        var (h, u, _) = Open();
        h.Window.Width = 1700;
        h.Window.Height = 900;
        try
        {
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "maintenance-plans");
                await u.Act(admin, "Ms.A.PlanDesigner");
                var designer = await Designer(h);
                designer.Subplans.ShouldHaveSingleItem().Name.ShouldBe("Subplan_1");
                designer.Problem.ShouldBe(Format("Ms.Designer.NoTasks", "Subplan_1"));
                u.TypeInto(u.Find<TextBox>(T("Ms.Designer.Plan")), string.Empty);
                designer.Problem.ShouldBe(T("Ms.Designer.NoPlanName"));
                u.TypeInto(u.Find<TextBox>(T("Ms.Designer.Plan")), plan);
                var canvas = u.Find<MaintenanceCanvas>(T("Ms.Designer.Canvas"));
                Point On(double x, double y) => canvas.TranslatePoint(new Point(x, y), h.Window)!.Value;

                // Tasks onto the canvas: dragged (where it lands), clicked, and clicked with a wobble of the mouse.
                u.Drag(u.Find<Button>("CHECKDB"), Task("CHECKDB"), at: On(120, 300));
                u.Drag(u.Find<Button>("SHRINK"), PlainText("SHRINK"), at: On(500, 400)); // not a task: nothing lands
                (Card(designer, "CHECKDB").X, Card(designer, "CHECKDB").Y).ShouldBe((36, 271));
                u.Click(u.Find<Button>("REBUILD"));
                u.Slide(u.Find<Button>("BACKUP"), new Point(20, 10), new Point(22, 11));
                u.Click(u.Find<Button>("HISTORY CLEANUP"));
                designer.Subplan!.Nodes.Select(n => n.Task).ShouldBe(["CHECKDB", "REBUILD", "BACKUP", "HISTORY CLEANUP"]);
                (Card(designer, "BACKUP").X, Card(designer, "HISTORY CLEANUP").X).ShouldBe((430, 630));
                u.Click(u.Find<Button>("CHECKDB")); // already there: selected, not added again
                designer.SelectedNode.ShouldBe(Card(designer, "CHECKDB"));
                designer.Problem.ShouldBe(Format("Ms.Designer.SeveralStarts", "Subplan_1"));

                // Arrows from a card's dot: success, success, failure (skipping ahead), completion.
                u.Slide(canvas, new Point(204, 300), new Point(314, 69));
                u.Slide(canvas, new Point(398, 69), new Point(514, 69));
                u.Pick(T("Ms.Designer.NewArrows"), T("Ms.Designer.Kind.Failure"));
                u.Slide(canvas, new Point(204, 300), new Point(714, 69));
                u.Pick(T("Ms.Designer.NewArrows"), T("Ms.Designer.Kind.Completion"));
                u.Slide(canvas, new Point(598, 69), new Point(714, 69));
                u.Pick(T("Ms.Designer.NewArrows"), T("Ms.Designer.Kind.Success"));
                Arrows(designer).ShouldBe(
                [
                    ("BACKUP", "HISTORY CLEANUP", MaintenanceLinkKind.Completion),
                    ("CHECKDB", "HISTORY CLEANUP", MaintenanceLinkKind.Failure),
                    ("CHECKDB", "REBUILD", MaintenanceLinkKind.Success),
                    ("REBUILD", "BACKUP", MaintenanceLinkKind.Success),
                ]);
                designer.Problem.ShouldBe(Format("Ms.Designer.NoDatabases", "Subplan_1"));

                // An arrow clicked and its kind changed; a card dragged lower.
                u.ClickAt(canvas, new Point(414, 69));
                designer.SelectedArrow.ShouldNotBeNull().To.Task.ShouldBe("BACKUP");
                u.Pick(T("Ms.Designer.Arrow"), T("Ms.Designer.Kind.Completion"));
                designer.SelectedArrow.Kind.ShouldBe(MaintenanceLinkKind.Completion);
                u.Slide(canvas, new Point(60, 290), new Point(60, 240));
                (Card(designer, "CHECKDB").X, Card(designer, "CHECKDB").Y).ShouldBe((36, 221));

                // What cannot make a job: two success arrows out of a card, arrows going round.
                u.Slide(canvas, new Point(204, 250), new Point(514, 69));
                designer.Problem.ShouldBe(Format("Ms.Designer.TwoWays", "Subplan_1"));
                u.Press(PhysicalKey.Delete);
                u.Slide(canvas, new Point(798, 69), new Point(314, 69));
                designer.Problem.ShouldBe(Format("Ms.Designer.Cycle", "Subplan_1"));
                h.Screenshot("mssql-maintenance-designer-cycle");
                u.Press(PhysicalKey.Delete);
                designer.Subplan.Arrows.Count.ShouldBe(4);

                // Deleting: a card with the button, an arrow and a card with the Delete key; a drag that ends on nothing,
                // on its own card or on a card already joined draws nothing new; a click on the sheet selects nothing.
                u.Click(u.Find<Button>("SHRINK"));
                Card(designer, "SHRINK").X.ShouldBe(830);
                u.Click(u.Find<Button>(T("Ms.Designer.Delete")));
                u.Drag(u.Find<Button>("STATISTICS"), Task("STATISTICS"), at: On(700, 420));
                u.Slide(canvas, new Point(798, 69), new Point(700, 420));
                u.Slide(canvas, new Point(798, 69), new Point(400, 470));
                u.Slide(canvas, new Point(798, 69), new Point(714, 69));
                u.Slide(canvas, new Point(204, 250), new Point(314, 69));
                designer.Subplan.Arrows.Count.ShouldBe(5);
                u.ClickAt(canvas, new Point(400, 470));
                designer.HasSelection.ShouldBeFalse();
                u.Press(PhysicalKey.Delete);
                u.Press(PhysicalKey.A);
                u.ClickAt(canvas, new Point(700, 420));
                designer.SelectedNode.ShouldBe(Card(designer, "STATISTICS"));
                u.Press(PhysicalKey.Delete); // the card goes with its arrow
                (designer.Subplan.Nodes.Count, designer.Subplan.Arrows.Count).ShouldBe((4, 4));

                // The subplan: name, databases, schedule, folders, email.
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Subplan")), string.Empty);
                designer.Problem.ShouldBe(Format("Ms.Designer.NoSubplanName", string.Empty));
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Subplan")), "Subplan_1");
                u.Check(db);
                designer.Problem.ShouldBeEmpty();
                u.Pick(T("Ms.F.Schedule"), "DAILY");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.At")), "01:15");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.BackupFolder")), "/var/opt/mssql/data/dude_designer");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.KeepDays")), "3");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.ReportFolder")), "/var/opt/mssql/log/dude_designer");
                u.Pick(T("Agent.EmailOperator"), Operator);
                u.Check(T("Ms.F.EmailOnFailure"));
                designer.Script.ShouldContain("@step_name=N'CHECKDB'");
                designer.Script.ShouldContain("@on_success_action=3, @on_fail_action=4, @on_fail_step_id=4");

                // A second subplan: one task, on demand, no report; its name must differ.
                u.Click(u.Find<Button>(T("Ms.Designer.AddSubplan")));
                designer.Subplan.Name.ShouldBe("Subplan_2");
                designer.Problem.ShouldBe(Format("Ms.Designer.NoTasks", "Subplan_2"));
                u.Click(u.Find<Button>("SHRINK"));
                u.Check(db);
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Subplan")), "Subplan_1");
                designer.Problem.ShouldBe(Format("Ms.Designer.SameName", "Subplan_1"));
                u.TypeInto(u.Find<TextBox>(T("Ms.F.Subplan")), "weekly");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.ReportFolder")), string.Empty);
                designer.Problem.ShouldBeEmpty();

                // Back to the first subplan: its cards arranged in columns along the arrows.
                u.ClickInList(u.Find<ListBox>(T("Ms.Designer.Subplans")), "Subplan_1");
                designer.Subplan.Name.ShouldBe("Subplan_1");
                u.Click(u.Find<Button>(T("Ms.Designer.Arrange")));
                designer.Subplan.Nodes.Select(n => (n.Task, n.X, n.Y)).ShouldBe([("CHECKDB", 30, 40), ("REBUILD", 250, 40), ("BACKUP", 470, 40), ("HISTORY CLEANUP", 690, 40)]);
                h.Screenshot("mssql-maintenance-plan-designer");

                // Saved: a job per subplan, the failure arrow a go-to step; loaded back the same.
                await Save(u, designer, 6);
                (await Steps($"{plan}.Subplan_1")).ShouldBe(["CHECKDB:3/0:4/4", "REBUILD:3/0:3/0", "BACKUP:3/0:3/0", "HISTORY CLEANUP:1/0:2/0"]);
                designer.Subplans.Select(s => s.Name).ShouldBe(["Subplan_1", "weekly"]);
                designer.Subplan.Name.ShouldBe("Subplan_1");
                Arrows(designer).ShouldBe(
                [
                    ("BACKUP", "HISTORY CLEANUP", MaintenanceLinkKind.Completion),
                    ("CHECKDB", "HISTORY CLEANUP", MaintenanceLinkKind.Failure),
                    ("CHECKDB", "REBUILD", MaintenanceLinkKind.Success),
                    ("REBUILD", "BACKUP", MaintenanceLinkKind.Completion),
                ]);
                var loaded = designer.Subplan;
                (loaded.Schedule, loaded.At, loaded.BackupFolder, loaded.KeepDays, loaded.ReportFolder, loaded.Operator, loaded.EmailOnFailure)
                    .ShouldBe(("DAILY", "01:15", "/var/opt/mssql/data/dude_designer", "3", "/var/opt/mssql/log/dude_designer", Operator, true));
                loaded.Databases.Single(d => d.Name == db).IsChecked.ShouldBeTrue();
                var weekly = designer.Subplans[1];
                (weekly.Schedule, weekly.ReportFolder, weekly.BackupFolder, weekly.Operator).ShouldBe(("ON DEMAND", string.Empty, "/var/opt/mssql/data/backups", string.Empty));

                // Saving cancelled changes nothing; a plan without a name is not saved.
                u.Click(u.Find<Button>(T("Ms.Designer.Save")));
                u.Click(u.Find<Button>("ConfirmNo"));
                designer.Status.ShouldBe(Format("Admin.Done", 6));
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !designer.IsBusy, "the reload");
                designer.Subplans.Count.ShouldBe(2);
                u.TypeInto(u.Find<TextBox>(T("Ms.Designer.Plan")), string.Empty);
                u.Click(u.Find<Button>(T("Ms.Designer.Save")));
                (designer.Status, designer.StatusIsError).ShouldBe((T("Ms.Designer.NoPlanName"), true));

                // Renamed: the old jobs go, the new ones come; then a subplan removed.
                u.TypeInto(u.Find<TextBox>(T("Ms.Designer.Plan")), renamed);
                await Save(u, designer, 8);
                (await Jobs(plan), await Jobs(renamed)).ShouldBe((0, 2));
                u.ClickInList(u.Find<ListBox>(T("Ms.Designer.Subplans")), "weekly");
                u.Click(u.Find<Button>(T("Ms.Designer.RemoveSubplan")));
                designer.Subplan.Name.ShouldBe("Subplan_1");
                await Save(u, designer, 5);
                (await Jobs(renamed)).ShouldBe(1);

                // The last subplan removed: nothing to save until one is added; the script opens in a console.
                u.Click(u.Find<Button>(T("Ms.Designer.RemoveSubplan")));
                designer.HasSubplan.ShouldBeFalse();
                designer.Problem.ShouldBe(T("Ms.Designer.NoSubplans"));
                u.Click(u.Find<Button>(T("Ms.Designer.AddSubplan")));
                designer.Subplan.Name.ShouldBe("Subplan_1");
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !designer.IsBusy, "the reload");
                designer.Subplan.Nodes.Count.ShouldBe(4);
                u.Click(u.Find<Button>(T("File.OpenInConsole")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldContain($"@job_name=N'{renamed}.Subplan_1'");

                // A plan the form editor made, opened from the plans list: saved again, it is the form's T-SQL.
                var form = new MaintenanceSubplan { Plan = formPlan, Name = "nightly", Tasks = ["CHECKDB", "STATISTICS"], Databases = [db], StopOnFailure = true };
                foreach (var statement in MaintenancePlans.Create(form))
                {
                    await Server.ExecuteAsync(statement, "msdb");
                }

                h.ViewModel.Factory.OpenDocument(admin);
                await u.Category(admin, "maintenance-subplans");
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, formPlan);
                await u.Act(admin, "Ms.A.DesignPlan");
                var opened = await Designer(h);
                opened.PlanName.ShouldBe(formPlan);
                Arrows(opened).ShouldBe([("CHECKDB", "STATISTICS", MaintenanceLinkKind.Success)]);
                opened.Script.ShouldBe(string.Join("\nGO\n", MaintenancePlans.Create(form)));
                await Save(u, opened, 2);
                (await Steps($"{formPlan}.nightly")).ShouldBe(["CHECKDB:3/0:2/0", "STATISTICS:1/0:2/0"]);

                // A designer tab reopens on its plan, for its data source only.
                var source = h.Services.DataSources.FindByName("Ms")!;
                h.ViewModel.CreateDocument(MaintenanceDesignerViewModel.KindName, $"{MaintenanceDesignerViewModel.KindName}:{Guid.NewGuid():N}:x").ShouldBeNull();
                h.ViewModel.CreateDocument(MaintenanceDesignerViewModel.KindName, $"{MaintenanceDesignerViewModel.KindName}:{source.Id:N}:{formPlan}")
                    .ShouldBeOfType<MaintenanceDesignerViewModel>().PlanName.ShouldBe(formPlan);
                h.ViewModel.CreateDocument(MaintenanceDesignerViewModel.KindName, $"{MaintenanceDesignerViewModel.KindName}:{source.Id:N}:")
                    .ShouldBeOfType<MaintenanceDesignerViewModel>().PlanName.ShouldBe("MaintenancePlan");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            h.Window.Width = 1280;
            h.Window.Height = 800;
            foreach (var name in new[] { plan, renamed, formPlan })
            {
                await Server.ExecuteAsync(MaintenancePlans.ForEachJob(name, drop: true), "msdb");
            }
        }
    }

    [AvaloniaFact]
    [Feature("AUTO-0076", "UIUX-0124")]
    public async Task The_form_editor_reads_on_demand_and_windows_folders_and_leaves_arrows_to_the_designer()
    {
        var db = await Server.NewDatabaseAsync("mform");
        var plan = Unique("dude_quirks");

        // An on-demand subplan reporting to a Windows folder (a plan of a Windows server), and one with arrows.
        var windows = new MaintenanceSubplan { Plan = plan, Name = "windows", Tasks = ["CHECKDB"], Databases = [db], ReportFolder = @"C:\Maintenance\Reports" };
        var arrows = new MaintenanceSubplan
        {
            Plan = plan,
            Name = "arrows",
            Tasks = ["CHECKDB", "STATISTICS", "HISTORY CLEANUP"],
            Databases = [db],
            Links =
            [
                new("CHECKDB", "STATISTICS", MaintenanceLinkKind.Success),
                new("CHECKDB", "HISTORY CLEANUP", MaintenanceLinkKind.Failure),
                new("STATISTICS", "HISTORY CLEANUP", MaintenanceLinkKind.Completion),
            ],
        };
        await Server.ExecuteAsync(SqlAgent.SaveJob(MaintenancePlans.Job(windows)), "msdb");
        foreach (var statement in MaintenancePlans.Create(arrows))
        {
            await Server.ExecuteAsync(statement, "msdb");
        }

        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "maintenance-subplans");

                // Changed in the form: on demand, the time a schedule would get is 02:00; the report folder is the server's.
                u.Select(admin, windows.Job);
                admin.Selected!["flow"].ShouldBe("LIST");
                await u.Act(admin, "Ms.A.EditSubplan");
                u.Find<ComboBox>(T("Ms.F.Schedule")).SelectedItem.ShouldBe("ON DEMAND");
                u.Find<TextBox>(T("Ms.F.ReportFolder")).Text.ShouldBe(@"C:\Maintenance\Reports");
                u.Pick(T("Ms.F.Schedule"), "DAILY");
                u.Find<TextBox>(T("Ms.F.At")).Text.ShouldBe("02:00");
                admin.Task!.Script.ShouldContain(@"@output_file_name=N'C:\Maintenance\Reports\" + windows.Job + ".txt'");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // A subplan with arrows is not offered to the form (it would make them a straight list): the designer is.
                u.Select(admin, arrows.Job);
                admin.Selected!["flow"].ShouldBe("ARROWS");
                u.TryFind<Button>(T("Ms.A.EditSubplan")).ShouldBeNull();
                await u.Act(admin, "Ms.A.DesignPlan");
                var designer = await Designer(h);
                designer.PlanName.ShouldBe(plan);
                designer.Subplans.Select(s => s.Name).ShouldBe(["arrows", "windows"]);
                Arrows(designer).ShouldBe(
                [
                    ("CHECKDB", "HISTORY CLEANUP", MaintenanceLinkKind.Failure),
                    ("CHECKDB", "STATISTICS", MaintenanceLinkKind.Success),
                    ("STATISTICS", "HISTORY CLEANUP", MaintenanceLinkKind.Completion),
                ]);
                designer.Subplans[1].ReportFolder.ShouldBe(@"C:\Maintenance\Reports");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync(MaintenancePlans.ForEachJob(plan, drop: true), "msdb");
        }
    }
}
