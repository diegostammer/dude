using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Dude.Core.Secrets;

/// <summary>
/// The PIN asked before connecting (Settings → Passwords; an administrator can require it). Only a salted PBKDF2
/// hash is kept: "pbkdf2-sha256$iterations$salt$hash", all in base64.
/// </summary>
public static class PinLock
{
    private const int Iterations = 100_000;

    public static string Hash(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return string.Join('$', "pbkdf2-sha256", Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    /// <summary>True when <paramref name="pin"/> is the PIN of <paramref name="stored"/>; false for a wrong PIN or an unreadable hash.</summary>
    public static bool Verify(string pin, string? stored)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (stored?.Split('$') is not ["pbkdf2-sha256", var rounds, var salt, var hash]
            || !int.TryParse(rounds, NumberStyles.None, CultureInfo.InvariantCulture, out var iterations))
        {
            return false;
        }

        try
        {
            var expected = Convert.FromBase64String(hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), Convert.FromBase64String(salt), iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
