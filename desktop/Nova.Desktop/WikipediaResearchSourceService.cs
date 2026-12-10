using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal sealed record OpenResearchWebSource(
    string Title,
    string Content,
    string SourceUrl,
    string HistoryUrl,
    string Creator,
    string License);

internal static class WikipediaResearchSourceService
{
    private const int MaximumSources = 4;
    private const int MaximumSourceCharacters = 5_000;
    private const int MaximumApiResponseBytes = 2 * 1024 * 1024;
    private static readonly HttpClient Http = CreateHttpClient();

    public static async Task<IReadOnlyList<OpenResearchWebSource>> SearchAsync(
        string topic, Action<string> progress, CancellationToken cancellationToken)
    {
        var query = Regex.Replace(topic, @"\s+", " ").Trim();
        if (query.Length == 0)
            throw new ArgumentException("Gib ein Thema für die Suche nach offenen Webquellen an.", nameof(topic));
        if (query.Length > 500)
            query = query[..500];

        progress("Suche ausschließlich offen lizenzierte Texte auf der deutschsprachigen Wikipedia …");
        var searchUrl = "https://de.wikipedia.org/w/api.php?" + string.Join("&",
        [
            "action=query",
            "list=search",
            $"srsearch={Uri.EscapeDataString(query)}",
            "srnamespace=0",
            $"srlimit={MaximumSources}",
            "format=json",
            "formatversion=2"
        ]);
        using var searchResponse = await Http.GetAsync(
            searchUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!searchResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Wikipedia meldet HTTP {(int)searchResponse.StatusCode}.",
                null,
                searchResponse.StatusCode);

        var searchBytes = await ReadLimitedAsync(searchResponse, MaximumApiResponseBytes, cancellationToken);
        using var searchJson = JsonDocument.Parse(searchBytes);
        var titles = ReadSearchTitles(searchJson.RootElement);
        if (titles.Count == 0)
            return [];

        progress($"Lese bis zu {titles.Count} offen lizenzierte Wikipedia-Quellen lokal ein …");
        var pagesUrl = "https://de.wikipedia.org/w/api.php?" + string.Join("&",
        [
            "action=query",
            "prop=extracts%7Cinfo%7Cpageprops",
            "inprop=url",
            "explaintext=1",
            $"exchars={MaximumSourceCharacters}",
            $"titles={Uri.EscapeDataString(string.Join('|', titles))}",
            "format=json",
            "formatversion=2"
        ]);
        using var pagesResponse = await Http.GetAsync(
            pagesUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!pagesResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Wikipedia meldet HTTP {(int)pagesResponse.StatusCode}.",
                null,
                pagesResponse.StatusCode);

        var pagesBytes = await ReadLimitedAsync(pagesResponse, MaximumApiResponseBytes, cancellationToken);
        using var pagesJson = JsonDocument.Parse(pagesBytes);
        return ReadPages(pagesJson.RootElement);
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        var version = typeof(WikipediaResearchSourceService).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"NOVA-Desktop/{version} (+https://github.com/buhawitesorolippe-spec/NOVA-Desktop)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static IReadOnlyList<string> ReadSearchTitles(JsonElement root)
    {
        if (!root.TryGetProperty("query", out var query)
            || !query.TryGetProperty("search", out var results)
            || results.ValueKind != JsonValueKind.Array)
            return [];

        return results.EnumerateArray()
            .Select(result => result.TryGetProperty("title", out var title)
                ? title.GetString()
                : null)
            .Where(title => !string.IsNullOrWhiteSpace(title))
            .Select(title => title!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumSources)
            .ToArray();
    }

    private static IReadOnlyList<OpenResearchWebSource> ReadPages(JsonElement root)
    {
        if (!root.TryGetProperty("query", out var query)
            || !query.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array)
            return [];

        var sources = new List<OpenResearchWebSource>();
        foreach (var page in pages.EnumerateArray())
        {
            if (page.TryGetProperty("pageprops", out var pageProperties)
                && pageProperties.TryGetProperty("disambiguation", out _))
                continue;
            if (!page.TryGetProperty("extract", out var extractElement))
                continue;
            var content = extractElement.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(content))
                continue;

            var title = page.TryGetProperty("title", out var titleElement)
                ? titleElement.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var sourceUrl = page.TryGetProperty("fullurl", out var urlElement)
                ? urlElement.GetString()
                : null;
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Host, "de.wikipedia.org", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                continue;

            if (content.Length > MaximumSourceCharacters)
                content = content[..MaximumSourceCharacters];
            var historyUrl = "https://de.wikipedia.org/w/index.php?title=" +
                             Uri.EscapeDataString(title.Replace(' ', '_')) + "&action=history";
            sources.Add(new OpenResearchWebSource(
                title,
                content,
                uri.AbsoluteUri,
                historyUrl,
                "Wikipedia contributors",
                "CC BY-SA 4.0"));
        }

        return sources;
    }

    private static async Task<byte[]> ReadLimitedAsync(
        HttpResponseMessage response, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var bytesRead = await stream.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
                break;
            if (output.Length + bytesRead > maximumBytes)
                throw new InvalidDataException(
                    $"Die Wikipedia-Antwort überschreitet das NOVA-Limit von {maximumBytes / 1024} KB.");
            output.Write(buffer, 0, bytesRead);
        }
        return output.ToArray();
    }
}
