using System.Text.Json.Serialization;
using Dude.Sql.Analysis;

namespace Dude.Core.Execution;

/// <summary>What happens to a statement under an execution permission.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PermissionAction>))]
public enum PermissionAction
{
    Allow,
    Confirm,
    Deny,
}

/// <summary>The kinds of statement a permission rule tells apart.</summary>
public enum PermissionKind
{
    Query,
    DataChange,
    Structure,
    Other,
}

/// <summary>
/// One permission mode: for the data sources of a connection type (Development, Production, …), what queries, data
/// changes, structure changes and other statements may do — run, ask first, or be refused.
/// </summary>
public sealed class PermissionRule
{
    public string ConnectionType { get; set; } = string.Empty;

    public PermissionAction Query { get; set; }

    public PermissionAction DataChange { get; set; }

    public PermissionAction Structure { get; set; }

    public PermissionAction Other { get; set; }

    public PermissionAction this[PermissionKind kind] => kind switch
    {
        PermissionKind.Query => Query,
        PermissionKind.DataChange => DataChange,
        PermissionKind.Structure => Structure,
        _ => Other,
    };
}

/// <summary>The permission modes (settings, which an administrator can fix in policy.json).</summary>
public sealed class PermissionSettings
{
    public List<PermissionRule> Rules { get; set; } = [];

    /// <summary>Ask before saving, compiling or running code objects (functions, procedures, triggers).</summary>
    public bool ConfirmCodeObjects { get; set; }
}

/// <summary>Applies the permission modes to statements.</summary>
public static class ExecutionPermissions
{
    /// <summary>Which rule kind a statement falls under (transaction control counts as "other").</summary>
    public static PermissionKind KindOf(StatementInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.Kind switch
        {
            StatementKind.Query or StatementKind.Empty => PermissionKind.Query,
            StatementKind.DataChange => PermissionKind.DataChange,
            StatementKind.Structure => PermissionKind.Structure,
            _ => PermissionKind.Other,
        };
    }

    /// <summary>The statement's verb in capitals, for messages ("STATEMENT" when it has none).</summary>
    internal static string VerbOf(StatementInfo info) => (info.Verb ?? "statement").ToUpperInvariant();

    /// <summary>The check for a connection type, or null when no rule names it (everything runs).</summary>
    public static Func<StatementInfo, PermissionAction>? For(PermissionSettings settings, string connectionType)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rule = settings.Rules.FirstOrDefault(r => string.Equals(r.ConnectionType, connectionType, StringComparison.OrdinalIgnoreCase));
        return rule is null ? null : info => rule[KindOf(info)];
    }
}
