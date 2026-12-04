using System.Text.Json;
using System.Text.Json.Nodes;
using Dude.Core.Connections;

namespace Dude.Core.Cli;

/// <summary>
/// <c>dude datasources list</c> prints the data sources as JSON; <c>dude datasources apply</c> reads a JSON array of
/// actions from standard input — <c>{"action":"create","dataSource":{…}}</c>, <c>{"action":"modify","name":"…","set":{…}}</c>
/// and <c>{"action":"delete","name":"…"}</c> (or <c>"id"</c> instead of <c>"name"</c>) — and prints what happened to each.
/// Secrets are never read or printed.
/// </summary>
public static class DataSourceCommands
{
    public const string List = "list";
    public const string Apply = "apply";

    /// <summary>Runs a data source command; returns the process exit code (0 = everything succeeded).</summary>
    public static int Run(string verb, DataSourceStore store, TextReader input, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (verb == List)
        {
            output.WriteLine(JsonSerializer.Serialize(store.All, DataSourceStore.Json));
            return 0;
        }

        JsonArray actions;
        try
        {
            actions = JsonNode.Parse(input.ReadToEnd()) as JsonArray ?? throw new JsonException("Expected a JSON array of actions.");
        }
        catch (JsonException e)
        {
            output.WriteLine(Result(new JsonObject(), false, e.Message).ToJsonString());
            return 2;
        }

        var results = new JsonArray();
        foreach (var action in actions)
        {
            results.Add(ApplyOne(store, action as JsonObject ?? new JsonObject()));
        }

        output.WriteLine(results.ToJsonString(DataSourceStore.Json));
        return results.All(r => r!["ok"]!.GetValue<bool>()) ? 0 : 1;
    }

    private static JsonObject ApplyOne(DataSourceStore store, JsonObject action)
    {
        try
        {
            switch ((string?)action["action"])
            {
                case "create":
                    var created = (action["dataSource"] ?? throw new ArgumentException("A create needs a \"dataSource\".")).Deserialize<DataSource>(DataSourceStore.Json)!;
                    if (action["dataSource"]!["id"] is null)
                    {
                        created = created with { Id = Guid.NewGuid() };
                    }

                    return Result(action, true, null, store.Save(created));
                case "modify":
                    var current = Target(store, action);
                    var merged = JsonSerializer.SerializeToNode(current, DataSourceStore.Json)!.AsObject();
                    foreach (var (key, value) in action["set"] as JsonObject ?? throw new ArgumentException("A modify needs a \"set\" object."))
                    {
                        merged[key] = value?.DeepClone();
                    }

                    merged["id"] = current.Id;
                    return Result(action, true, null, store.Save(merged.Deserialize<DataSource>(DataSourceStore.Json)!));
                case "delete":
                    var doomed = Target(store, action);
                    store.Remove(doomed.Id);
                    return Result(action, true, null, doomed);
                default:
                    throw new ArgumentException($"Unknown action \"{action["action"]}\": use create, modify or delete.");
            }
        }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException or FormatException)
        {
            return Result(action, false, e.Message);
        }
    }

    /// <summary>The data source an action names by "id" or "name".</summary>
    private static DataSource Target(DataSourceStore store, JsonObject action)
    {
        var found = Guid.TryParse((string?)action["id"], out var id) ? store.Find(id) : store.FindByName((string?)action["name"] ?? string.Empty);
        return found ?? throw new ArgumentException($"No data source named {action["name"] ?? action["id"]}.");
    }

    private static JsonObject Result(JsonObject action, bool ok, string? error, DataSource? source = null)
    {
        var result = new JsonObject { ["action"] = action["action"]?.DeepClone(), ["ok"] = ok };
        if (source is not null)
        {
            result["id"] = source.Id;
            result["name"] = source.Name;
        }

        if (error is not null)
        {
            result["error"] = error;
        }

        return result;
    }
}
