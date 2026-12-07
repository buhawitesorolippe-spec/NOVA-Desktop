using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal sealed record ResearchIllustration(
    PdfRasterImage Image,
    string Title,
    string Creator,
    string License,
    string TopicHeading,
    string SourceUrl);

internal sealed record ResearchIllustrationSearchResult(
    IReadOnlyList<ResearchIllustration> Illustrations,
    IReadOnlyList<string> Warnings);

internal static class WikimediaCommonsService
{
    private const int MaxResults = 25;
    private const int MaxImagesPerPdf = 8;
    private const int MaxImageBytes = 3 * 1024 * 1024;
    private const int MaxTotalImageBytes = 30 * 1024 * 1024;
    private const int MaxApiResponseBytes = 2 * 1024 * 1024;
    private const int ThumbnailWidth = 1000;
    private static readonly HashSet<string> SearchStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "der", "die", "das", "den", "dem", "des", "ein", "eine", "einer", "einem", "eines",
        "und", "oder", "mit", "von", "für", "aus", "bei", "zur", "zum", "im", "in", "am",
        "an", "auf", "über", "unter", "nach", "weitere", "quelle", "quellen", "zusammenfassung",
        "zusammenfassungen", "summary", "dossier", "vorlesung", "kapitel", "teil", "seite", "seiten",
        "pdf", "bwlb", "imtb", "ws", "ss", "the", "and", "with", "from", "for", "of"
    };
    private static readonly string[] TechnicalVisualTerms =
    [
        "diagram", "diagrams", "diagramm", "diagramme", "diagrammen",
        "graph", "graphs", "graphen", "plot", "plots", "chart", "charts",
        "formula", "formulas", "formel", "formeln", "equation", "equations", "gleichung", "gleichungen",
        "flowchart", "flowcharts", "flowdiagram", "flowdiagramm", "schematic", "schematics",
        "schaubild", "schaubilder", "histogram", "histogramm", "scatterplot", "scatterplots",
        "scatterdiagram", "streudiagramm", "linechart", "barchart", "piechart",
        "linegraph", "bargraph", "curve", "curves", "kurve", "kurven",
        "infographic", "infographics", "infografik", "infografiken", "map", "maps", "karte", "karten",
        "marketing mix", "4p"
    ];
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;

    static WikimediaCommonsService()
    {
        var version = typeof(WikimediaCommonsService).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"NOVA-Desktop/{version} (+https://github.com/buhawitesorolippe-spec/NOVA-Desktop/issues)");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public static IReadOnlyList<string> GetTopicHeadings(string summary)
    {
        var matches = Regex.Matches(
            summary,
            @"^(?:(?<level>#{2,4})\s+(?<heading>.+?)\s*#*|(?<number>\d+(?:\.\d+){0,3})\.\s+(?<numberedHeading>.+?))\s*$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        var levelTwo = matches.Cast<Match>()
            .Where(match => match.Groups["level"].Length == 2
                || match.Groups["number"].Success && !match.Groups["number"].Value.Contains('.'))
            .Select(match => CleanTopicHeading(
                match.Groups["heading"].Success
                    ? match.Groups["heading"].Value
                    : match.Groups["numberedHeading"].Value))
            .Where(topic => topic.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var topics = levelTwo.Length > 0
            ? levelTwo
            : matches.Cast<Match>()
                .Select(match => CleanTopicHeading(
                    match.Groups["heading"].Success
                        ? match.Groups["heading"].Value
                        : match.Groups["numberedHeading"].Value))
                .Where(topic => topic.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        topics = topics.Where(topic => !IsGenericHeading(topic)).ToArray();
        if (topics.Length == 0)
        {
            topics = Regex.Matches(
                    summary,
                    @"^\s*(?:\*\*(?<bold>.+?)\*\*|__(?<underline>.+?)__)\s*:?\s*$",
                    RegexOptions.Multiline | RegexOptions.CultureInvariant)
                .Cast<Match>()
                .Select(match => CleanTopicHeading(
                    match.Groups["bold"].Success
                        ? match.Groups["bold"].Value
                        : match.Groups["underline"].Value))
                .Where(topic => topic.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        return topics.Where(topic => !IsGenericHeading(topic)).Take(8).ToArray();
    }

    public static async Task<ResearchIllustrationSearchResult> SearchAsync(
        IReadOnlyList<string> topics, int maximumImages, Action<string> progress, CancellationToken cancellationToken)
    {
        if (maximumImages is < 1 or > MaxImagesPerPdf)
            throw new ArgumentOutOfRangeException(
                nameof(maximumImages), $"Es sind höchstens {MaxImagesPerPdf} fachliche Webgrafiken pro PDF erlaubt.");
        if (topics.Count == 0)
            throw new ArgumentException("Die Zusammenfassung enthält keine thematischen Überschriften für die Bildsuche.", nameof(topics));

        var illustrations = new List<ResearchIllustration>(maximumImages);
        var warnings = new List<string>();
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        var totalRawCandidateCount = 0;
        var totalCandidateCount = 0;
        var totalFilteredCandidateCount = 0;

        ResearchIllustrationSearchResult CompleteSearch()
        {
            var logFailure = DiagnosticLog.TryWrite(
                "WikimediaCommons",
                $"Bildsuche abgeschlossen: Themen={seenTopics.Count}, Kandidaten={totalCandidateCount}, " +
                $"Rohkandidaten={totalRawCandidateCount}, gefiltert={totalFilteredCandidateCount}, " +
                $"eingebettet={illustrations.Count}, Warnungen={warnings.Count}.");
            if (logFailure is not null)
                warnings.Add(logFailure.Trim());
            return new ResearchIllustrationSearchResult(illustrations, warnings);
        }

        foreach (var topic in topics)
        {
            if (!seenTopics.Add(topic))
                continue;
            var rawCandidateCount = 0;
            var candidateCount = 0;
            var filteredCandidateCount = 0;
            foreach (var query in BuildSearchQueries(topic))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress($"Wikimedia Commons sucht Fachgrafiken zu „{topic}“ …");
                JsonElement[] candidates;
                try
                {
                    candidates = await SearchCandidatesAsync(query, cancellationToken);
                }
                catch (Exception error) when (
                    error is HttpRequestException or JsonException or IOException
                        || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    DiagnosticLog.TryWriteException("WikimediaCommons", error);
                    warnings.Add($"Suche zu „{topic}“ konnte nicht geladen werden: {error.Message}");
                    continue;
                }

                rawCandidateCount += candidates.Length;
                totalRawCandidateCount += candidates.Length;
                foreach (var candidate in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!TryReadCandidate(candidate, out var image))
                        continue;
                    candidateCount++;
                    totalCandidateCount++;
                    if (!IsTechnicalVisual(image, topic, query))
                    {
                        filteredCandidateCount++;
                        totalFilteredCandidateCount++;
                        continue;
                    }
                    if (seenSources.Contains(image.SourceUrl))
                        continue;

                    try
                    {
                        progress($"Fachgrafik zu „{topic}“ wird geladen ({illustrations.Count + 1}/{maximumImages}) …");
                        using var imageResponse = await GetResponseWithRetryAsync(
                            image.ThumbnailUrl, cancellationToken);
                        if (!imageResponse.IsSuccessStatusCode)
                        {
                            var error = new HttpRequestException(
                                $"Wikimedia Commons thumbnail request returned HTTP {(int)imageResponse.StatusCode}.",
                                null,
                                imageResponse.StatusCode);
                            DiagnosticLog.TryWriteException("WikimediaCommons", error);
                            warnings.Add($"Grafik „{image.Title}“ antwortete mit HTTP {(int)imageResponse.StatusCode}.");
                            continue;
                        }
                        var mimeType = imageResponse.Content.Headers.ContentType?.MediaType;
                        if (mimeType is not ("image/jpeg" or "image/png"))
                            continue;

                        byte[] imageBytes;
                        try
                        {
                            imageBytes = await ReadLimitedAsync(imageResponse, MaxImageBytes, cancellationToken);
                        }
                        catch (InvalidDataException)
                        {
                            continue;
                        }
                        if (totalBytes + imageBytes.Length > MaxTotalImageBytes)
                            return CompleteSearch();

                        PdfRasterImage decodedImage;
                        try
                        {
                            decodedImage = ResearchDocumentService.DecodeImage(imageBytes);
                        }
                        catch (Exception error) when (
                            error is IOException or FormatException or NotSupportedException or ArgumentException)
                        {
                            continue;
                        }

                        illustrations.Add(new ResearchIllustration(
                            decodedImage,
                            image.Title,
                            image.Creator,
                            image.License,
                            topic,
                            image.SourceUrl));
                        seenSources.Add(image.SourceUrl);
                        totalBytes += imageBytes.Length;
                        if (illustrations.Count >= maximumImages)
                            return CompleteSearch();
                    }
                    catch (HttpRequestException error)
                    {
                        DiagnosticLog.TryWriteException("WikimediaCommons", error);
                        warnings.Add($"Grafik „{image.Title}“ konnte nicht geladen werden: {error.Message}");
                    }
                    catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
                    {
                        DiagnosticLog.TryWriteException("WikimediaCommons", error);
                        warnings.Add($"Grafik „{image.Title}“ konnte nicht rechtzeitig geladen werden.");
                    }
                    catch (IOException error)
                    {
                        DiagnosticLog.TryWriteException("WikimediaCommons", error);
                        warnings.Add($"Grafik „{image.Title}“ konnte nicht gelesen werden: {error.Message}");
                    }
                }
                if (illustrations.Any(illustration =>
                    illustration.TopicHeading.Equals(topic, StringComparison.OrdinalIgnoreCase)))
                    break;
            }

            if (rawCandidateCount > 0
                && !illustrations.Any(illustration =>
                    illustration.TopicHeading.Equals(topic, StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add(
                    $"Commons lieferte {rawCandidateCount} Suchtreffer zu „{topic}“, aber keine passende lizenzierte Fachgrafik. " +
                    $"{candidateCount} Treffer erfüllten Metadaten-/Lizenzprüfungen; {filteredCandidateCount} davon fehlten visuelle oder thematische Hinweise.");
            }
        }

        return CompleteSearch();
    }

    private static string CleanTopicHeading(string value)
    {
        var cleaned = Regex.Replace(value, @"\[(?<text>[^\]]+)\]\([^)]+\)", "$1");
        cleaned = Regex.Replace(cleaned, @"[`*_~]", "");
        return Regex.Replace(WebUtility.HtmlDecode(cleaned), @"\s+", " ").Trim();
    }

    private static bool IsGenericHeading(string topic) =>
        Regex.IsMatch(
            topic,
            @"^(?:inhaltsverzeichnis|themenübersicht|zusammenfassung|management[- ]zusammenfassung|management summary|quellen|literatur|hinweise|übungsaufgaben|klausurtraining|prüfungstraining|overview|contents)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static IReadOnlyList<string> BuildSearchQueries(string searchTerm)
    {
        var keywords = Regex.Matches(searchTerm, @"[\p{L}]{3,}")
            .Select(match => match.Value)
            .Where(word => !SearchStopWords.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToArray();
        if (keywords.Length == 0)
            return [];

        var topic = string.Join(' ', keywords);
        return new[] { "diagram", "graph", "formula", topic }
            .Select(kind => string.Equals(kind, topic, StringComparison.OrdinalIgnoreCase)
                ? topic
                : $"{topic} {kind}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static async Task<JsonElement[]> SearchCandidatesAsync(
        string searchTerm, CancellationToken cancellationToken)
    {
        var apiUrl = "https://commons.wikimedia.org/w/api.php?" + string.Join("&",
        [
            "action=query",
            "format=json",
            "formatversion=2",
            "generator=search",
            $"gsrsearch={Uri.EscapeDataString(searchTerm)}",
            "gsrnamespace=6",
            $"gsrlimit={MaxResults}",
            "prop=imageinfo%7Ccategories",
            "iiprop=url%7Cextmetadata",
            $"iiurlwidth={ThumbnailWidth}",
            "cllimit=8",
            "clshow=!hidden",
            "maxlag=5"
        ]);
        using var apiResponse = await GetResponseWithRetryAsync(apiUrl, cancellationToken);
        if (!apiResponse.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Wikimedia Commons meldet HTTP {(int)apiResponse.StatusCode}.",
                null,
                apiResponse.StatusCode);

        var apiBytes = await ReadLimitedAsync(apiResponse, MaxApiResponseBytes, cancellationToken);
        using var json = JsonDocument.Parse(apiBytes);
        if (!json.RootElement.TryGetProperty("query", out var query)
            || !query.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array)
            return [];
        return pages.EnumerateArray().Select(page => page.Clone()).ToArray();
    }

    private static async Task<HttpResponseMessage> GetResponseWithRetryAsync(
        string url, CancellationToken cancellationToken)
    {
        const int maximumAttempts = 3;
        for (var attempt = 0; attempt < maximumAttempts; attempt++)
        {
            await RequestGate.WaitAsync(cancellationToken);
            HttpResponseMessage response;
            try
            {
                var elapsed = DateTimeOffset.UtcNow - _lastRequestUtc;
                var minimumInterval = TimeSpan.FromMilliseconds(1_100);
                if (_lastRequestUtc != DateTimeOffset.MinValue && elapsed < minimumInterval)
                    await Task.Delay(minimumInterval - elapsed, cancellationToken);

                _lastRequestUtc = DateTimeOffset.UtcNow;
                response = await Http.GetAsync(
                    url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            finally
            {
                RequestGate.Release();
            }

            if (response.StatusCode != HttpStatusCode.TooManyRequests
                || attempt == maximumAttempts - 1)
                return response;

            var retryDelay = GetRetryDelay(response, attempt);
            response.Dispose();
            await Task.Delay(retryDelay, cancellationToken);
        }

        throw new InvalidOperationException("Wikimedia-Anfrage wurde ohne Ergebnis beendet.");
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        var delay = retryAfter?.Delta
            ?? (retryAfter?.Date is { } retryDate
                ? retryDate - DateTimeOffset.UtcNow
                : TimeSpan.FromSeconds(2 << attempt));
        return TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 1, 30));
    }

    private static bool TryReadCandidate(JsonElement page, out ImageCandidate candidate)
    {
        candidate = default!;
        if (!page.TryGetProperty("imageinfo", out var imageInfo)
            || imageInfo.ValueKind != JsonValueKind.Array
            || imageInfo.GetArrayLength() == 0)
            return false;
        var info = imageInfo[0];
        var thumbnailUrl = GetString(info, "thumburl");
        var sourceUrl = GetString(info, "descriptionurl");
        if (!IsAllowedThumbnailHost(thumbnailUrl)
            || !IsHttpsHost(sourceUrl, "commons.wikimedia.org")
            || !info.TryGetProperty("extmetadata", out var metadata))
            return false;

        var license = ReadMetadata(metadata, "LicenseShortName");
        if (!IsAllowedLicense(license))
            return false;
        var creator = ReadMetadata(metadata, "Artist");
        if (creator.Length == 0)
            creator = ReadMetadata(metadata, "Credit");
        if (creator.Length == 0 && !IsPublicDomainOrCc0(license))
            return false;

        var title = GetString(page, "title");
        title = title.StartsWith("File:", StringComparison.OrdinalIgnoreCase) ? title[5..] : title;
        title = WebUtility.HtmlDecode(title.Replace('_', ' ')).Trim();
        if (title.Length == 0)
            return false;

        var description = ReadMetadata(metadata, "ImageDescription");
        if (description.Length == 0)
            description = ReadMetadata(metadata, "ObjectName");
        var categories = page.TryGetProperty("categories", out var categoryList)
            && categoryList.ValueKind == JsonValueKind.Array
                ? categoryList.EnumerateArray()
                    .Select(category => GetString(category, "title"))
                    .Where(category => category.Length > 0)
                    .ToArray()
                : [];

        candidate = new ImageCandidate(
            thumbnailUrl,
            title,
            description,
            categories,
            creator.Length == 0 ? "Urheber nicht angegeben" : creator,
            license,
            sourceUrl);
        return true;
    }

    private static bool IsTechnicalVisual(ImageCandidate candidate, string topic, string query)
    {
        var searchableText = NormalizeForMatching(
            $"{candidate.Title} {candidate.Description} {string.Join(' ', candidate.Categories)}");
        var topicWords = Regex.Matches(topic, @"[\p{L}\p{N}]{3,}")
            .Select(match => match.Value)
            .Where(word => !SearchStopWords.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var matchedTopicWords = topicWords.Count(word =>
            searchableText.Contains($" {NormalizeForMatching(word).Trim()} ", StringComparison.Ordinal));
        var hasTopicMatch = matchedTopicWords >= Math.Min(2, topicWords.Length);
        var isMarketingMixAlias = NormalizeForMatching(topic).Contains(" marketing mix ", StringComparison.Ordinal)
            && (searchableText.Contains(" 4p ", StringComparison.Ordinal)
                || searchableText.Contains(" 4 p ", StringComparison.Ordinal)
                || searchableText.Contains(" product price place promotion ", StringComparison.Ordinal));
        if (!hasTopicMatch && !isMarketingMixAlias)
            return false;

        var hasVisualMarker = TechnicalVisualTerms.Any(term =>
            searchableText.Contains($" {term} ", StringComparison.Ordinal));
        var queryIsForAVisual = Regex.IsMatch(
            query, @"\b(?:diagram|graph|formula)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return hasVisualMarker || queryIsForAVisual && (hasTopicMatch || isMarketingMixAlias);
    }

    private static string NormalizeForMatching(string value) =>
        $" {Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim()} ";

    private static bool IsAllowedLicense(string license)
    {
        var normalized = license.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal);
        if (normalized.Contains("NC", StringComparison.Ordinal)
            || normalized.Contains("ND", StringComparison.Ordinal))
            return false;
        return IsPublicDomainOrCc0(license)
            || normalized.Contains("CCBY", StringComparison.Ordinal)
            || normalized.Contains("CREATIVECOMMONSATTRIBUTION", StringComparison.Ordinal);
    }

    private static bool IsPublicDomainOrCc0(string license)
    {
        var normalized = license.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal);
        return normalized.Contains("CC0", StringComparison.Ordinal)
            || normalized.Contains("PUBLICDOMAIN", StringComparison.Ordinal);
    }

    private static bool IsHttpsHost(string value, string expectedHost) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, expectedHost, StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedThumbnailHost(string value) =>
        IsHttpsHost(value, "upload.wikimedia.org")
        || IsHttpsHost(value, "thumb.wikimedia.org");

    private static string ReadMetadata(JsonElement metadata, string key)
    {
        if (!metadata.TryGetProperty(key, out var value)
            || !value.TryGetProperty("value", out var text)
            || text.ValueKind != JsonValueKind.String)
            return "";
        var html = text.GetString() ?? "";
        var plainText = Regex.Replace(html, "<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(plainText), @"\s+", " ").Trim();
    }

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? ""
            : "";

    private static async Task<byte[]> ReadLimitedAsync(
        HttpResponseMessage response, int maximumBytes, CancellationToken cancellationToken)
    {
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > maximumBytes)
            throw new InvalidDataException($"Wikimedia-Inhalt überschreitet das Limit von {maximumBytes / 1024 / 1024} MB.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException($"Wikimedia-Inhalt überschreitet das Limit von {maximumBytes / 1024 / 1024} MB.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        return output.ToArray();
    }

    private sealed record ImageCandidate(
        string ThumbnailUrl,
        string Title,
        string Description,
        string[] Categories,
        string Creator,
        string License,
        string SourceUrl);
}
