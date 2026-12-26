using System.Text.RegularExpressions;

namespace Shone.Html5;

internal static class PackageAssetRetry
{
    // Only anonymous, version-pinned public npm styles and classic scripts.
    // HTTP failures, certificate errors, fetch/XHR and navigations never opt in.
    internal static bool Allowed(HtmlHostRequest request, Uri address, HttpRequestException error)
    {
        if (address is not { Scheme: "https", Host: "cdn.jsdelivr.net", IsDefaultPort: true, Query: "" } ||
            request.Method != "GET" || !request.Body.IsEmpty ||
            request.FetchPolicy is not { SameOrigin: false, RejectRedirects: false, CorsMode: false,
                Credentials: "same-origin", Origin: not "https://fastly.jsdelivr.net" } ||
            request.Headers is not [{ Name: "Accept", Value: var accept }] ||
            accept != "text/css" && !accept.StartsWith("text/javascript,", StringComparison.Ordinal))
            return false;
        if (error.HttpRequestError is not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError) &&
            !(error.HttpRequestError == HttpRequestError.SecureConnectionError &&
              error.GetBaseException() is System.Net.Sockets.SocketException or IOException)) return false;
        return Regex.IsMatch(address.AbsolutePath,
            @"^/npm/(?:@[\w.-]+/)?[\w.-]+@[0-9]+\.[0-9]+\.[0-9]+/[\w./-]+\.(?:css|js)$",
            RegexOptions.CultureInvariant);
    }
}
