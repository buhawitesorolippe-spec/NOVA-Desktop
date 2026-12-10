using System.Security.Cryptography;
using System.Text;
using System.IO.Compression;

namespace Nova.Desktop;

internal sealed record ProjectFileSnapshot(bool Exists, string? Content, string? Sha256);

internal static class CoderProjectService
{
    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".html", ".css",
        ".js", ".ts", ".tsx", ".jsx", ".py", ".cs", ".csproj", ".sln", ".slnx",
        ".java", ".kt", ".go", ".rs", ".cpp", ".c", ".h", ".hpp", ".sql", ".log",
        ".ini", ".toml", ".ps1", ".sh", ".bat", ".properties", ".cfg", ".conf",
        ".xaml", ".gradle", ".swift", ".dart", ".vue", ".svelte", ".php",
        ".mcmeta", ".vsh", ".fsh", ".glsl", ".vert", ".frag", ".geom", ".tesc", ".tese", ".comp",
        ".kts", ".iss", ".wxs", ".wixproj", ".vcxproj", ".cmake"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".vscode", "bin", "obj", "node_modules", "packages",
        ".venv", "venv", "__pycache__", "dist", "build", ".nova-build", "target"
    };

    public static string ValidateRoot(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Path.IsPathRooted(rootPath))
            throw new InvalidDataException("Wähle einen absoluten Projektordner aus.");

        var fullPath = Path.GetFullPath(rootPath.Trim());
        if (!Directory.Exists(fullPath))
            throw new DirectoryNotFoundException($"Der Projektordner wurde nicht gefunden: {fullPath}");
        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    public static string ValidateContextRoot(string rootPath)
    {
        var root = ValidateRoot(rootPath);
        if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Kontextordner dürfen keine Verknüpfungen oder Junctions sein.");
        return root;
    }

    public static bool RootsOverlap(string firstRoot, string secondRoot)
    {
        var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(firstRoot));
        var second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(secondRoot));
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
            || IsWithinRoot(first, second)
            || IsWithinRoot(second, first);
    }

    public static bool IsEmptyProjectDirectory(string rootPath)
    {
        var root = ValidateRoot(rootPath);
        return !Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly).Any();
    }

    public static string ResolveProject(string rootPath, string relativePath)
    {
        if (!Path.GetExtension(relativePath).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Zum Bauen muss der relative Pfad auf eine .csproj-Datei zeigen.");
        var project = ResolvePath(rootPath, relativePath);
        if (!File.Exists(project))
            throw new FileNotFoundException("Die .NET-Projektdatei wurde im ausgewählten Coder-Ordner nicht gefunden.", project);
        return project;
    }

    public static IReadOnlyList<string> ListTextFiles(string rootPath, int maximumFiles)
    {
        var root = ValidateRoot(rootPath);
        var pending = new Stack<string>();
        var results = new List<string>(Math.Min(maximumFiles, 100));
        pending.Push(root);

        while (pending.Count > 0 && results.Count < maximumFiles)
        {
            var current = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0
                    || !SourceExtensions.Contains(info.Extension))
                    continue;
                results.Add(Path.GetRelativePath(root, file));
                if (results.Count == maximumFiles)
                    break;
            }

            foreach (var directory in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var info = new DirectoryInfo(directory);
                if (IgnoredDirectories.Contains(info.Name)
                    || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                pending.Push(directory);
            }
        }

        return results.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> ListContextFiles(string contextRoot, int maximumFiles)
    {
        var root = ValidateContextRoot(contextRoot);
        return ListTextFiles(root, maximumFiles);
    }

    public static ProjectFileSnapshot ReadContextSnapshot(
        string contextRoot, string relativePath, int maximumBytes)
    {
        var root = ValidateContextRoot(contextRoot);
        return ReadSnapshot(root, relativePath, maximumBytes);
    }

    public static ProjectFileSnapshot ReadSnapshot(string rootPath, string relativePath, int maximumBytes)
    {
        var path = ResolvePath(rootPath, relativePath);
        if (!File.Exists(path))
            return new ProjectFileSnapshot(false, null, null);

        var info = new FileInfo(path);
        if (info.Length > maximumBytes)
            throw new InvalidDataException(
                $"„{relativePath}“ überschreitet das NOVA-Limit von {maximumBytes / (1024 * 1024)} MB.");

        var bytes = File.ReadAllBytes(path);
        var content = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(bytes);
        return new ProjectFileSnapshot(true, content, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public static string WriteFile(string rootPath, string relativePath, string content)
    {
        var target = ResolvePath(rootPath, relativePath);
        var directory = Path.GetDirectoryName(target)
            ?? throw new InvalidDataException("Der Zieldateipfad enthält keinen Ordner.");
        Directory.CreateDirectory(directory);
        target = ResolvePath(rootPath, relativePath);
        var temporary = Path.Combine(directory, $".nova-coder-{Guid.NewGuid():N}.tmp");
        try
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            try
            {
                using var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            File.Move(temporary, target, overwrite: true);
            return target;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static string WriteBinaryFile(string rootPath, string relativePath, byte[] content)
    {
        var target = ResolvePath(rootPath, relativePath);
        var directory = Path.GetDirectoryName(target)
            ?? throw new InvalidDataException("Der Zieldateipfad enthält keinen Ordner.");
        Directory.CreateDirectory(directory);
        target = ResolvePath(rootPath, relativePath);
        var temporary = Path.Combine(directory, $".nova-coder-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(
                       temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(content);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, target, overwrite: true);
            return target;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static string ResolveFilePath(string rootPath, string relativePath) =>
        ResolvePath(rootPath, relativePath);

    public static bool IsSupportedSourceFile(string relativePath) =>
        SourceExtensions.Contains(Path.GetExtension(relativePath));

    public static string ResolveArchivePath(string rootPath, string relativeArchivePath)
    {
        if (!Path.GetExtension(relativeArchivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Der Archivpfad muss auf eine .zip-Datei zeigen.");
        return ResolvePath(rootPath, relativeArchivePath);
    }

    public static string ResolveDirectoryPath(string rootPath, string relativeDirectoryPath)
    {
        var root = ValidateRoot(rootPath);
        if (string.IsNullOrWhiteSpace(relativeDirectoryPath))
            return root;

        var directory = ResolvePath(root, relativeDirectoryPath, allowDirectory: true);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException(
                $"Der ZIP-Quellordner wurde im Projektordner nicht gefunden: {relativeDirectoryPath}");
        return directory;
    }

    public static string CreateZipArchive(string rootPath, string relativeArchivePath) =>
        CreateZipArchive(rootPath, "", relativeArchivePath);

    public static string CreateZipArchive(
        string rootPath, string relativeSourceDirectory, string relativeArchivePath)
    {
        var root = ValidateRoot(rootPath);
        var sourceRoot = ResolveDirectoryPath(root, relativeSourceDirectory);
        var archivePath = ResolveArchivePath(root, relativeArchivePath);
        var archiveDirectory = Path.GetDirectoryName(archivePath)
            ?? throw new InvalidDataException("Der Archivpfad enthält keinen Ordner.");
        Directory.CreateDirectory(archiveDirectory);
        archivePath = ResolvePath(root, relativeArchivePath);

        var temporaryPath = Path.Combine(
            archiveDirectory, $".nova-archive-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(
                       temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var pending = new Stack<string>();
                pending.Push(sourceRoot);
                var addedFiles = 0;
                long totalBytes = 0;
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    foreach (var directory in Directory.EnumerateDirectories(
                                 current, "*", SearchOption.TopDirectoryOnly))
                    {
                        var info = new DirectoryInfo(directory);
                        if (!IgnoredDirectories.Contains(info.Name)
                            && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                            pending.Push(directory);
                    }

                    foreach (var path in Directory.EnumerateFiles(
                                 current, "*", SearchOption.TopDirectoryOnly))
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0
                            || string.Equals(path, archivePath, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(path, temporaryPath, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (++addedFiles > 10_000)
                            throw new InvalidDataException("Das Projekt enthält zu viele Dateien für ein ZIP-Archiv.");
                        totalBytes += info.Length;
                        if (totalBytes > 2L * 1024 * 1024 * 1024)
                            throw new InvalidDataException("Das Projekt überschreitet das ZIP-Limit von 2 GB.");

                        var entryName = Path.GetRelativePath(sourceRoot, path)
                            .Replace(Path.DirectorySeparatorChar, '/');
                        archive.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
                    }
                }
                if (addedFiles == 0)
                    throw new InvalidDataException("Der ZIP-Quellordner enthält keine packbaren Dateien.");
            }

            File.Move(temporaryPath, archivePath, overwrite: true);
            return archivePath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static string ResolvePath(
        string rootPath, string relativePath, bool allowDirectory = false)
    {
        var root = ValidateRoot(rootPath);
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || relativePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new InvalidDataException("Gib einen relativen Dateipfad innerhalb des Projektordners an.");

        var segments = relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment =>
                segment is "." or ".." || segment.Contains(':')
                || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Der Dateipfad enthält ungültige Ordner- oder Dateinamen.");

        var target = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!IsWithinRoot(root, target))
            throw new InvalidDataException("Der Pfad muss innerhalb des ausgewählten Projektordners bleiben.");

        var current = root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            FileSystemInfo? entry = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : File.Exists(current) ? new FileInfo(current) : null;
            if (entry?.LinkTarget is null)
                continue;
            var resolved = entry.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved is null || !IsWithinRoot(root, Path.GetFullPath(resolved.FullName)))
                throw new InvalidDataException("Der Pfad führt über einen Link aus dem Projektordner heraus.");
        }

        if (!allowDirectory && Directory.Exists(target))
            throw new InvalidDataException("Der Pfad bezeichnet einen Ordner, keine Datei.");
        return target;
    }

    private static bool IsWithinRoot(string rootPath, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
