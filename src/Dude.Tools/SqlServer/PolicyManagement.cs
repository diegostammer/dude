using System.Globalization;
using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>A property of a facet DUDE evaluates: its T-SQL expression over the target, its type, and how to set it.</summary>
/// <param name="Name">The property's name in conditions (AutoClose, RecoveryModel).</param>
/// <param name="Sql">The value as a T-SQL expression over the target's catalog view.</param>
/// <param name="Type">Bool, Numeric or String (the condition's TypeClass).</param>
/// <param name="Fix">The statement that sets it ({0} the target quoted, {1} the value as the statement writes it), or null.</param>
public sealed record FacetProperty(string Name, string Sql, string Type, string? Fix);

/// <summary>A facet DUDE evaluates: where its targets come from and the properties it knows.</summary>
/// <param name="Name">The facet's name (Database, Login).</param>
/// <param name="From">The FROM clause listing the targets, with the alias the properties use.</param>
/// <param name="Target">The target's name as a T-SQL expression.</param>
/// <param name="Skeleton">The target set's type skeleton (Server/Database).</param>
/// <param name="Type">The target set's type (DATABASE).</param>
public sealed record PolicyFacet(string Name, string From, string Target, string Skeleton, string Type, IReadOnlyList<FacetProperty> Properties)
{
    public string Level => Skeleton.Split('/')[^1];
}

/// <summary>A comparison of a property with a value, or AND/OR of two conditions.</summary>
public abstract record PolicyCondition;

/// <summary>Property, operator (EQ, NE, GT, LT, GE, LE, LIKE) and value as text (True/False for flags).</summary>
public sealed record PolicyComparison(string Property, string Operator, string Value) : PolicyCondition;

/// <summary>Two conditions joined by AND or OR.</summary>
public sealed record PolicyJunction(string Operator, PolicyCondition Left, PolicyCondition Right) : PolicyCondition;

/// <summary>
/// Policy-Based Management on the server's own catalog in msdb: the facets DUDE evaluates (with the catalog views behind
/// their properties), conditions written in the expression XML the server stores, policies with their object and target
/// sets, and policies evaluated in T-SQL (each target passes or fails, the run written to the policy history) with the
/// statements that bring failing targets in line.
/// </summary>
public static class PolicyManagement
{
    /// <summary>The comparison operators of conditions, as the expression XML names them, with their T-SQL.</summary>
    public static IReadOnlyDictionary<string, string> Operators { get; } = new Dictionary<string, string>
    {
        ["EQ"] = "=",
        ["NE"] = "<>",
        ["GT"] = ">",
        ["LT"] = "<",
        ["GE"] = ">=",
        ["LE"] = "<=",
        ["LIKE"] = "LIKE",
    };

    /// <summary>The facets DUDE evaluates.</summary>
    public static IReadOnlyList<PolicyFacet> Facets { get; } =
    [
        new("Database", "sys.databases d", "d.name", "Server/Database", "DATABASE",
        [
            new("AutoClose", "d.is_auto_close_on", "Bool", "ALTER DATABASE {0} SET AUTO_CLOSE {1};"),
            new("AutoShrink", "d.is_auto_shrink_on", "Bool", "ALTER DATABASE {0} SET AUTO_SHRINK {1};"),
            new("AutoCreateStatisticsEnabled", "d.is_auto_create_stats_on", "Bool", "ALTER DATABASE {0} SET AUTO_CREATE_STATISTICS {1};"),
            new("AutoUpdateStatisticsEnabled", "d.is_auto_update_stats_on", "Bool", "ALTER DATABASE {0} SET AUTO_UPDATE_STATISTICS {1};"),
            new("Trustworthy", "d.is_trustworthy_on", "Bool", "ALTER DATABASE {0} SET TRUSTWORTHY {1};"),
            new("ReadOnly", "d.is_read_only", "Bool", null),
            new("RecoveryModel", "d.recovery_model_desc", "String", "ALTER DATABASE {0} SET RECOVERY {1};"),
            new("PageVerify", "d.page_verify_option_desc", "String", "ALTER DATABASE {0} SET PAGE_VERIFY {1};"),
            new("CompatibilityLevel", "d.compatibility_level", "Numeric", "ALTER DATABASE {0} SET COMPATIBILITY_LEVEL = {1};"),
            new("Owner", "SUSER_SNAME(d.owner_sid)", "String", "ALTER AUTHORIZATION ON DATABASE::{0} TO {1};"),
        ]),
        new("Login", "sys.server_principals p LEFT JOIN sys.sql_logins s ON s.principal_id = p.principal_id", "p.name", "Server/Login", "LOGIN",
        [
            new("PasswordPolicyEnforced", "ISNULL(s.is_policy_checked, 0)", "Bool", "ALTER LOGIN {0} WITH CHECK_POLICY = {1};"),
            new("PasswordExpirationEnabled", "ISNULL(s.is_expiration_checked, 0)", "Bool", "ALTER LOGIN {0} WITH CHECK_EXPIRATION = {1};"),
            new("IsDisabled", "p.is_disabled", "Bool", null),
            new("DefaultDatabase", "p.default_database_name", "String", "ALTER LOGIN {0} WITH DEFAULT_DATABASE = {1};"),
        ]),
    ];

