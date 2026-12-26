using System.Text.RegularExpressions;

namespace Shone.Html5;

internal static class PackageAssetRetry
{
    // Only anonymous, version-pinned public npm styles and classic scripts.
    // HTTP failures, certificate errors, fetch/XHR and navigations never opt in.
    private static bool Eligible(HtmlHostRequest request, Uri address)
    {
        if (address is not { Scheme: "https", Host: "cdn.jsdelivr.net", IsDefaultPort: true, Query: "" } ||
            request.Method != "GET" || !request.Body.IsEmpty ||
            request.FetchPolicy is not { SameOrigin: false, RejectRedirects: false, CorsMode: false,
                Credentials: "same-origin", Origin: not "https://fastly.jsdelivr.net" } ||
            request.Headers is not [{ Name: "Accept", Value: var accept }] ||
            accept != "text/css" && !accept.StartsWith("text/javascript,", StringComparison.Ordinal))
            return false;
        return Regex.IsMatch(address.AbsolutePath,
            @"^/npm/(?:@[\w.-]+/)?[\w.-]+@[0-9]+\.[0-9]+\.[0-9]+/[\w./-]+\.(?:css|js)$",
            RegexOptions.CultureInvariant);
    }

    // A null response asks the caller to rebuild the request for the alternate
    // endpoint under the original cancellation token and redirect budget.
    internal static async Task<HttpResponseMessage?> SendAsync(HttpClient client, HttpRequestMessage message,
        HtmlHostRequest request, bool firstAnonymousAttempt, CancellationToken cancellation)
    {
        if (!firstAnonymousAttempt || !Eligible(request, message.RequestUri!))
            return await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        first.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, first.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && first.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException error) when (!cancellation.IsCancellationRequested &&
            (error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError ||
             error.HttpRequestError == HttpRequestError.SecureConnectionError &&
             error.GetBaseException() is System.Net.Sockets.SocketException or IOException))
        {
            return null;
        }
    }
}
