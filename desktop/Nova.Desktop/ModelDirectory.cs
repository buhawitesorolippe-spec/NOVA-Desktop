using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal sealed record ModelFileInfo(
    string FileName,
    string FullPath,
    string DirectoryPath,
    bool IsPrimaryDirectory,
    string? SourceDirectory = null)
{
    public string DisplayName =>
        SourceDirectory is null ? FileName : $"{FileName} — {SourceDirectory}";
}

internal sealed record ModelDiscoveryResult(
    IReadOnlyList<ModelFileInfo> Models,
    IReadOnlyList<string> Errors);

internal static class ModelDirectory
{
    public static string PathName { get; } = ResolvePath();

    public static ModelDiscoveryResult Discover(IEnumerable<string>? additionalDirectories = null)
    {
        var models = new List<ModelFileInfo>();
        var errors = new List<string>();
        var directories = GetSearchDirectories(additionalDirectories, errors);

        foreach (var (root, isPrimary) in directories)
        {
            foreach (var directory in EnumerateModelDirectories(root, recursive: true, errors))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (!string.Equals(Path.GetExtension(file), ".gguf", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var fullPath = Path.GetFullPath(file);
                        models.Add(new ModelFileInfo(
                            Path.GetFileName(fullPath),
                            fullPath,
                            directory,
                            isPrimary,
                            isPrimary && string.Equals(root, directory, StringComparison.OrdinalIgnoreCase)
                                ? null
                                : directory));
                    }
                }
                catch (Exception error) when (
                    error is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException or System.Security.SecurityException)
                {
                    errors.Add($"{directory}: {error.Message}");
                }
            }
        }

