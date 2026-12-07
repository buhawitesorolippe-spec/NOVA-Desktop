using System.Diagnostics;
using System.Globalization;

namespace Nova.Desktop;

internal sealed record NvidiaGpuMemorySnapshot(string Name, long TotalMiB, long FreeMiB, int Index);

internal static class NvidiaGpuMemoryProbe
{
    public static async Task<NvidiaGpuMemorySnapshot> QueryFirstGpuAsync(
        CancellationToken cancellationToken)
    {
        return (await QueryAllGpusAsync(cancellationToken)).First();
    }

    public static async Task<IReadOnlyList<NvidiaGpuMemorySnapshot>> QueryAllGpusAsync(
        CancellationToken cancellationToken)
    {
        var executable = FindNvidiaSmiPath()
            ?? throw new FileNotFoundException("nvidia-smi wurde nicht gefunden.");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        process.StartInfo.ArgumentList.Add("--query-gpu=index,name,memory.total,memory.free");
        process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
        if (!process.Start())
            throw new InvalidOperationException("nvidia-smi konnte nicht gestartet werden.");

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException("nvidia-smi antwortete nicht innerhalb von drei Sekunden.");
        }
        finally
        {
            if (!process.HasExited)
            {
                TryKill(process);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        var output = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"nvidia-smi wurde mit Fehlercode {process.ExitCode} beendet: {error.Trim()}");

        var snapshots = new List<NvidiaGpuMemorySnapshot>();
        foreach (var line in output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length < 4
                || !int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
                || !long.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalMiB)
                || !long.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var freeMiB)
                || totalMiB <= 0
                || freeMiB < 0)
                throw new FormatException("Die VRAM-Angaben von nvidia-smi waren nicht lesbar.");

            snapshots.Add(new NvidiaGpuMemorySnapshot(fields[1], totalMiB, freeMiB, index));
        }
        if (snapshots.Count == 0)
            throw new FormatException("nvidia-smi hat keine GPUs gemeldet.");
        return snapshots;
    }

    private static string? FindNvidiaSmiPath()
    {
        var candidates = new List<string>();
        foreach (var programFiles in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                 }.Where(path => !string.IsNullOrWhiteSpace(path)))
            candidates.Add(Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"));

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            candidates.Add(Path.Combine(directory, "nvidia-smi.exe"));

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
                continue;

            var company = FileVersionInfo.GetVersionInfo(candidate).CompanyName;
            if (company?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true)
                return candidate;
        }

        return null;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException)
        {
        }
    }
}
