using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Policy-Based Management in the SQL Server administration tab: the facets, conditions (one comparison or two joined by
/// AND/OR) and policies kept in msdb, a policy evaluated against all its targets or one (the run written to the policy
/// history), failing targets brought in line, the history, and the policies evaluated from a database.
/// </summary>
public static partial class MsCategories
{
    private const string Conditions = "SELECT name, facet, CAST(expression AS nvarchar(max)) FROM msdb.dbo.syspolicy_conditions WHERE is_system = 0 ORDER BY name";

    private static IEnumerable<MsCategory> Policies() =>
    [
        new("policy-conditions", false, "SELECT name, facet, ISNULL(description, '') AS description FROM msdb.dbo.syspolicy_conditions WHERE is_system = 0 ORDER BY name")
        {
            New = _ => Task.FromResult(Condition()),
            Actions =
            [
                new("Ms.A.EditSubplan") { Form = EditCondition },
                Drop with { Run = (_, r) => [PolicyManagement.DropCondition(r.Name)] },
            ],
        },
        new("policies", false, """
            SELECT p.name, c.name AS condition, c.facet, ISNULL(cat.name, '') AS category,
              CASE p.execution_mode WHEN 0 THEN 'ON DEMAND' WHEN 1 THEN 'ON CHANGE: PREVENT' WHEN 2 THEN 'ON CHANGE: LOG ONLY' ELSE 'ON SCHEDULE' END AS mode,
              ISNULL(os.object_set_name, '') AS object_set, CASE p.is_enabled WHEN 1 THEN 'ENABLED' ELSE '' END AS enabled,
              ISNULL((SELECT TOP (1) s.name FROM msdb.dbo.sysschedules s WHERE s.schedule_uid = p.schedule_uid), '') AS schedule, ISNULL(p.description, '') AS description
            FROM msdb.dbo.syspolicy_policies p JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id
            LEFT JOIN msdb.dbo.syspolicy_policy_categories cat ON cat.policy_category_id = p.policy_category_id
            LEFT JOIN msdb.dbo.syspolicy_object_sets os ON os.object_set_id = p.object_set_id
            WHERE p.is_system = 0 ORDER BY p.name
            """)
        {
            New = Policy,
            Actions =
            [
                new("Ms.A.Evaluate") { Form = (vm, r) => Evaluate(vm, r.Name) },
                new("Ms.A.EditSubplan") { Form = EditPolicy },
                new("Ms.A.Apply") { Form = Apply },
                new("Agent.History")
                {
                    Query = (_, r) => $"""
                        SELECT TOP (200) h.history_id, CONVERT(varchar(19), h.start_date, 120) AS started, CASE h.result WHEN 1 THEN 'PASS' ELSE 'FAIL' END AS run,
                          ISNULL(d.target_query_expression, '') AS target, CASE d.result WHEN 1 THEN 'PASS' WHEN 0 THEN 'FAIL' ELSE '' END AS result, ISNULL(d.result_detail, '') AS detail
                        FROM msdb.dbo.syspolicy_policy_execution_history h JOIN msdb.dbo.syspolicy_policies p ON p.policy_id = h.policy_id
                        LEFT JOIN msdb.dbo.syspolicy_policy_execution_history_details d ON d.history_id = h.history_id
                        WHERE p.name = {S(r.Name)} ORDER BY h.history_id DESC, d.target_query_expression;
                        """,
                },
                Drop with { Run = (_, r) => PolicyManagement.DropPolicy(r.Name, r["object_set"]) },
            ],
            Tools =
            [
                new MsTool("Ms.A.Facets")
                {
                    Query = _ => $"""
                        SELECT name AS facet, CASE WHEN name IN ({string.Join(", ", PolicyManagement.Facets.Select(f => S(f.Name)))}) THEN 'DUDE' ELSE '' END AS evaluated
                        FROM msdb.dbo.syspolicy_management_facets ORDER BY name
                        """,
                },
            ],
        },
    ];

    /// <summary>A comparison of the form's fields (property, operator, value with a suffix for the second one).</summary>
    private static PolicyComparison? Comparison(MsTask t, string suffix, string facet) =>
        t["property" + suffix].Split('.') is [var f, var property] && f == facet && t["value" + suffix].Length > 0
            ? new PolicyComparison(property, t["operator" + suffix], t["value" + suffix]) : null;

    private static MsTask Condition() => ConditionForm(null, null, null, string.Empty);

    /// <summary>
    /// The form of a condition: a new one, or (with its name) one changed in place, its fields filled from the condition
    /// as DUDE reads it (one comparison or two joined by AND/OR) on the same facet.
    /// </summary>
    private static MsTask ConditionForm(string? name, PolicyFacet? facetOf, PolicyCondition? current, string description)
    {
        string[] operators = [.. PolicyManagement.Operators.Keys];
        var first = current as PolicyComparison ?? (current as PolicyJunction)?.Left as PolicyComparison;
        var second = (current as PolicyJunction)?.Right as PolicyComparison;
        string[] properties = facetOf is null ? [.. PolicyManagement.Properties] : [.. facetOf.Properties.Select(p => $"{facetOf.Name}.{p.Name}")];
        string Full(PolicyComparison? comparison) => comparison is null ? string.Empty : $"{facetOf!.Name}.{comparison.Property}";
        return new MsTask(string.Empty, "msdb", t =>
        {
            var facet = PolicyManagement.Facet(t["property"].Split('.')[0])!;
            var left = Comparison(t, string.Empty, facet.Name);
            var conditionName = name ?? t["name"];
            if (conditionName.Length == 0 || left is null)
            {
                return [];
            }

            PolicyCondition condition = left;
            if (t["junction"].Length > 0)
            {
                if (Comparison(t, "2", facet.Name) is not { } right)
                {
                    return [];
                }

                condition = new PolicyJunction(t["junction"], left, right);
            }

            return [name is null ? PolicyManagement.AddCondition(conditionName, facet, condition, t["description"]) : PolicyManagement.UpdateCondition(conditionName, facet, condition, t["description"])];
        },
        [
            .. name is null ? new[] { Text("name", "DataSource.Name") } : [],
            Choice("property", "Inspector.Property", properties, Full(first)),
            Choice("operator", "Ms.F.Operator", operators, first?.Operator ?? "EQ"),
            Text("value", "Ms.F.Value", first?.Value ?? string.Empty),
            Choice("junction", "Ms.F.Junction", ["", "AND", "OR"], (current as PolicyJunction)?.Operator ?? string.Empty),
            Choice("property2", "Ms.F.Property2", properties, Full(second)).When(t => t["junction"].Length > 0),
            Choice("operator2", "Ms.F.Operator2", operators, second?.Operator ?? "EQ").When(t => t["junction"].Length > 0),
            Text("value2", "Ms.F.Value2", second?.Value ?? string.Empty).When(t => t["junction"].Length > 0),
            Text("description", "DataSource.About", description),
        ])
        {
            Hint = Loc.Instance["Ms.H.Condition"],
        };
    }

    /// <summary>The form holds one comparison or two joined by AND/OR.</summary>
    private static bool Editable(PolicyCondition condition) => condition is not PolicyJunction junction || junction is { Left: PolicyComparison, Right: PolicyComparison };

    /// <summary>Changes a condition DUDE can read (its facet stays); one it cannot read says so.</summary>
    private static async Task<MsTask> EditCondition(MsAdminViewModel vm, MsRow row)
    {
        var expression = await vm.ValueAsync($"SELECT CAST(expression AS nvarchar(max)) FROM msdb.dbo.syspolicy_conditions WHERE name = {S(row.Name)}", "msdb").ConfigureAwait(true);
        return PolicyManagement.Parse(expression) is { } condition && Editable(condition) && PolicyManagement.Facet(row["facet"]) is { } facet
            ? ConditionForm(row.Name, facet, condition, row["description"])
            : new MsTask(string.Empty, "msdb", _ => []) { Hint = Loc.Instance["Ms.H.NotEvaluated"] };
    }

    /// <summary>
    /// Changes a policy: its condition, category, description, and how it is evaluated (on demand, or enabled on an
    /// Agent schedule, whose failures the server keeps as its health state).
    /// </summary>
    private static async Task<MsTask> EditPolicy(MsAdminViewModel vm, MsRow row)
    {
        var conditions = await vm.NamesAsync($"SELECT name FROM msdb.dbo.syspolicy_conditions WHERE facet = {S(row["facet"])} ORDER BY name", "msdb").ConfigureAwait(true);
        var categories = await vm.NamesAsync("SELECT name FROM msdb.dbo.syspolicy_policy_categories ORDER BY name", "msdb").ConfigureAwait(true);
        var schedules = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysschedules ORDER BY name", "msdb").ConfigureAwait(true);
        string[] modes = ["ON DEMAND", "ON SCHEDULE"];
        var scheduled = row["mode"] == "ON SCHEDULE";
        return new MsTask(string.Empty, "msdb", t => PolicyManagement.UpdatePolicy(row.Name, t["condition"], t["category"], t["description"],
                t["mode"] == "ON SCHEDULE" ? PolicyManagement.OnSchedule : PolicyManagement.OnDemand, t["schedule"], t.On("enabled")),
            Choice("condition", "Design.Field.condition", conditions, row["condition"]),
            Choice("category", "Agent.Category", ["", .. categories], row["category"]),
            Text("description", "DataSource.About", row["description"]),
            Choice("mode", "Ms.F.EvaluationMode", modes, scheduled ? "ON SCHEDULE" : "ON DEMAND"),
            Choice("schedule", "Ms.F.Schedule", [PolicyManagement.NewSchedule, .. schedules], scheduled ? row["schedule"] : PolicyManagement.NewSchedule).When(t => t["mode"] == "ON SCHEDULE"),
            Check("enabled", "Agent.Enabled", !scheduled || row["enabled"] == "ENABLED").When(t => t["mode"] == "ON SCHEDULE"))
        {
            Hint = Loc.Instance["Ms.H.PolicyMode"],
        };
    }

    private static async Task<MsTask> Policy(MsAdminViewModel vm)
    {
        var conditions = (await vm.TableAsync(Conditions, "msdb").ConfigureAwait(true)).Rows.Where(r => PolicyManagement.Facet(r[1]) is not null).ToDictionary(r => r[0], r => r[1]);
        var categories = await vm.NamesAsync("SELECT name FROM msdb.dbo.syspolicy_policy_categories ORDER BY name", "msdb").ConfigureAwait(true);
        return new MsTask(string.Empty, "msdb", t => t["name"].Length == 0 || !conditions.TryGetValue(t["condition"], out var facet) ? []
            : [PolicyManagement.AddPolicy(t["name"], t["condition"], PolicyManagement.Facet(facet)!, t["category"], t["description"])],
            Text("name", "DataSource.Name"),
            Choice("condition", "Design.Field.condition", conditions.Keys),
            Choice("category", "Agent.Category", ["", .. categories]),
            Text("description", "DataSource.About"));
    }

    /// <summary>A policy's id, facet and condition as DUDE reads it (null when DUDE cannot evaluate it).</summary>
    private static async Task<(int Id, PolicyFacet? Facet, PolicyCondition? Condition)> PolicyAsync(MsAdminViewModel vm, string policy)
    {
        var row = (await vm.TableAsync($"""
            SELECT p.policy_id, c.facet, CAST(c.expression AS nvarchar(max)) FROM msdb.dbo.syspolicy_policies p
            JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id WHERE p.name = {S(policy)}
            """, "msdb").ConfigureAwait(true)).Rows[0];
        return (Number(row[0], 0), PolicyManagement.Facet(row[1]), PolicyManagement.Parse(row[2]));
    }

    /// <summary>
    /// Evaluates a policy against every target of its facet or the one chosen, and writes the run to the policy history
    /// when asked.
    /// </summary>
    private static async Task<MsTask> Evaluate(MsAdminViewModel vm, string policy)
    {
        var (id, facet, condition) = await PolicyAsync(vm, policy).ConfigureAwait(true);
        var targets = facet is null ? [] : await vm.NamesAsync($"SELECT {facet.Target} FROM {facet.From} ORDER BY 1", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            var only = t["target"].Length > 0 ? t["target"] : null;
            if (facet is null || condition is null || PolicyManagement.Evaluation(facet, condition, only) is not { } evaluation)
            {
                return [];
            }

            return [t.On("log") ? PolicyManagement.LoggedEvaluation(evaluation, id, only is null, facet.Level) : evaluation];
        },
        Choice("target", "Ms.F.Target", ["", .. targets]),
        Check("log", "Ms.F.LogHistory", true))
        {
            IsQuery = true,
            Hint = Loc.Instance[facet is null || condition is null ? "Ms.H.NotEvaluated" : "Ms.H.Evaluate"],
        };
    }

    /// <summary>The statements that bring the failing targets of a policy in line; the user picks the targets.</summary>
    private static async Task<MsTask> Apply(MsAdminViewModel vm, MsRow row)
    {
        var (_, facet, condition) = await PolicyAsync(vm, row.Name).ConfigureAwait(true);
        var failing = facet is not null && condition is not null && PolicyManagement.Evaluation(facet, condition) is { } evaluation
            ? (await vm.TableAsync(evaluation, "master").ConfigureAwait(true)).Rows.Where(r => r[2] == "FAIL").Select(r => r[0]).ToList()
            : [];
        return new MsTask(string.Empty, "master", t => [.. t.Ticked("targets").SelectMany(target => PolicyManagement.Fixes(facet!, condition!, target.Name))],
            Items("targets", "Ms.F.Failing", failing, failing))
        {
            Hint = Loc.Instance["Ms.H.Apply"],
        };
    }

    /// <summary>From a database: picks one of the policies on databases and evaluates it against that database.</summary>
    private static async Task<MsTask> EvaluateDatabase(MsAdminViewModel vm, MsRow row)
    {
        var policies = await vm.NamesAsync("""
            SELECT p.name FROM msdb.dbo.syspolicy_policies p JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id
            WHERE p.is_system = 0 AND c.facet = N'Database' ORDER BY p.name
            """, "msdb").ConfigureAwait(true);
        var expressions = (await vm.TableAsync("""
            SELECT p.name, CAST(c.expression AS nvarchar(max)) FROM msdb.dbo.syspolicy_policies p JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id
            WHERE p.is_system = 0 AND c.facet = N'Database'
            """, "msdb").ConfigureAwait(true)).Rows.ToDictionary(r => r[0], r => PolicyManagement.Parse(r[1]));
        var facet = PolicyManagement.Facet("Database")!;
        return new MsTask(string.Empty, "master", t => expressions.GetValueOrDefault(t["policy"]) is { } condition && PolicyManagement.Evaluation(facet, condition, row.Name) is { } evaluation ? [evaluation] : [],
            Choice("policy", "Ms.Cat.policies", policies))
        {
            IsQuery = true,
            Hint = Loc.Instance["Ms.H.Evaluate"],
        };
    }
}
