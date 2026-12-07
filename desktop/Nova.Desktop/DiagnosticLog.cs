using System.Text;

namespace Nova.Desktop;

internal static class DiagnosticLog
{
    private const int MaximumLogBytes = 4 * 1024 * 1024;
    private static readonly object Sync = new();

    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NOVA", "logs", "nova.log");

    public static string? TryWrite(string category, string details)
    {
        try
        {
            var entry = $"{DateTimeOffset.Now:O} [{category}] {details.Trim()}{Environment.NewLine}{Environment.NewLine}";
            var bytes = Encoding.UTF8.GetBytes(entry);
            lock (Sync)
            {
                var directory = Path.GetDirectoryName(LogPath)!;
                Directory.CreateDirectory(directory);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length + bytes.Length > MaximumLogBytes)
                {
                    var archivePath = LogPath + ".1";
                    if (File.Exists(archivePath))
                        File.Delete(archivePath);
                    File.Move(LogPath, archivePath);
                }
                File.AppendAllText(LogPath, entry, Encoding.UTF8);
            }
            return null;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $" Diagnoseprotokoll konnte nicht geschrieben werden: {error.Message}";
        }
    }

    public static string? TryWriteException(string category, Exception error) =>
        TryWrite(category, error.ToString());
}
