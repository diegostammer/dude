using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>Checks the administrator's restrictions (policy.json) where a feature starts, and tells the user when one applies.</summary>
public static class PolicyGuard
{
    /// <summary>True when <paramref name="restriction"/> is allowed; otherwise posts a warning and returns false.</summary>
    public static bool Allows(this AppServices services, Restriction restriction)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Settings.Policy.Allows(restriction))
        {
            return true;
        }

        services.Notifications.Post(Loc.Instance["Policy.Title"], Blocked(restriction), NotificationSeverity.Warning, "policy");
        return false;
    }

    /// <summary>
    /// Why <paramref name="restriction"/> is refused on <paramref name="source"/> (the administrator's policy, or the
    /// data source's own restrictions), or null when it is allowed.
    /// </summary>
    public static string? Refusal(this AppServices services, Restriction restriction, DataSource source)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Settings.Policy.Allows(restriction))
        {
            return Blocked(restriction);
        }

        return AdminPolicy.ForbiddenBy(source, restriction)
            ? Loc.Instance.Format("Policy.SourceBlocked", source.Name, Loc.Instance["Policy.Restriction." + restriction])
            : null;
    }

    /// <summary>
    /// Code objects (functions, procedures, triggers) are saved, compiled or run only after a confirmation when the
    /// permissions ask for one (Settings → Permissions); true when the action may go ahead.
    /// </summary>
    public static async Task<bool> ConfirmCodeObjectAsync(this AppServices services, string action, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        return !services.Settings.Current.Permissions.ConfirmCodeObjects
            || (services.ConfirmAction is { } ask && await ask(Loc.Instance["Permissions.CodeObjectTitle"], Loc.Instance.Format("Permissions.CodeObject", action, name)).ConfigureAwait(true));
    }

    /// <summary>"Your administrator does not allow …" for <paramref name="restriction"/>.</summary>
    public static string Blocked(Restriction restriction) => Loc.Instance.Format("Policy.Blocked", Loc.Instance["Policy.Restriction." + restriction]);
}
