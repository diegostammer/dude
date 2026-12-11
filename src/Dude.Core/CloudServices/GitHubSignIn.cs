using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Dude.Core.CloudServices;

/// <summary>
/// GitHub sign-in with OAuth's device flow: GitHub shows a code, the user types it at github.com/login/device, and
/// DUDE polls until GitHub hands out the token. Works with github.com and GitHub Enterprise Server.
/// </summary>
public sealed class GitHubSignIn(HttpMessageHandler handler)
{
    public const string PublicHost = "github.com";

    /// <summary>Waits between polls (tests wait no time).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>The scopes asked for: the user's profile and gists.</summary>
    public const string Scopes = "read:user gist";

    public static string WebUrl(string host) => $"https://{host}/";

    public static string ApiUrl(string host) => host == PublicHost ? "https://api.github.com/" : $"https://{host}/api/v3/";

    /// <summary>Signs in and returns the token and the user's login; <paramref name="showCode"/> shows the code and page.</summary>
    public async Task<(string Token, string Login)> SignInAsync(string host, string clientId, Func<string, CancellationToken, Task> showCode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(showCode);
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new CloudServiceException("No GitHub OAuth application is set for DUDE to sign in as: register one (device flow on) and enter its client id (Accounts).");
        }

        var start = await PostAsync(WebUrl(host) + "login/device/code", new Dictionary<string, string> { ["client_id"] = clientId, ["scope"] = Scopes }, cancellationToken).ConfigureAwait(false);
        var device = (string?)start["device_code"] ?? throw new CloudServiceException($"GitHub refused the sign-in: {CloudRest.ErrorText(start)}");
        await showCode($"Open {(string?)start["verification_uri"]} and enter the code {(string?)start["user_code"]}.", cancellationToken).ConfigureAwait(false);
        var interval = TimeSpan.FromSeconds((int?)start["interval"] ?? 5);
        var deadline = (int?)start["expires_in"] ?? 900;
        for (var waited = 0d; waited <= deadline; waited += interval.TotalSeconds)
        {
            await Delay(interval, cancellationToken).ConfigureAwait(false);
            var answer = await PostAsync(WebUrl(host) + "login/oauth/access_token", new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["device_code"] = device,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            }, cancellationToken).ConfigureAwait(false);
            if ((string?)answer["access_token"] is { Length: > 0 } token)
            {
                return (token, await LoginAsync(host, token, cancellationToken).ConfigureAwait(false));
            }

            switch ((string?)answer["error"])
            {
                case "authorization_pending":
                    break;
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    break;
                default:
                    throw new CloudServiceException($"GitHub refused the sign-in: {(string?)answer["error_description"] ?? (string?)answer["error"]}");
            }
        }

        throw new CloudServiceException("The GitHub code expired before it was entered.");
    }

    /// <summary>The login of the token's user (fails when the token was revoked).</summary>
    public async Task<string> LoginAsync(string host, string token, CancellationToken cancellationToken = default)
    {
        var rest = new CloudRest(handler, ApiUrl(host), "GitHub", _ => Task.FromResult(token));
        return (string?)(await rest.GetAsync("user", cancellationToken).ConfigureAwait(false))["login"] ?? throw new CloudServiceException("GitHub did not name the signed-in user.");
    }

    private async Task<JsonNode> PostAsync(string url, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JsonNode.Parse(text) ?? new JsonObject();
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
        {
            throw new CloudServiceException($"GitHub cannot be reached: {e.Message}", null, e);
        }
    }
}
