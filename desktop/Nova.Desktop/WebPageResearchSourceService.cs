using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal sealed record ResearchWebFetchResult(
    IReadOnlyList<OpenResearchWebSource> Sources,
    IReadOnlyList<string> Warnings);

internal static class WebPageResearchSourceService
{
    private const int MaximumUrls = 20;
    private const int MaximumRedirects = 3;
    private const int MaximumResponseBytes = 3 * 1024 * 1024;
    private const int MaximumSourceCharacters = 25_000;
    private static readonly HttpClient Http = CreateHttpClient();

    public static bool TryNormalizeUrl(string value, out string normalizedUrl, out string error)
    {
        normalizedUrl = "";
        error = "";
        if (value.Length > 4096
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.IsLoopback
            || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Port is not (80 or 443))
        {
            error = "Gib eine gültige öffentliche HTTP- oder HTTPS-Webseitenadresse ohne Zugangsdaten ein.";
            return false;
        }

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static async Task<ResearchWebFetchResult> FetchAsync(
        IReadOnlyList<string> urls,
        Action<string> progress,
        CancellationToken cancellationToken)
    {
        if (urls.Count > MaximumUrls)
            throw new InvalidDataException($"Pro Recherche können höchstens {MaximumUrls} Webseiten verarbeitet werden.");

        var sources = new List<OpenResearchWebSource>(urls.Count);
        var warnings = new List<string>();
        for (var index = 0; index < urls.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress($"Webseite {index + 1}/{urls.Count} wird sicher abgerufen …");
            try
            {
                sources.Add(await FetchPageAsync(urls[index], cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (
                error is HttpRequestException or IOException or InvalidDataException or SocketException or UriFormatException
                || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                warnings.Add($"{urls[index]}: {error.Message}");
            }
        }

        return new ResearchWebFetchResult(sources, warnings);
    }

    private static async Task<OpenResearchWebSource> FetchPageAsync(
        string address, CancellationToken cancellationToken)
    {
        if (!TryNormalizeUrl(address, out var normalizedAddress, out var validationError))
            throw new InvalidDataException(validationError);

        var uri = new Uri(normalizedAddress, UriKind.Absolute);
        var response = await SendWithValidatedRedirectsAsync(uri, cancellationToken);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Die Webseite meldet HTTP {(int)response.StatusCode}.",
                    null,
                    response.StatusCode);

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mediaType, "text/plain", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Die Adresse liefert keinen lesbaren Webseiten-Text (Content-Type: {mediaType ?? "unbekannt"}).");

            var bytes = await ReadLimitedAsync(response, cancellationToken);
            var html = Encoding.UTF8.GetString(bytes);
            var title = ExtractTitle(html, uri);
            var text = ExtractReadableText(html);
            if (text.Length < 80)
                throw new InvalidDataException("Die Webseite enthält zu wenig lesbaren Text oder benötigt eine Anmeldung.");
            if (text.Length > MaximumSourceCharacters)
                text = text[..MaximumSourceCharacters] + "\n[Webseiteninhalt für diese Zusammenfassung gekürzt.]";

            return new OpenResearchWebSource(
                title,
                text,
                uri.AbsoluteUri,
                "",
                uri.Host,
                "Nutzungsrechte und Lizenzbedingungen auf der Quellseite beachten");
        }
    }

    private static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        Uri initialUri, CancellationToken cancellationToken)
    {
        var currentUri = initialUri;
        for (var redirectCount = 0; redirectCount <= MaximumRedirects; redirectCount++)
        {
            await EnsurePublicDestinationAsync(currentUri, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            var response = await Http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!IsRedirect(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null)
                throw new InvalidDataException("Die Webseite lieferte eine unvollständige Weiterleitung.");
            if (redirectCount == MaximumRedirects)
                throw new InvalidDataException("Die Webseite leitete zu oft weiter.");

            var redirectedUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (!TryNormalizeUrl(redirectedUri.AbsoluteUri, out var normalized, out var error))
                throw new InvalidDataException($"Unsichere Weiterleitungsadresse: {error}");
            currentUri = new Uri(normalized, UriKind.Absolute);
        }

        throw new InvalidDataException("Die Webseite konnte nicht sicher abgerufen werden.");
    }

    private static async Task EnsurePublicDestinationAsync(
        Uri uri, CancellationToken cancellationToken)
    {
        var host = uri.IdnHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Lokale oder interne Webseitenadressen sind gesperrt.");

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literalAddress))
            addresses = [literalAddress];
        else
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(IsNonPublicAddress))
            throw new InvalidDataException("Die Webseitenadresse verweist auf ein lokales oder nicht öffentliches Netzwerk.");
    }

    private static bool IsNonPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)
            || address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.IsIPv6Multicast
            || address.IsIPv6UniqueLocal)
            return true;

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var isGlobalUnicast = (bytes[0] & 0xe0) == 0x20;
            var isDocumentation = bytes[0] == 0x20 && bytes[1] == 0x01
                                  && bytes[2] == 0x0d && bytes[3] == 0xb8;
            return !isGlobalUnicast || isDocumentation;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return true;

        return bytes[0] is 0 or 10 or 127 or >= 224
               || bytes[0] == 100 && (bytes[1] & 0xc0) == 64
               || bytes[0] == 169 && bytes[1] == 254
               || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
               || bytes[0] == 192 && bytes[1] == 168
               || bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0
               || bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2
               || bytes[0] == 198 && bytes[1] is 18 or 19
               || bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100
               || bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip
                                       | DecompressionMethods.Deflate
                                       | DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        var version = typeof(WebPageResearchSourceService).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"NOVA-Desktop/{version} (+https://github.com/buhawitesorolippe-spec/NOVA-Desktop)");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html, application/xhtml+xml, text/plain");
        return client;
    }

    private static async Task<byte[]> ReadLimitedAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
            throw new InvalidDataException("Die Webseite überschreitet das NOVA-Limit von 3 MB.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var bytesRead = await stream.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
                break;
            if (output.Length + bytesRead > MaximumResponseBytes)
                throw new InvalidDataException("Die Webseite überschreitet das NOVA-Limit von 3 MB.");
            output.Write(buffer, 0, bytesRead);
        }
        return output.ToArray();
    }

    private static string ExtractTitle(string html, Uri uri)
    {
        var match = Regex.Match(
            html, @"<title\b[^>]*>(.*?)</title\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!match.Success)
            return uri.Host;
        var title = WebUtility.HtmlDecode(Regex.Replace(match.Groups[1].Value, @"<[^>]+>", " "));
        title = Regex.Replace(title, @"\s+", " ").Trim();
        return title.Length > 200 ? title[..200] : string.IsNullOrWhiteSpace(title) ? uri.Host : title;
    }

    private static string ExtractReadableText(string html)
    {
        var content = Regex.Replace(
            html, @"<!--.*?-->",
            " ", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        content = Regex.Replace(
            content,
            @"<(script|style|noscript|svg|iframe|nav|header|footer|form|aside)\b[^>]*>.*?</\1\s*>",
            " ", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        content = Regex.Replace(
            content,
            @"</?(?:article|main|section|p|div|br|hr|h[1-6]|li|ul|ol|table|tr|td|th|blockquote|pre)\b[^>]*>",
            "\n", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        content = Regex.Replace(content, @"<[^>]+>", " ");
        content = WebUtility.HtmlDecode(content);
        content = Regex.Replace(content, @"[\t\f\v ]+", " ");
        content = Regex.Replace(content, @" *\r?\n *", "\n");
        content = Regex.Replace(content, @"\n{3,}", "\n\n");
        return content.Trim();
    }
}
