using Xunit.v3;

namespace Dude.Testing;

/// <summary>
/// Links a test to one or more entries of <c>docs/features/catalog.yaml</c>. The catalog gate
/// (<c>scripts/catalog-report.sh</c>) requires every feature of a finished milestone to have a passing test.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class FeatureAttribute(params string[] ids) : Attribute, ITraitAttribute
{
    public IReadOnlyList<string> Ids { get; } = ids;

    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [.. Ids.Select(id => new KeyValuePair<string, string>("Feature", id))];
}
