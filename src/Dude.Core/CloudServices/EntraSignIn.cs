using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Core.Secrets;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensibility;

namespace Dude.Core.CloudServices;

/// <summary>An Entra ID access token and the account it belongs to.</summary>
public sealed record EntraToken(string AccessToken, DateTimeOffset ExpiresOn, string HomeAccountId, string UserName, string TenantId);

/// <summary>Microsoft Entra ID sign-in: a new account (browser or device code), then tokens for it without asking again.</summary>
public interface IEntraSignIn
{
    /// <summary>Signs a new account in; <paramref name="showCode"/> shows the device code instructions.</summary>
    Task<EntraToken> SignInAsync(AzureCloud cloud, SignInMethod method, string scope, Func<string, CancellationToken, Task> showCode, CancellationToken cancellationToken);

    /// <summary>A token for an account signed in before, in <paramref name="tenant"/>, from the cache or its refresh token.</summary>
    Task<EntraToken> TokenAsync(AzureCloud cloud, string homeAccountId, string tenant, string scope, CancellationToken cancellationToken);

    /// <summary>Forgets an account's tokens.</summary>
    Task SignOutAsync(AzureCloud cloud, string homeAccountId, CancellationToken cancellationToken);
}

/// <summary>
/// Entra ID sign-in through MSAL (Microsoft.Identity.Client): a public client of the cloud's authority, with the
/// token cache of each cloud kept in DUDE's secret store (never on disk in clear, never logged). The browser sign-in
/// opens the system browser and waits on a local address for the answer.
/// </summary>
public sealed class MsalSignIn(Func<ISecretStore> secrets, HttpMessageHandler handler, Func<string, bool> launch) : IEntraSignIn
{
    /// <summary>How long the browser sign-in waits for the user.</summary>
    public TimeSpan BrowserTimeout { get; init; } = TimeSpan.FromMinutes(5);

    public static string CacheKey(AzureCloud cloud)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        return $"entra-token-cache:{cloud.Name}";
    }

    public async Task<EntraToken> SignInAsync(AzureCloud cloud, SignInMethod method, string scope, Func<string, CancellationToken, Task> showCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(showCode);
        return await GuardAsync(async () =>
        {
            if (method == SignInMethod.DeviceCode)
            {
                var app = App(cloud, null);
                return Token(await app.AcquireTokenWithDeviceCode([scope], code => showCode(code.Message, cancellationToken)).ExecuteAsync(cancellationToken).ConfigureAwait(false));
            }

            var port = FreePort();
            var redirect = new Uri($"http://localhost:{port}/");
            var browser = App(cloud, redirect);
            return Token(await browser.AcquireTokenInteractive([scope]).WithPrompt(Prompt.SelectAccount)
                .WithCustomWebUi(new LoopbackBrowser(launch, BrowserTimeout)).ExecuteAsync(cancellationToken).ConfigureAwait(false));
        }).ConfigureAwait(false);
    }

    public async Task<EntraToken> TokenAsync(AzureCloud cloud, string homeAccountId, string tenant, string scope, CancellationToken cancellationToken) =>
        await GuardAsync(async () =>
        {
            var app = App(cloud, null);
            var account = await app.GetAccountAsync(homeAccountId).ConfigureAwait(false)
                ?? throw new CloudServiceException("The account is not signed in any more: sign in again (Accounts).");
            try
            {
                return Token(await app.AcquireTokenSilent([scope], account).WithTenantId(tenant).ExecuteAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (MsalUiRequiredException e)
            {
                throw new CloudServiceException($"{account.Username} must sign in again (Accounts → Refresh): {e.Message}", null, e);
            }
        }).ConfigureAwait(false);

    public async Task SignOutAsync(AzureCloud cloud, string homeAccountId, CancellationToken cancellationToken)
    {
        var app = App(cloud, null);
        if (await app.GetAccountAsync(homeAccountId).ConfigureAwait(false) is { } account)
        {
            await app.RemoveAsync(account).ConfigureAwait(false);
        }
    }

    private static async Task<EntraToken> GuardAsync(Func<Task<EntraToken>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (MsalException e) when (e.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new OperationCanceledException(e.Message, e); // the user cancelled: not a failure to report
        }
        catch (MsalException e)
        {
            throw new CloudServiceException($"Microsoft Entra sign-in failed: {e.Message}", null, e);
        }
    }

    private static EntraToken Token(AuthenticationResult result) =>
        new(result.AccessToken, result.ExpiresOn, result.Account.HomeAccountId.Identifier, result.Account.Username, result.TenantId);

    private IPublicClientApplication App(AzureCloud cloud, Uri? redirect)
    {
        if (cloud.ClientId.Length == 0)
        {
            throw new CloudServiceException("No Entra ID application is set for DUDE to sign in as: register one and enter its client id (Accounts → Clouds).");
        }

        var builder = PublicClientApplicationBuilder.Create(cloud.ClientId)
            .WithAuthority(AzureCloud.Slash(cloud.Authority) + "organizations")
            .WithInstanceDiscovery(false)
            .WithHttpClientFactory(new HttpFactory(handler))
            .WithRedirectUri(redirect?.ToString() ?? "http://localhost");
        var app = builder.Build();
        var key = CacheKey(cloud);
        app.UserTokenCache.SetBeforeAccess(args =>
        {
            if (secrets().Get(key) is { Length: > 0 } saved)
            {
                args.TokenCache.DeserializeMsalV3(Convert.FromBase64String(saved));
            }
        });
        app.UserTokenCache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged)
            {
                secrets().Set(key, Convert.ToBase64String(args.TokenCache.SerializeMsalV3()));
            }
        });
        return app;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class HttpFactory(HttpMessageHandler handler) : IMsalHttpClientFactory
    {
        public HttpClient GetHttpClient() => new(handler, disposeHandler: false);
    }

    /// <summary>
    /// The browser half of the sign-in: opens the authorisation page in the system browser and waits for Entra ID to
    /// send the browser back to the local address with the authorisation code.
    /// </summary>
    internal sealed class LoopbackBrowser(Func<string, bool> launch, TimeSpan timeout) : ICustomWebUi
    {
        public async Task<Uri> AcquireAuthorizationCodeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken cancellationToken)
        {
            using var listener = new HttpListener();
            listener.Prefixes.Add(redirectUri.GetLeftPart(UriPartial.Authority) + "/");
            listener.Start();
            if (!launch(authorizationUri.ToString()))
            {
                throw new CloudServiceException("The browser could not be opened for the sign-in.");
            }

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            waiting.CancelAfter(timeout);
            using var stop = waiting.Token.Register(listener.Stop);
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                cancellationToken.ThrowIfCancellationRequested(); // the user cancelled, rather than the time running out
                throw new CloudServiceException("The sign-in in the browser did not finish in time.", null, e);
            }

            var answer = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body><p>DUDE: the sign-in is complete. You can close this page.</p></body></html>");
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.OutputStream.WriteAsync(answer, cancellationToken).ConfigureAwait(false);
            context.Response.Close();
            return context.Request.Url!;
        }
    }
}
