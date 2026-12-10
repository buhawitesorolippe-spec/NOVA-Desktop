using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nova.Desktop;

internal static class ResearchDiagramService
{
    private const double CanvasWidth = 1200;
    private const double CanvasHeight = 520;
    private const int MaximumDiagrams = 8;
    private const int MaximumPointsPerDiagram = 3;
    private static readonly Brush InkBrush = new SolidColorBrush(Color.FromRgb(32, 54, 76));
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(47, 105, 163));
    private static readonly Brush CardBrush = new SolidColorBrush(Color.FromRgb(239, 246, 252));
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(106, 138, 166));

    public static IReadOnlyList<ResearchIllustration> CreateLocalIllustrations(string summary)
    {
        var topics = WikimediaCommonsService.GetTopicHeadings(summary);
        var sections = ExtractSections(summary, topics);
        if (sections.Count == 0)
        {
            var title = Regex.Match(summary, @"^\s*#\s+(.+?)\s*#*\s*$", RegexOptions.Multiline)
                .Groups[1].Value.Trim();
            if (title.Length == 0)
                title = "Themenübersicht";
            sections.Add((title, ExtractPoints(summary)));
        }

        return sections.Take(MaximumDiagrams)
            .Select(section => new ResearchIllustration(
                RenderDiagram(section.Topic, section.Points),
                "Eigene Fachgrafik",
                "NOVA",
                "Eigene Darstellung",
                section.Topic,
                $"Lokal aus dem Abschnitt „{section.Topic}“ erstellt"))
            .ToArray();
    }

    private static List<(string Topic, IReadOnlyList<string> Points)> ExtractSections(
        string summary, IReadOnlyList<string> topics)
    {
        var topicSet = topics.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sections = new List<(string Topic, IReadOnlyList<string> Points)>();
        var body = new List<string>();
        string? currentTopic = null;

        void CompleteSection()
        {
            if (currentTopic is null)
                return;
            var points = ExtractPoints(string.Join(Environment.NewLine, body));
            sections.Add((currentTopic, points));
        }

        foreach (var line in summary.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var heading = Regex.Match(line, @"^(?<marks>#{2,4})\s+(?<title>.+?)\s*#*\s*$");
            if (heading.Success)
            {
                if (heading.Groups["marks"].Length == 2)
                {
                    CompleteSection();
                    var candidate = CleanHeading(heading.Groups["title"].Value);
                    currentTopic = topicSet.Contains(candidate) ? candidate : null;
                    body.Clear();
                }
                else if (currentTopic is not null)
                {
                    body.Add(heading.Groups["title"].Value);
                }
                continue;
            }

            if (currentTopic is not null)
                body.Add(line);
        }
        CompleteSection();

        if (sections.Count == 0 && topics.Count > 0)
            sections.Add((topics[0], ExtractPoints(summary)));
        return sections;
    }

    private static IReadOnlyList<string> ExtractPoints(string text)
    {
        var points = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var heading = Regex.Match(line.Trim(), @"^#{3,4}\s+(.+?)\s*#*\s*$");
            var bullet = Regex.Match(line.Trim(), @"^(?:[-*+]\s+|\d+[.)]\s+)(.+)$");
            var candidate = heading.Success
                ? heading.Groups[1].Value
                : bullet.Success ? bullet.Groups[1].Value : "";
            candidate = CleanPoint(candidate);
            if (candidate.Length > 0)
                AddPoint(points, candidate);
            if (points.Count >= MaximumPointsPerDiagram)
                return points;
        }

        if (points.Count < MaximumPointsPerDiagram)
        {
            var prose = Regex.Replace(text, @"(?m)^#{1,4}\s+.+$|(?m)^\s*(?:[-*+]\s+|\d+[.)]\s+)", " ");
            foreach (var sentence in Regex.Split(prose, @"(?<=[.!?])\s+"))
            {
                var candidate = CleanPoint(sentence);
                if (candidate.Length > 0)
                    AddPoint(points, candidate);
                if (points.Count >= MaximumPointsPerDiagram)
                    break;
            }
        }

        if (points.Count == 0)
            points.Add("Im Text dieses Abschnitts wurden keine Diagrammpunkte erkannt.");
        return points;
    }

    private static void AddPoint(List<string> points, string candidate)
    {
        if (!points.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            points.Add(candidate);
    }

    private static string CleanHeading(string heading)
    {
        var cleaned = Regex.Replace(heading, @"\[(?<text>[^\]]+)\]\([^)]+\)", "$1");
        cleaned = Regex.Replace(cleaned, @"[`*_~]", "");
        cleaned = Regex.Replace(cleaned, @"^\d+(?:\.\d+){0,3}\.\s*", "");
        return Regex.Replace(cleaned, @"\s+", " ").Trim().TrimEnd('.', ':');
    }

    private static string CleanPoint(string point)
    {
        var cleaned = Regex.Replace(point, @"\[(?<text>[^\]]+)\]\([^)]+\)", "$1");
        cleaned = Regex.Replace(cleaned, @"[`*_~]", "");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        if (cleaned.Length > 170)
            cleaned = cleaned[..167].TrimEnd() + "…";
        return cleaned;
    }

    private static PdfRasterImage RenderDiagram(string topic, IReadOnlyList<string> points)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, CanvasWidth, CanvasHeight));

            var header = new Rect(34, 24, CanvasWidth - 68, 96);
            context.DrawRoundedRectangle(AccentBrush, null, header, 18, 18);
            DrawText(context, topic, 40, 37, CanvasWidth - 80, 68, 31, Brushes.White, true);

            var cardWidth = 330d;
            var gap = 36d;
            var contentWidth = points.Count * cardWidth + Math.Max(0, points.Count - 1) * gap;
            var startX = (CanvasWidth - contentWidth) / 2d;
            var cardY = 205d;
            var cardHeight = 260d;
            var connectorY = 163d;
            var connector = new Pen(LineBrush, 5);
            var centerX = CanvasWidth / 2d;
            context.DrawLine(connector, new Point(centerX, header.Bottom), new Point(centerX, connectorY));
            context.DrawLine(connector,
                new Point(startX + cardWidth / 2d, connectorY),
                new Point(startX + contentWidth - cardWidth / 2d, connectorY));

            for (var index = 0; index < points.Count; index++)
            {
                var x = startX + index * (cardWidth + gap);
                var card = new Rect(x, cardY, cardWidth, cardHeight);
                var cardCenter = x + cardWidth / 2d;
                context.DrawLine(connector, new Point(cardCenter, connectorY), new Point(cardCenter, cardY));
                context.DrawRoundedRectangle(CardBrush, new Pen(AccentBrush, 3), card, 16, 16);
                context.DrawEllipse(AccentBrush, null, new Point(cardCenter, cardY + 45), 22, 22);
                DrawText(context, (index + 1).ToString(CultureInfo.InvariantCulture),
                    cardCenter - 14, cardY + 28, 28, 34, 20, Brushes.White, true);
                DrawText(context, points[index], x + 24, cardY + 82, cardWidth - 48, 158, 23, InkBrush, false);
            }
        }

        var bitmap = new RenderTargetBitmap(
            (int)CanvasWidth, (int)CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return ResearchDocumentService.DecodeImage(output.ToArray());
    }

    private static void DrawText(
        DrawingContext context, string value, double x, double y,
        double maxWidth, double maxHeight, double fontSize, Brush brush, bool bold)
    {
        var formatted = new FormattedText(
            value,
            CultureInfo.GetCultureInfo("de-DE"),
            FlowDirection.LeftToRight,
            new Typeface(
                new FontFamily("Segoe UI"),
                FontStyles.Normal,
                bold ? FontWeights.SemiBold : FontWeights.Normal,
                FontStretches.Normal),
            fontSize,
            brush,
            1d)
        {
            MaxTextWidth = maxWidth,
            MaxTextHeight = maxHeight,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center
        };
        context.DrawText(formatted, new Point(x, y));
    }
}
