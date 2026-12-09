using System.Security.Cryptography;
using System.Text;

namespace ShadowDiff.Proxy;

/// <summary>
/// HTTP Basic authorization for the diagnostics surface, shared by the endpoint filter that guards
/// the routes and the shadow tee (which strips the credential from proxied traffic). The password
/// must equal the configured <see cref="Options.ShadowDiffOptions.DiagnosticsKey"/>; any user name
/// is accepted. Fails closed: with no key configured, nothing is authorized.
/// </summary>
internal static class DiagnosticsAuthorization
{
    public static bool IsAuthorized(HttpRequest request, string? configuredKey)
    {
        if (string.IsNullOrEmpty(configuredKey))
        {
            return false;
        }

        if (!request.Headers.TryGetValue("Authorization", out var values))
        {
            return false;
        }

        var header = values.ToString();
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
        }
        catch (FormatException)
        {
            return false;
        }

        var separator = decoded.IndexOf(':');
        if (separator < 0)
        {
            return false;
        }

        var password = decoded[(separator + 1)..];
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes(configuredKey));
    }
}