        var distinctModels = models
            .DistinctBy(model => model.FullPath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(model => model.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(model => model.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ModelDiscoveryResult(distinctModels, errors);
    }

    public static bool IsVisionProjectorFile(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return stem.StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("mmproj_", StringComparison.OrdinalIgnoreCase)
            || stem.Contains("-mmproj-", StringComparison.OrdinalIgnoreCase)
            || stem.Contains("_mmproj_", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("-mmproj", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_mmproj", StringComparison.OrdinalIgnoreCase);
    }

    public static string? FindCompanionVisionProjector(string modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)
            || IsVisionProjectorFile(modelPath)
            || !string.Equals(Path.GetExtension(modelPath), ".gguf", StringComparison.OrdinalIgnoreCase))
            return null;

        var modelDirectory = Path.GetDirectoryName(Path.GetFullPath(modelPath));
        if (modelDirectory is null || !File.Exists(modelPath))
            return null;

        var modelIdentity = GetVisionPairIdentity(modelPath);
        if (modelIdentity.Length == 0)
            return null;

        try
        {
            return Directory.EnumerateFiles(modelDirectory, "*.gguf", SearchOption.TopDirectoryOnly)
                .Where(IsVisionProjectorFile)
                .Where(path => string.Equals(
                    GetVisionPairIdentity(path), modelIdentity, StringComparison.OrdinalIgnoreCase))
                .OrderBy(GetProjectorPrecisionRank)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public static string? GetModelPath(string modelFile, IEnumerable<string>? additionalDirectories = null)
    {
        if (string.IsNullOrWhiteSpace(modelFile))
            return null;

        if (Path.IsPathRooted(modelFile))
        {
            try
            {
                var fullPath = Path.GetFullPath(modelFile);
                if (!File.Exists(fullPath)
                    || !string.Equals(Path.GetExtension(fullPath), ".gguf", StringComparison.OrdinalIgnoreCase))
                    return null;

                foreach (var (directory, _) in GetSearchDirectories(additionalDirectories))
                {
                    var root = Path.GetFullPath(directory)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
                    if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        return fullPath;
                }
                return null;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException)
            {
                return null;
            }
        }

        if (Path.GetFileName(modelFile) != modelFile
            || !string.Equals(Path.GetExtension(modelFile), ".gguf", StringComparison.OrdinalIgnoreCase))
            return null;

        return Discover(additionalDirectories).Models
            .FirstOrDefault(model =>
                string.Equals(model.FileName, modelFile, StringComparison.OrdinalIgnoreCase))
            ?.FullPath;
    }

    public static IReadOnlyList<string> NormalizeAdditionalDirectories(IEnumerable<string>? directories)
    {
        if (directories is null)
            return [];

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(PathName)
        };
        foreach (var directory in directories)
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            var fullPath = Path.GetFullPath(directory.Trim());
            if (seen.Add(fullPath))
                normalized.Add(fullPath);
        }
        return normalized;
    }

    private static IReadOnlyList<(string Path, bool IsPrimary)> GetSearchDirectories(
        IEnumerable<string>? additionalDirectories,
        List<string>? errors = null)
    {
        var directories = new List<(string Path, bool IsPrimary)> { (PathName, true) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(PathName)
        };
        if (additionalDirectories is null)
            return directories;

        foreach (var directory in additionalDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            try
            {
                var fullPath = Path.GetFullPath(directory.Trim());
                if (seen.Add(fullPath))
                    directories.Add((fullPath, false));
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException)
            {
                errors?.Add($"{directory}: {error.Message}");
            }
        }

        return directories;
    }

    private static IEnumerable<string> EnumerateModelDirectories(
        string root, bool recursive, List<string> errors)
    {
        var pending = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Push(root);

        while (pending.Count > 0)
        {
            string current;
            try
            {
                current = Path.GetFullPath(pending.Pop());
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException)
            {
                errors.Add($"{root}: {error.Message}");
                continue;
            }

            if (!visited.Add(current))
                continue;

            yield return current;
            if (!recursive)
                continue;

            string[] children;
            try
            {
                children = Directory.EnumerateDirectories(
                    current, "*", SearchOption.TopDirectoryOnly).ToArray();
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException or System.Security.SecurityException)
            {
                errors.Add($"{current}: {error.Message}");
                continue;
            }

            foreach (var child in children)
            {
                try
                {
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                        pending.Push(child);
                }
                catch (Exception error) when (
                    error is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException or System.Security.SecurityException)
                {
                    errors.Add($"{child}: {error.Message}");
                }
            }
        }
    }

    private static string ResolvePath()
    {
        var executablePath = Path.Combine(AppContext.BaseDirectory, "models");
        var currentPath = Path.Combine(Directory.GetCurrentDirectory(), "models");
        if (PackagedAssetPaths.RunningFromBuildOutput && ContainsModel(currentPath))
            return currentPath;
        if (ContainsModel(executablePath))
            return executablePath;
        var developmentPackageModels = PackagedAssetPaths.DevelopmentPackageRoot is { } packageRoot
            ? Path.Combine(packageRoot, "models")
            : null;
        if (developmentPackageModels is not null && ContainsModel(developmentPackageModels))
            return developmentPackageModels;
        var installedModels = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "NOVA", "models");
        if (ContainsModel(installedModels))
            return installedModels;
        if (Directory.Exists(currentPath))
            return currentPath;
        if (Directory.Exists(executablePath))
            return executablePath;
        if (developmentPackageModels is not null && Directory.Exists(developmentPackageModels))
            return developmentPackageModels;
        if (Directory.Exists(installedModels))
            return installedModels;
        Directory.CreateDirectory(executablePath);
        return executablePath;
    }

    private static bool ContainsModel(string path)
    {
        if (!Directory.Exists(path))
            return false;

        var errors = new List<string>();
        foreach (var directory in EnumerateModelDirectories(path, recursive: true, errors))
        {
            try
            {
                if (Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .Any(file => string.Equals(
                        Path.GetExtension(file), ".gguf", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException or System.Security.SecurityException)
            {
                continue;
            }
        }
        return false;
    }

    private static string GetVisionPairIdentity(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.StartsWith("mmproj-", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("mmproj_", StringComparison.OrdinalIgnoreCase))
            stem = stem[7..];
        else
            stem = Regex.Replace(stem, @"[-_]mmproj(?=[-_]|$)", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        return Regex.Replace(
            stem,
            @"-(?:(?:IQ|Q)\d+(?:_[A-Z0-9]+)*|BF16|F16|F32|FP16|FP32)$",
            "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim('-', '_', ' ');
    }

    private static int GetProjectorPrecisionRank(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.EndsWith("-BF16", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_BF16", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (stem.EndsWith("-F16", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_F16", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (stem.EndsWith("-Q8_0", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_Q8_0", StringComparison.OrdinalIgnoreCase))
            return 2;
        return 3;
    }
}
