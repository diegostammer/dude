using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Dude.Core.Connections.Cloud;

/// <summary>AWS credentials: an access key, its secret, and the session token of temporary credentials.</summary>
public sealed record AwsCredentials(string AccessKeyId, string SecretAccessKey, string? SessionToken = null);

/// <summary>AWS Signature Version 4: signed requests and presigned URLs (the RDS IAM token is one).</summary>
public static class AwsSigner
{
    /// <summary>The SHA-256 of an empty body, as hex.</summary>
    public static readonly string EmptyPayload = Hex(SHA256.HashData([]));

    /// <summary>An RDS / Aurora IAM authentication token for <paramref name="user"/> at <paramref name="host"/>:<paramref name="port"/>, valid 15 minutes.</summary>
    public static string RdsToken(AwsCredentials credentials, string region, string host, int port, string user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var url = Presign(credentials, region, "rds-db", "GET", $"{host}:{port.ToString(CultureInfo.InvariantCulture)}", "/",
            new Dictionary<string, string> { ["Action"] = "connect", ["DBUser"] = user }, 900, now, EmptyPayload);
        return url["https://".Length..];
    }

    /// <summary>A presigned URL: the signature and credential travel in the query string.</summary>
    public static string Presign(AwsCredentials credentials, string region, string service, string method, string host, string path,
        IReadOnlyDictionary<string, string> query, int expiresSeconds, DateTimeOffset now, string payloadHash)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(query);
        var (date, stamp) = Stamps(now);
        var scope = $"{date}/{region}/{service}/aws4_request";
        var parameters = new Dictionary<string, string>(query, StringComparer.Ordinal)
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = $"{credentials.AccessKeyId}/{scope}",
            ["X-Amz-Date"] = stamp,
            ["X-Amz-Expires"] = expiresSeconds.ToString(CultureInfo.InvariantCulture),
            ["X-Amz-SignedHeaders"] = "host",
        };
        if (credentials.SessionToken is { } token)
        {
            parameters["X-Amz-Security-Token"] = token;
        }

        var canonicalQuery = CanonicalQuery(parameters);
        var request = $"{method}\n{path}\n{canonicalQuery}\nhost:{host}\n\nhost\n{payloadHash}";
        var signature = Signature(credentials, date, region, service, StringToSign(stamp, scope, request));
        return $"https://{host}{path}?{canonicalQuery}&X-Amz-Signature={signature}";
    }

    /// <summary>
    /// Signs a request in its headers: returns the headers to send (x-amz-date, x-amz-security-token and
    /// Authorization). <paramref name="headers"/> are the other headers to sign (host among them), lower-case names.
    /// </summary>
    public static Dictionary<string, string> SignHeaders(AwsCredentials credentials, string region, string service, string method, string path,
        IReadOnlyDictionary<string, string> query, IReadOnlyDictionary<string, string> headers, string payloadHash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(headers);
        var (date, stamp) = Stamps(now);
        var scope = $"{date}/{region}/{service}/aws4_request";
        var signed = new SortedDictionary<string, string>(headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.Trim()), StringComparer.Ordinal)
        {
            ["x-amz-date"] = stamp,
        };
        if (credentials.SessionToken is { } token)
        {
            signed["x-amz-security-token"] = token;
        }

        var names = string.Join(';', signed.Keys);
        var request = $"{method}\n{path}\n{CanonicalQuery(query)}\n{string.Concat(signed.Select(h => $"{h.Key}:{h.Value}\n"))}\n{names}\n{payloadHash}";
        var signature = Signature(credentials, date, region, service, StringToSign(stamp, scope, request));
        var result = signed.Where(h => h.Key.StartsWith("x-amz-", StringComparison.Ordinal)).ToDictionary(h => h.Key, h => h.Value);
        result["Authorization"] = $"AWS4-HMAC-SHA256 Credential={credentials.AccessKeyId}/{scope}, SignedHeaders={names}, Signature={signature}";
        return result;
    }

    /// <summary>The hex SHA-256 of a body.</summary>
    public static string Hash(string body) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    /// <summary>URI-encodes per RFC 3986 (only letters, digits and "-_.~" stay as they are).</summary>
    public static string Encode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')
            {
                text.Append(c);
            }
            else
            {
                text.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return text.ToString();
    }

    private static string CanonicalQuery(IReadOnlyDictionary<string, string> query) =>
        string.Join('&', query.Select(p => (Key: Encode(p.Key), Value: Encode(p.Value))).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

    private static (string Date, string Stamp) Stamps(DateTimeOffset now)
    {
        var utc = now.UtcDateTime;
        return (utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture), utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
    }

    private static string StringToSign(string stamp, string scope, string request) => $"AWS4-HMAC-SHA256\n{stamp}\n{scope}\n{Hash(request)}";

    private static string Signature(AwsCredentials credentials, string date, string region, string service, string stringToSign)
    {
        var key = Hmac(Encoding.UTF8.GetBytes("AWS4" + credentials.SecretAccessKey), date);
        key = Hmac(key, region);
        key = Hmac(key, service);
        key = Hmac(key, "aws4_request");
        return Hex(Hmac(key, stringToSign));
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
