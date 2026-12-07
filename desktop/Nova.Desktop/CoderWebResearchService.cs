using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal static class CoderWebResearchService
{
    private const int MaximumResponseBytes = 2 * 1024 * 1024;
    private const int MaximumPageCharacters = 16_000;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public static async Task<string> SearchAsync(string query, CancellationToken cancellationToken)
    {
        query = query.Trim();
        if (query.Length is 0 or > 300)
            throw new InvalidDataException("Die Websuche benötigt 1 bis 300 Zeichen.");

        var uri = new Uri("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("NOVA-Desktop/1.0");
        var html = await ReadResponseTextAsync(request, cancellationToken, searchEndpoint: true);
        var anchors = Regex.Matches(
            html,
            """<a\b[^>]*class=["'][^"']*result__a[^"']*["'][^>]*href=["'](?<url>[^"']+)["'][^>]*>(?<title>.*?)</a>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (anchors.Count == 0)
            return "Die Websuche lieferte keine auslesbaren Treffer. Prüfe die Internetverbindung oder öffne die Suchseite selbst.";

        var snippets = Regex.Matches(
            html,
            """<(?:a|div)[^>]*class=["'][^"']*result__snippet[^"']*["'][^>]*>(?<text>.*?)</(?:a|div)>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var results = new List<string>();
        for (var index = 0; index < Math.Min(anchors.Count, 5); index++)
        {
            var anchor = anchors[index];
            var title = CleanHtml(anchor.Groups["title"].Value);
            var target = ResolveSearchResultUrl(anchor.Groups["url"].Value);
            var snippet = index < snippets.Count ? CleanHtml(snippets[index].Groups["text"].Value) : "";
            if (title.Length == 0 || target is null)
                continue;
            results.Add($"{index + 1}. {title}\n   {target}\n   {snippet}");
        }

        return results.Count == 0
            ? "Die Websuche lieferte keine verwendbaren Treffer."
            : "Webtreffer (bitte Quelle und Aktualität prüfen):\n\n" + string.Join("\n\n", results);
    }

    public static async Task<string> ReadPageAsync(string address, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("Es sind nur absolute HTTP-/HTTPS-Adressen ohne Zugangsdaten erlaubt.");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("NOVA-Desktop/1.0");
        var body = await ReadResponseTextAsync(request, cancellationToken, searchEndpoint: false);
        var content = CleanHtml(body);
        if (content.Length > MaximumPageCharacters)
            content = content[..MaximumPageCharacters] + "\n[Webseiteninhalt gekürzt]";
        return $"Gelesene Webseite: {uri}\n\n{content}";
    }

    private static async Task<string> ReadResponseTextAsync(
        HttpRequestMessage initialRequest,
        CancellationToken cancellationToken,
        bool searchEndpoint)
    {
        var currentUri = initialRequest.RequestUri!;
        for (var redirect = 0; redirect <= 3; redirect++)
        {
            await EnsurePublicHostAsync(currentUri, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd("NOVA-Desktop/1.0");
            using var response = await Http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                if (redirect == 3 || response.Headers.Location is null)
                    throw new HttpRequestException("Die Webseite hat zu viele oder ungültige Weiterleitungen.");
                currentUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);
                if (currentUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(currentUri.UserInfo))
                    throw new HttpRequestException("Die Webseite leitete auf eine nicht erlaubte Adresse weiter.");
                continue;
            }

            response.EnsureSuccessStatusCode();
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (searchEndpoint)
            {
                if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Der Suchdienst hat keine HTML-Ergebnisse zurückgegeben.");
            }
            else if (!mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                     && !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
                     && !mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Der Seitentyp „{mediaType}“ ist nicht lesbar. NOVA ruft keine Binärdateien ab.");
            }

            if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
                throw new InvalidDataException("Die Webseite ist größer als das NOVA-Leselimit von 2 MB.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + bytesRead > MaximumResponseBytes)
                    throw new InvalidDataException("Die Webseite überschreitet das NOVA-Leselimit von 2 MB.");
                buffer.Write(chunk, 0, bytesRead);
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        throw new HttpRequestException("Die Webseite konnte nicht geladen werden.");
    }

    internal static async Task EnsurePublicHostAsync(Uri uri, CancellationToken cancellationToken)
    {
        var host = uri.DnsSafeHost;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Lokale und interne Netzwerkadressen dürfen nicht abgerufen werden.");

        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(IsNonPublicAddress))
            throw new InvalidDataException("Die Webseite löst auf eine lokale oder nicht öffentliche Netzwerkadresse auf.");
    }

    private static bool IsNonPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || address.IsIPv6UniqueLocal
                || address.Equals(IPAddress.IPv6None)
                || address.Equals(IPAddress.IPv6Any);

        var bytes = address.GetAddressBytes();
        return bytes[0] == 0
            || bytes[0] == 10
            || bytes[0] == 127
            || bytes[0] >= 224
            || bytes[0] == 169 && bytes[1] == 254
            || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
            || bytes[0] == 192 && bytes[1] == 168
            || bytes[0] == 100 && bytes[1] is >= 64 and <= 127
            || bytes[0] == 198 && bytes[1] is 18 or 19;
    }

    private static Uri? ResolveSearchResultUrl(string value)
    {
        var decoded = WebUtility.HtmlDecode(value);
        if (Uri.TryCreate(decoded, UriKind.Absolute, out var direct)
            && direct.Scheme is "http" or "https")
            return direct;

        if (!Uri.TryCreate(new Uri("https://duckduckgo.com"), decoded, out var tracking)
            || !tracking.Query.Contains("uddg=", StringComparison.Ordinal))
            return null;
        var destination = tracking.Query.TrimStart('?').Split('&')
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == "uddg")
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .FirstOrDefault();
        return Uri.TryCreate(destination, UriKind.Absolute, out var target)
               && target.Scheme is "http" or "https"
            ? target
            : null;
    }

    private static string CleanHtml(string value)
    {
        var text = Regex.Replace(value, @"(?is)<(script|style|noscript)\b[^>]*>.*?</\1\s*>", " ");
        text = Regex.Replace(text, @"(?i)<(?:br|/p|/div|/li|/h[1-6]|/tr)\b[^>]*>", "\n");
        text = Regex.Replace(text, @"(?s)<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"[ \t]+\n|\n[ \t]+|\n{3,}", "\n\n").Trim();
    }
}