    /// <summary>What a facet's targets are restricted to (online databases; logins of people and groups, not internal ones).</summary>
    private static string Scope(PolicyFacet facet) => facet.Name == "Login" ? "p.type IN ('S', 'U', 'G') AND p.name NOT LIKE '##%'" : "d.state = 0";

    /// <summary>A facet DUDE evaluates, by name; null for the others.</summary>
    public static PolicyFacet? Facet(string name) => Facets.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every "Facet.Property" DUDE evaluates.</summary>
    public static IReadOnlyList<string> Properties { get; } = [.. Facets.SelectMany(f => f.Properties.Select(p => $"{f.Name}.{p.Name}"))];

    /// <summary>A property of a facet; null when DUDE does not know it.</summary>
    public static FacetProperty? Property(PolicyFacet facet, string name)
    {
        ArgumentNullException.ThrowIfNull(facet);
        return facet.Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Expression XML --------------------------------------------------------------------------------------------

    /// <summary>A condition as the expression XML the server keeps in syspolicy_conditions.</summary>
    public static string Expression(PolicyFacet facet, PolicyCondition condition)
    {
        ArgumentNullException.ThrowIfNull(facet);
        return Node(facet, condition).ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Node(PolicyFacet facet, PolicyCondition condition)
    {
        if (condition is PolicyJunction junction)
        {
            return new XElement("Operator", new XElement("TypeClass", "Bool"), new XElement("OpType", junction.Operator), new XElement("Count", 2),
                Node(facet, junction.Left), Node(facet, junction.Right));
        }

        var comparison = (PolicyComparison)condition;
        var type = Property(facet, comparison.Property)?.Type ?? "String";
        XElement value = type == "Bool"
            ? new XElement("Function", new XElement("TypeClass", "Bool"), new XElement("FunctionType", Flag(comparison.Value) ? "True" : "False"),
                new XElement("ReturnType", "Bool"), new XElement("Count", 0))
            : new XElement("Constant", new XElement("TypeClass", type), new XElement("ObjType", type == "Numeric" ? "System.Double" : "System.String"),
                new XElement("Value", comparison.Value));
        return new XElement("Operator", new XElement("TypeClass", "Bool"), new XElement("OpType", comparison.Operator), new XElement("Count", 2),
            new XElement("Attribute", new XElement("TypeClass", type), new XElement("Name", comparison.Property)), value);
    }

    private static bool Flag(string value) => value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a condition's expression XML: comparisons of an attribute with a constant or a True/False function, AND/OR
    /// of them, and groups (parentheses). Null when it holds anything else.
    /// </summary>
    public static PolicyCondition? Parse(string expression)
    {
        try
        {
            return Read(XElement.Parse(expression));
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static PolicyCondition? Read(XElement node)
    {
        var children = node.Elements().Where(e => e.Name.LocalName is "Operator" or "Group" or "Attribute" or "Constant" or "Function").ToList();
        if (node.Name.LocalName == "Group")
        {
            return children.Count == 1 ? Read(children[0]) : null;
        }

        var op = (string?)node.Element("OpType");
        if (node.Name.LocalName != "Operator" || op is null || children.Count != 2)
        {
            return null;
        }

        if (op is "AND" or "OR")
        {
            return Read(children[0]) is { } left && Read(children[1]) is { } right ? new PolicyJunction(op, left, right) : null;
        }

        var attribute = children.FirstOrDefault(c => c.Name.LocalName == "Attribute");
        var value = children.FirstOrDefault(c => c.Name.LocalName != "Attribute");
        var text = value?.Name.LocalName switch
        {
            "Constant" => (string?)value.Element("Value"),
            "Function" when (string?)value.Element("FunctionType") is "True" or "False" => (string?)value.Element("FunctionType"),
            _ => null,
        };
        return attribute is not null && text is not null && Operators.ContainsKey(op) ? new PolicyComparison((string)attribute.Element("Name")!, op, text) : null;
    }

    // ---- Evaluation ------------------------------------------------------------------------------------------------

    /// <summary>A value as a T-SQL literal of the property's type.</summary>
    private static string Literal(FacetProperty property, string value) => property.Type switch
    {
        "Bool" => Flag(value) ? "1" : "0",
        "Numeric" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n.ToString(CultureInfo.InvariantCulture) : "NULL",
        _ => TSql.Literal(value),
    };

    /// <summary>The condition as a T-SQL predicate over the facet's targets; null when it names a property DUDE does not know.</summary>
    public static string? Predicate(PolicyFacet facet, PolicyCondition condition)
    {
        ArgumentNullException.ThrowIfNull(facet);
        if (condition is PolicyJunction junction)
        {
            return Predicate(facet, junction.Left) is { } left && Predicate(facet, junction.Right) is { } right ? $"({left} {junction.Operator} {right})" : null;
        }

        var comparison = (PolicyComparison)condition; // a condition is a comparison or a junction of two
        return Property(facet, comparison.Property) is { } property ? $"({property.Sql} {Operators[comparison.Operator]} {Literal(property, comparison.Value)})" : null;
    }

    /// <summary>The properties a condition reads, in order, once each.</summary>
    public static IReadOnlyList<string> Attributes(PolicyCondition condition) => condition is PolicyJunction junction
        ? [.. Attributes(junction.Left).Concat(Attributes(junction.Right)).Distinct(StringComparer.OrdinalIgnoreCase)]
        : [((PolicyComparison)condition).Property];

    /// <summary>
    /// The query that evaluates a condition against the facet's targets (all, or the one named): each target with the
    /// values the condition reads and PASS or FAIL. Null when DUDE cannot evaluate the condition.
    /// </summary>
    public static string? Evaluation(PolicyFacet facet, PolicyCondition condition, string? target = null)
    {
        ArgumentNullException.ThrowIfNull(facet);
        if (Predicate(facet, condition) is not { } predicate)
        {
            return null;
        }

        var values = string.Join(", '; ', ", Attributes(condition).Select(a => $"'{a} = ', CAST({Property(facet, a)!.Sql} AS nvarchar(256))"));
        var only = target is null ? string.Empty : $" AND {facet.Target} = {TSql.Literal(target)}";
        return $"SELECT {facet.Target} AS target, CONCAT({values}, '') AS value, CASE WHEN {predicate} THEN 'PASS' ELSE 'FAIL' END AS result " +
            $"FROM {facet.From} WHERE {Scope(facet)}{only}";
    }

    /// <summary>
    /// An evaluation that the server records in the policy history: the run started, a detail per target (named as a
    /// path and, for the health state, as Server/Level[@Name='target']), the run ended (passed when every target did),
    /// and the results returned. Ending the run updates the server's health state of enabled policies.
    /// </summary>
    public static string LoggedEvaluation(string evaluation, int policyId, bool fullRun, string level = "Database") => string.Create(CultureInfo.InvariantCulture, $"""
        SET NOCOUNT ON;
        DECLARE @history bigint, @target sysname, @value nvarchar(max), @result varchar(4), @all bit = 1;
        DROP TABLE IF EXISTS #evaluation; -- the tab's session keeps it from the last evaluation
        CREATE TABLE #evaluation (target sysname NOT NULL, value nvarchar(max) NULL, result varchar(4) NOT NULL);
        INSERT #evaluation {evaluation};
        EXEC msdb.dbo.sp_syspolicy_log_policy_execution_start @policy_id = {policyId}, @is_full_run = {(fullRun ? 1 : 0)}, @history_id = @history OUTPUT;
        DECLARE targets CURSOR LOCAL FAST_FORWARD FOR SELECT target, value, result FROM #evaluation;
        OPEN targets;
        FETCH NEXT FROM targets INTO @target, @value, @result;
        WHILE @@FETCH_STATUS = 0
        BEGIN
          IF @result = 'FAIL' SET @all = 0;
          DECLARE @expression nvarchar(max) = N'SQLSERVER:\' + @target, @passed bit = IIF(@result = 'PASS', 1, 0),
            @urn nvarchar(max) = N'Server/{level}[@Name=''' + REPLACE(@target, N'''', N'''''') + N''']';
          EXEC msdb.dbo.sp_syspolicy_log_policy_execution_detail @history_id = @history, @target_query_expression = @expression,
            @target_query_expression_with_id = @urn, @result = @passed, @result_detail = @value, @exception_message = N'', @exception = N'';
          FETCH NEXT FROM targets INTO @target, @value, @result;
        END;
        CLOSE targets;
        EXEC msdb.dbo.sp_syspolicy_log_policy_execution_end @history_id = @history, @result = @all, @exception_message = N'', @exception = N'';
        SELECT target, value, result FROM #evaluation ORDER BY target;
        DROP TABLE #evaluation;
        """);

    /// <summary>
    /// The statements that make a target satisfy a condition: one per comparison with EQ whose property can be set; other
    /// conditions have no single fix.
    /// </summary>
    public static IReadOnlyList<string> Fixes(PolicyFacet facet, PolicyCondition condition, string target)
    {
        ArgumentNullException.ThrowIfNull(facet);
        return condition switch
        {
            PolicyJunction { Operator: "AND" } junction => [.. Fixes(facet, junction.Left, target), .. Fixes(facet, junction.Right, target)],
            PolicyComparison { Operator: "EQ" } comparison when Property(facet, comparison.Property) is { Fix: { } fix } property =>
                [string.Format(CultureInfo.InvariantCulture, fix, TSql.Name(target), SetValue(property, comparison.Value))],
            _ => [],
        };
    }

    /// <summary>A value as an ALTER statement writes it: ON/OFF, a number, a keyword or an identifier.</summary>
    private static string SetValue(FacetProperty property, string value) => property switch
    {
        { Type: "Bool" } => Flag(value) ? "ON" : "OFF",
        { Name: "Owner" or "DefaultDatabase" } => TSql.Name(value),
        _ => value.ToUpperInvariant(),
    };

    // ---- Catalog statements ----------------------------------------------------------------------------------------

    /// <summary>Creates a condition on a facet.</summary>
    public static string AddCondition(string name, PolicyFacet facet, PolicyCondition condition, string description) => $"""
        DECLARE @condition_id int;
        EXEC msdb.dbo.sp_syspolicy_add_condition @name = {TSql.Literal(name)}, @description = {TSql.Literal(description)}, @facet = {TSql.Literal(facet.Name)},
          @expression = {TSql.Literal(Expression(facet, condition))}, @is_name_condition = 0, @obj_name = N'', @condition_id = @condition_id OUTPUT;
        """;

    /// <summary>Creates a policy on demand that checks a condition against every target of its facet.</summary>
    public static string AddPolicy(string name, string condition, PolicyFacet facet, string category, string description)
    {
        ArgumentNullException.ThrowIfNull(facet);
        var set = TSql.Literal(name + "_ObjectSet");
        return $"""
            DECLARE @object_set_id int, @target_set_id int, @level_id int, @policy_id int;
            EXEC msdb.dbo.sp_syspolicy_add_object_set @object_set_name = {set}, @facet = {TSql.Literal(facet.Name)}, @object_set_id = @object_set_id OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set @object_set_name = {set}, @type_skeleton = {TSql.Literal(facet.Skeleton)}, @type = {TSql.Literal(facet.Type)}, @enabled = 1, @target_set_id = @target_set_id OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_target_set_level @target_set_id = @target_set_id, @type_skeleton = {TSql.Literal(facet.Skeleton)}, @level_name = {TSql.Literal(facet.Level)}, @condition_name = N'', @target_set_level_id = @level_id OUTPUT;
            EXEC msdb.dbo.sp_syspolicy_add_policy @name = {TSql.Literal(name)}, @condition_name = {TSql.Literal(condition)}, @policy_category = {TSql.Literal(category)},
              @description = {TSql.Literal(description)}, @help_text = N'', @help_link = N'', @schedule_uid = '00000000-0000-0000-0000-000000000000', @execution_mode = 0, @is_enabled = 0,
              @root_condition_name = N'', @object_set = {set}, @policy_id = @policy_id OUTPUT;
            """;
    }

    /// <summary>Drops a policy and its object set.</summary>
    public static IReadOnlyList<string> DropPolicy(string name, string? objectSet) =>
    [
        $"EXEC msdb.dbo.sp_syspolicy_delete_policy @name = {TSql.Literal(name)};",
        .. objectSet is { Length: > 0 } set ? [$"EXEC msdb.dbo.sp_syspolicy_delete_object_set @object_set_name = {TSql.Literal(set)};"] : Array.Empty<string>(),
    ];

    public static string DropCondition(string name) => $"EXEC msdb.dbo.sp_syspolicy_delete_condition @name = {TSql.Literal(name)};";

    /// <summary>Changes a condition's expression (on the same facet) and description.</summary>
    public static string UpdateCondition(string name, PolicyFacet facet, PolicyCondition condition, string description) =>
        $"EXEC msdb.dbo.sp_syspolicy_update_condition @name = {TSql.Literal(name)}, @expression = {TSql.Literal(Expression(facet, condition))}, @description = {TSql.Literal(description)};";

    /// <summary>A policy evaluated when asked (it cannot be enabled), as the server numbers the mode.</summary>
    public const int OnDemand = 0;

    /// <summary>A policy evaluated on an Agent schedule; enabled, its failures make the server's health state.</summary>
    public const int OnSchedule = 4;

    /// <summary>The schedule choice that makes a schedule for the policy itself (daily at midnight).</summary>
    public const string NewSchedule = "NEW DAILY";

    /// <summary>
    /// Changes a policy: its condition, category and description, and how it is evaluated: on demand (never enabled)
    /// or on an Agent schedule (an existing one by name, or <see cref="NewSchedule"/>), enabled or not. On demand, it
    /// is disabled and leaves its schedule (the server drops the policy's job).
    /// </summary>
    public static IReadOnlyList<string> UpdatePolicy(string name, string condition, string category, string description, int mode, string? schedule, bool enabled)
    {
        var policy = TSql.Literal(name);
        var common = $"@condition_name = {TSql.Literal(condition)}, @policy_category = {TSql.Literal(category)}, @description = {TSql.Literal(description)}";
        if (mode != OnSchedule || string.IsNullOrEmpty(schedule))
        {
            return [$"EXEC msdb.dbo.sp_syspolicy_update_policy @name = {policy}, {common}, @execution_mode = {OnDemand}, @schedule_uid = '00000000-0000-0000-0000-000000000000', @is_enabled = 0;"];
        }

        var uid = schedule == NewSchedule
            ? $"DECLARE @schedule uniqueidentifier;\nEXEC msdb.dbo.sp_add_schedule @schedule_name = {TSql.Literal(name + "_Schedule")}, @freq_type = 4, @freq_interval = 1, @active_start_time = 0, @schedule_uid = @schedule OUTPUT;"
            : $"DECLARE @schedule uniqueidentifier = (SELECT TOP (1) schedule_uid FROM msdb.dbo.sysschedules WHERE name = {TSql.Literal(schedule)});";
        return [$"{uid}\nEXEC msdb.dbo.sp_syspolicy_update_policy @name = {policy}, {common}, @execution_mode = {OnSchedule}, @schedule_uid = @schedule, @is_enabled = {(enabled ? 1 : 0)};"];
    }

    /// <summary>
    /// The server's health state: each failing target of an enabled policy at its last evaluation (policy, target as
    /// Server/Level[@Name='…'] or, from the server's own policy job, Server/Level[@ID=n]; target path).
    /// </summary>
    public const string HealthQuery = """
        SELECT p.name AS policy, ISNULL(h.target_query_expression_with_id, N'') AS target, ISNULL(h.target_query_expression, N'') AS path
        FROM msdb.dbo.syspolicy_system_health_state h JOIN msdb.dbo.syspolicy_policies p ON p.policy_id = h.policy_id
        ORDER BY p.name, h.target_query_expression
        """;

    /// <summary>
    /// The object a health-state target names, from its Server/Level[@Name='name'] expression (the server's own
    /// expressions name the server too: Server[@Name='x']/Database[@Name='y']); null when it names the server only.
    /// </summary>
    public static (string Level, string Name)? HealthTarget(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var match = System.Text.RegularExpressions.Regex.Match(expression, @"/(\w+)\[@Name='((?:[^']|'')*)'\]$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value.Replace("''", "'", StringComparison.Ordinal)) : null;
    }

    /// <summary>
    /// The object a health-state row names. The server's own scheduled evaluation (its policy job) identifies the
    /// target by id (Server/Database[@ID=10]) and names it only in the row's path, a SQL Server PowerShell path whose
    /// last part is the name, escaped as %XX (SQLSERVER:\SQL\box\DEFAULT\Databases\shop); null when the row names the
    /// server only.
    /// </summary>
    public static (string Level, string Name)? HealthTarget(string expression, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (HealthTarget(expression) is { } named)
        {
            return named;
        }

        var match = System.Text.RegularExpressions.Regex.Match(expression, @"/(\w+)\[@ID=\d+\]$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
        var name = Uri.UnescapeDataString(path[(path.LastIndexOf('\\') + 1)..]);
        return match.Success && name.Length > 0 ? (match.Groups[1].Value, name) : null;
    }
}
