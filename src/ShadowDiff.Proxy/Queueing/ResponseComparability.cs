using Microsoft.Net.Http.Headers;

namespace ShadowDiff.Proxy.Queueing;

/// <summary>
/// Shared comparability policy for primary and shadow responses: a response body is comparable
/// as JSON only when it is identity-encoded (or unencoded) and declares a JSON media type.
/// </summary>
internal static class ResponseComparability
{
    public static bool IsIdentityEncoded(string? encoding) =>
        string.IsNullOrEmpty(encoding) || encoding.Equals("identity", StringComparison.OrdinalIgnoreCase);

    public static bool IsJsonContentType(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var media))
        {
            return false;
        }

        var type = media.MediaType;
        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (type.StartsWith("application/", StringComparison.OrdinalIgnoreCase)
                && type.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsComparableJson(HttpResponse response) =>
        IsComparableJson(response.ContentType, response.Headers.ContentEncoding.ToString());

    public static bool IsComparableJson(string? contentType, string? contentEncoding) =>
        IsIdentityEncoded(contentEncoding) && IsJsonContentType(contentType);
}
