using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;

namespace Nova.Desktop;

internal static class CoderExcelService
{
    private const string SpreadsheetNamespace =
        "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNamespace =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const int MaximumSheets = 10;
    private const int MaximumRowsPerSheet = 10_000;
    private const int MaximumColumnsPerSheet = 200;
    private const int MaximumCells = 50_000;
    private const int MaximumTextCharacters = 10_000_000;
    private const int MaximumWorkbookBytes = 32 * 1024 * 1024;

    public static byte[] CreateWorkbook(JsonArray sheets)
    {
        if (sheets.Count is < 1 or > MaximumSheets)
            throw new InvalidDataException($"Ein Arbeitsbuch muss 1 bis {MaximumSheets} Tabellenblätter enthalten.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in sheets)
        {
            if (sheet is not JsonObject sheetObject
                || sheetObject["name"] is not JsonValue nameValue
                || !nameValue.TryGetValue<string>(out var name)
                || sheetObject["rows"] is not JsonArray)
                throw new InvalidDataException("Jedes Tabellenblatt benötigt einen Namen und ein rows-Array.");

            if (string.IsNullOrWhiteSpace(name)
                || name.Length > 31
                || name[0] == '\''
                || name[^1] == '\''
                || name.IndexOfAny(['\\', '/', '?', '*', '[', ']', ':']) >= 0
                || !names.Add(name))
                throw new InvalidDataException(
                    $"Der Tabellenblattname „{name}“ ist ungültig oder doppelt vorhanden.");
        }

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(archive, "[Content_Types].xml", writer =>
            {
                writer.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
                writer.WriteStartElement("Default");
                writer.WriteAttributeString("Extension", "rels");
                writer.WriteAttributeString("ContentType", "application/vnd.openxmlformats-package.relationships+xml");
                writer.WriteEndElement();
                writer.WriteStartElement("Default");
                writer.WriteAttributeString("Extension", "xml");
                writer.WriteAttributeString("ContentType", "application/xml");
                writer.WriteEndElement();
                writer.WriteStartElement("Override");
                writer.WriteAttributeString("PartName", "/xl/workbook.xml");
                writer.WriteAttributeString(
                    "ContentType",
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                writer.WriteEndElement();
                for (var index = 0; index < sheets.Count; index++)
                {
                    writer.WriteStartElement("Override");
                    writer.WriteAttributeString("PartName", $"/xl/worksheets/sheet{index + 1}.xml");
                    writer.WriteAttributeString(
                        "ContentType",
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            });

            WriteXmlEntry(archive, "_rels/.rels", writer =>
            {
                writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                writer.WriteStartElement("Relationship");
                writer.WriteAttributeString("Id", "rId1");
                writer.WriteAttributeString(
                    "Type",
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument");
                writer.WriteAttributeString("Target", "xl/workbook.xml");
                writer.WriteEndElement();
                writer.WriteEndElement();
            });

            WriteXmlEntry(archive, "xl/workbook.xml", writer =>
            {
                writer.WriteStartElement("workbook", SpreadsheetNamespace);
                writer.WriteAttributeString("xmlns", "r", null, RelationshipNamespace);
                writer.WriteStartElement("sheets", SpreadsheetNamespace);
                for (var index = 0; index < sheets.Count; index++)
                {
                    var name = sheets[index]!["name"]!.GetValue<string>();
                    writer.WriteStartElement("sheet", SpreadsheetNamespace);
                    writer.WriteAttributeString("name", name);
                    writer.WriteAttributeString("sheetId", (index + 1).ToString(CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("r", "id", RelationshipNamespace, $"rId{index + 1}");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteStartElement("calcPr", SpreadsheetNamespace);
                writer.WriteAttributeString("calcMode", "auto");
                writer.WriteEndElement();
                writer.WriteEndElement();
            });

            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", writer =>
            {
                writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                for (var index = 0; index < sheets.Count; index++)
                {
                    writer.WriteStartElement("Relationship");
                    writer.WriteAttributeString("Id", $"rId{index + 1}");
                    writer.WriteAttributeString(
                        "Type",
                        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet");
                    writer.WriteAttributeString("Target", $"worksheets/sheet{index + 1}.xml");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            });

            var totalCells = 0;
            var totalCharacters = 0;
            for (var index = 0; index < sheets.Count; index++)
            {
                var rows = sheets[index]!["rows"]!.AsArray();
                if (rows.Count > MaximumRowsPerSheet)
                    throw new InvalidDataException(
                        $"Das Tabellenblatt {index + 1} überschreitet das Limit von {MaximumRowsPerSheet} Zeilen.");

                WriteXmlEntry(archive, $"xl/worksheets/sheet{index + 1}.xml", writer =>
                {
                    writer.WriteStartElement("worksheet", SpreadsheetNamespace);
                    writer.WriteStartElement("sheetData", SpreadsheetNamespace);
                    for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                    {
                        if (rows[rowIndex] is not JsonArray row)
                            throw new InvalidDataException(
                                $"Zeile {rowIndex + 1} in Tabellenblatt {index + 1} muss ein Array sein.");
                        if (row.Count > MaximumColumnsPerSheet)
                            throw new InvalidDataException(
                                $"Zeile {rowIndex + 1} in Tabellenblatt {index + 1} überschreitet das Limit von {MaximumColumnsPerSheet} Spalten.");
                        totalCells += row.Count;
                        if (totalCells > MaximumCells)
                            throw new InvalidDataException($"Das Arbeitsbuch überschreitet das Limit von {MaximumCells} Zellen.");

                        writer.WriteStartElement("row", SpreadsheetNamespace);
                        writer.WriteAttributeString("r", (rowIndex + 1).ToString(CultureInfo.InvariantCulture));
                        for (var columnIndex = 0; columnIndex < row.Count; columnIndex++)
                            WriteCell(writer, row[columnIndex], rowIndex + 1, columnIndex + 1, ref totalCharacters);
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                });
            }
        }

        if (output.Length > MaximumWorkbookBytes)
            throw new InvalidDataException("Das Arbeitsbuch überschreitet das NOVA-Limit von 32 MB.");
        return output.ToArray();
    }

    private static void WriteCell(
        XmlWriter writer, JsonNode? value, int row, int column, ref int totalCharacters)
    {
        if (value is null)
            return;

        using var document = JsonDocument.Parse(value.ToJsonString());
        var element = document.RootElement;
        if (element.ValueKind == JsonValueKind.Null)
            return;

        writer.WriteStartElement("c", SpreadsheetNamespace);
        writer.WriteAttributeString("r", $"{GetColumnName(column)}{row}");
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                WriteTextCell(writer, element.GetString() ?? "", ref totalCharacters);
                break;
            case JsonValueKind.Number:
                writer.WriteElementString("v", SpreadsheetNamespace, element.GetRawText());
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteAttributeString("t", "b");
                writer.WriteElementString("v", SpreadsheetNamespace,
                    element.ValueKind == JsonValueKind.True ? "1" : "0");
                break;
            case JsonValueKind.Object:
                WriteFormulaCell(writer, element, ref totalCharacters);
                break;
            default:
                throw new InvalidDataException("Zellenwerte müssen Text, Zahl, Wahrheitswert, null oder eine Formel sein.");
        }
        writer.WriteEndElement();
    }

    private static void WriteTextCell(XmlWriter writer, string text, ref int totalCharacters)
    {
        AddCharacters(text, ref totalCharacters);
        writer.WriteAttributeString("t", "inlineStr");
        writer.WriteStartElement("is", SpreadsheetNamespace);
        writer.WriteStartElement("t", SpreadsheetNamespace);
        writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
        writer.WriteString(text);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteFormulaCell(XmlWriter writer, JsonElement element, ref int totalCharacters)
    {
        if (element.EnumerateObject().Count() != 1
            || !element.TryGetProperty("formula", out var formulaElement)
            || formulaElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Formeln müssen als einzelnes Objekt mit dem Feld formula übergeben werden.");

        var formula = (formulaElement.GetString() ?? "").Trim();
        if (formula.StartsWith('='))
            formula = formula[1..];
        if (formula.Length is 0 or > 8192
            || formula.Contains('[')
            || formula.Contains(']')
            || new[] { "HYPERLINK", "WEBSERVICE", "RTD", "DDE", "EXEC", "CALL" }
                .Any(term => formula.Contains(term, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Die Formel ist leer, zu lang oder enthält eine gesperrte externe Funktion.");

        AddCharacters(formula, ref totalCharacters);
        writer.WriteElementString("f", SpreadsheetNamespace, formula);
    }

    private static void AddCharacters(string value, ref int totalCharacters)
    {
        totalCharacters += value.Length;
        if (totalCharacters > MaximumTextCharacters)
            throw new InvalidDataException("Das Arbeitsbuch überschreitet das NOVA-Limit von 10 Millionen Textzeichen.");
    }

    private static string GetColumnName(int column)
    {
        var name = new StringBuilder();
        while (column > 0)
        {
            column--;
            name.Insert(0, (char)('A' + column % 26));
            column /= 26;
        }
        return name.ToString();
    }

    private static void WriteXmlEntry(
        ZipArchive archive, string entryName, Action<XmlWriter> writeContent)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            CloseOutput = false
        });
        writeContent(writer);
    }
}
