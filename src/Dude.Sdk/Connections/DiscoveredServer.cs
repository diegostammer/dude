namespace Dude.Sdk.Connections;

/// <summary>A server found on the network: where to connect, what to call it, and what it said about itself.</summary>
/// <param name="Host">The address it answered from.</param>
/// <param name="Port">The TCP port it listens on, when it said.</param>
/// <param name="Name">Its name (for SQL Server, server\instance).</param>
/// <param name="Detail">What else it said, such as its version.</param>
public sealed record DiscoveredServer(string Host, int? Port, string Name, string Detail)
{
    /// <summary>Driver properties a data source for it needs (such as the instance name when there is no port).</summary>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
}
