using Dude.App.Localization;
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

    /// <summary>"Your administrator does not allow …" for <paramref name="restriction"/>.</summary>
    public static string Blocked(Restriction restriction) => Loc.Instance.Format("Policy.Blocked", Loc.Instance["Policy.Restriction." + restriction]);
}
