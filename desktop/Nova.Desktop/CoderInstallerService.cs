using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Text;

namespace Nova.Desktop;

internal sealed record CoderInstallerDownloadProgress(long BytesReceived, long? TotalBytes);

internal static class CoderInstallerService
{
    private const long MaximumInstallerBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly byte[] MsiSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromMinutes(30)
    };

    public static string GetDestinationPath(string fileName)
    {
        ValidateFileName(fileName);
        var downloadsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = Path.Combine(downloadsDirectory, fileName);
        for (var suffix = 1; File.Exists(candidate); suffix++)
            candidate = Path.Combine(downloadsDirectory, $"{name} ({suffix}){extension}");
        return candidate;
    }

    public static async Task ValidateSourceAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.HostNameType != UriHostNameType.Dns)
            throw new InvalidDataException(
                "Installer dürfen nur von öffentlichen HTTPS-Domains ohne Zugangsdaten geladen werden.");

        await CoderWebResearchService.EnsurePublicHostAsync(uri, cancellationToken);
    }

    public static void MarkAsInternetDownloaded(string path, Uri sourceUri)
    {
        var zoneInformation =
            $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={sourceUri.AbsoluteUri}\r\n";
        File.WriteAllText(
            path + ":Zone.Identifier",
            zoneInformation,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static async Task<Uri> DownloadInstallerAsync(
        Uri initialUri,
        string destinationPath,
        IProgress<CoderInstallerDownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        var currentUri = initialUri;
        var destinationCreated = false;
        var completed = false;
        try
        {
            for (var redirect = 0; redirect <= MaximumRedirects; redirect++)
            {
                await ValidateSourceAsync(currentUri, cancellationToken);
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                request.Headers.UserAgent.ParseAdd("NOVA-Desktop/1.0");
                using var response = await Http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (redirect == MaximumRedirects || response.Headers.Location is null)
                        throw new HttpRequestException("Der Download hat zu viele oder ungültige Weiterleitungen.");

                    currentUri = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(currentUri, response.Headers.Location);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var contentLength = response.Content.Headers.ContentLength;
                if (contentLength is > MaximumInstallerBytes)
                    throw new InvalidDataException("Der Installer überschreitet das NOVA-Limit von 2 GB.");

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(
                    destinationPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                destinationCreated = true;

                var buffer = new byte[64 * 1024];
                long totalBytes = 0;
                int bytesRead;
                while ((bytesRead = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    totalBytes += bytesRead;
                    if (totalBytes > MaximumInstallerBytes)
                        throw new InvalidDataException("Der Installer überschreitet das NOVA-Limit von 2 GB.");

                    await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    progress.Report(new CoderInstallerDownloadProgress(totalBytes, contentLength));
                }

                if (contentLength is long expectedLength && expectedLength != totalBytes)
                    throw new HttpRequestException("Der Download wurde unvollständig übertragen.");

                await output.FlushAsync(cancellationToken);
                if (!HasInstallerSignature(destinationPath))
                    throw new InvalidDataException(
                        "Die heruntergeladene Datei ist kein gültiger EXE- oder MSI-Installer.");

                completed = true;
                return currentUri;
            }

            throw new HttpRequestException("Der Download konnte nicht abgeschlossen werden.");
        }
        finally
        {
            if (!completed && destinationCreated && File.Exists(destinationPath))
                File.Delete(destinationPath);
        }
    }

    private static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.Length > 128
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !(Path.GetExtension(fileName).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                 || Path.GetExtension(fileName).Equals(".msi", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(
                "Der Installername muss ein einfacher Dateiname mit .exe- oder .msi-Endung sein.");
    }

    private static bool HasInstallerSignature(string path)
    {
        var extension = Path.GetExtension(path);
        using var installer = File.OpenRead(path);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var dosHeader = new byte[64];
            if (installer.Length < dosHeader.Length)
                return false;
            installer.ReadExactly(dosHeader);
            if (dosHeader[0] != 0x4D || dosHeader[1] != 0x5A)
                return false;

            var peOffset = BinaryPrimitives.ReadInt32LittleEndian(dosHeader.AsSpan(0x3C, 4));
            if (peOffset < dosHeader.Length || peOffset > 1024 * 1024 || peOffset > installer.Length - 4)
                return false;
            installer.Position = peOffset;
            var peSignature = new byte[4];
            installer.ReadExactly(peSignature);
            return peSignature.SequenceEqual(new byte[] { 0x50, 0x45, 0, 0 });
        }

        if (!extension.Equals(".msi", StringComparison.OrdinalIgnoreCase)
            || installer.Length < MsiSignature.Length)
            return false;
        var msiHeader = new byte[MsiSignature.Length];
        installer.ReadExactly(msiHeader);
        return MsiSignature.SequenceEqual(msiHeader);
    }
}
