using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nova.Desktop;

internal sealed record CoderWorkerAssignment(
    string ModelPath,
    LlamaRuntime Runtime,
    string? DeviceId,
    int GpuLayers,
    string Reason);

internal static class CoderGpuPerformanceScheduler
{
    private const int BenchmarkGenerationTokens = 64;
    private const long DedicatedGpuReserveMiB = 768;
    private const long IntegratedGpuBudgetMiB = 8 * 1024;
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NOVA",
        "coder-gpu-benchmarks.json");
    private static readonly object CacheLock = new();
    private static readonly SemaphoreSlim BenchmarkLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static Dictionary<string, double> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static bool _cacheLoaded;

    public static async Task<IReadOnlyList<CoderWorkerAssignment>> AssignAsync(
        IReadOnlyList<string> modelPaths,
        LlamaRuntime cpuRuntime,
        LlamaRuntime? acceleratorRuntime,
        int cpuThreads,
        CancellationToken cancellationToken,
        Action<string>? reportProgress = null)
    {
        var assignments = modelPaths
            .Select(path => new CoderWorkerAssignment(
                path, cpuRuntime, null, 0,
                "Keine passende dedizierte GPU verfügbar; iGPU bleibt Speicher-Overflow."))
            .ToArray();
        if (modelPaths.Count == 0
            || acceleratorRuntime is null
            || string.Equals(acceleratorRuntime.Kind, "CPU", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(acceleratorRuntime.ExecutablePath))
            return assignments;

        IReadOnlyList<GpuDevice> devices;
        try
        {
            devices = await ReadDevicesAsync(acceleratorRuntime, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or TimeoutException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            reportProgress?.Invoke($"GPU-Erkennung fehlgeschlagen; Sub-Agenten bleiben auf CPU: {error.Message}");
            return assignments;
        }
        if (devices.Count == 0)
            return assignments;

        IReadOnlyList<NvidiaGpuMemorySnapshot> nvidiaDevices = [];
        try
        {
            nvidiaDevices = await NvidiaGpuMemoryProbe.QueryAllGpusAsync(cancellationToken);
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or TimeoutException
                or FormatException or UnauthorizedAccessException)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
        }

        devices = ApplyNvidiaMemorySnapshots(devices, nvidiaDevices);
        var remainingMemory = devices.ToDictionary(
            device => device.Id,
            GetAvailableGpuMemoryMiB,
            StringComparer.OrdinalIgnoreCase);
        var modelOptions = new List<(int Index, long RequiredMiB, List<(GpuDevice Device, double Speed)> Choices)>();

        for (var index = 0; index < modelPaths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var modelPath = modelPaths[index];
            var requiredMiB = EstimateRequiredMemoryMiB(modelPath);
            if (requiredMiB <= 0)
                continue;

            var choices = new List<(GpuDevice Device, double Speed)>();
            double? cpuSpeed = null;
            foreach (var device in devices)
            {
                if (remainingMemory[device.Id] < requiredMiB
                    || (device.IsIntegrated && requiredMiB > IntegratedGpuBudgetMiB))
                    continue;

                try
                {
                    if (cpuSpeed is null)
                    {
                        reportProgress?.Invoke(
                            $"Coder-GPU-Test · CPU-Benchmark für {Path.GetFileName(modelPath)} …");
                        cpuSpeed = await GetBenchmarkAsync(
                            modelPath, cpuRuntime, "none", cpuThreads, cancellationToken,
                            gpuLayers: 0);
                    }

                    reportProgress?.Invoke(
                        $"Coder-GPU-Test · {device.Name} für {Path.GetFileName(modelPath)} …");
                    var gpuSpeed = await GetBenchmarkAsync(
                        modelPath,
                        acceleratorRuntime,
                        device.Id,
                        cpuThreads,
                        cancellationToken,
                        device.Name);
                    if (!device.IsIntegrated || gpuSpeed >= cpuSpeed.Value * 1.15)
                        choices.Add((device, gpuSpeed));
                }
                catch (Exception error) when (
                    error is IOException or InvalidOperationException or TimeoutException
                        or UnauthorizedAccessException or JsonException or FormatException
                        or System.ComponentModel.Win32Exception or ArgumentException
                        or NotSupportedException)
                {
                    DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
                }
            }

            modelOptions.Add((index, requiredMiB, choices));
        }

        foreach (var option in modelOptions
                     .OrderByDescending(item => item.Choices.Count == 0
                         ? 0
                         : item.Choices.Max(choice => choice.Speed))
                     .ThenByDescending(item => item.RequiredMiB))
        {
            var choice = option.Choices
                .Where(candidate => remainingMemory[candidate.Device.Id] >= option.RequiredMiB)
                .OrderBy(candidate => candidate.Device.IsIntegrated)
                .ThenByDescending(candidate => candidate.Speed)
                .FirstOrDefault();
            if (choice.Device is null)
                continue;

            remainingMemory[choice.Device.Id] -= option.RequiredMiB;
            var reason = choice.Device.IsIntegrated
                ? $"iGPU als Speicher-Overflow: {choice.Speed.ToString("0.0", CultureInfo.CurrentCulture)} tok/s " +
                  "und mindestens 15 % schneller als CPU."
                : $"Dedizierte GPU priorisiert: {choice.Speed.ToString("0.0", CultureInfo.CurrentCulture)} tok/s.";
            assignments[option.Index] = new CoderWorkerAssignment(
                modelPaths[option.Index],
                acceleratorRuntime,
                choice.Device.Id,
                99,
                reason);
        }

        return assignments;
    }

    public static async Task<IReadOnlyList<string>?> SelectMainModelDevicesAsync(
        string modelPath,
        LlamaRuntime cpuRuntime,
        LlamaRuntime? acceleratorRuntime,
        int cpuThreads,
        int gpuLayers,
        CancellationToken cancellationToken,
        Action<string>? reportProgress = null)
    {
        if (acceleratorRuntime is null
            || string.Equals(acceleratorRuntime.Kind, "CPU", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(acceleratorRuntime.ExecutablePath))
            return null;

        IReadOnlyList<GpuDevice> devices;
        try
        {
            devices = await ReadDevicesAsync(acceleratorRuntime, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or TimeoutException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            return [];
        }
        if (devices.Count == 0)
            return [];

        IReadOnlyList<NvidiaGpuMemorySnapshot> nvidiaDevices = [];
        try
        {
            nvidiaDevices = await NvidiaGpuMemoryProbe.QueryAllGpusAsync(cancellationToken);
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or TimeoutException
                or FormatException or UnauthorizedAccessException)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
        }
        devices = ApplyNvidiaMemorySnapshots(devices, nvidiaDevices);
        var integratedById = devices.ToDictionary(
            device => device.Id,
            device => device.IsIntegrated,
            StringComparer.OrdinalIgnoreCase);
        var candidates = devices
            .Where(device => GetAvailableGpuMemoryMiB(device) > 0)
            .Select(device => new DeviceBenchmarkCandidate(
                [device.Id],
                device.Name,
                GetAvailableGpuMemoryMiB(device)))
            .ToList();
        if (devices.Count > 1)
        {
            var usableDevices = devices
                .Where(device => GetAvailableGpuMemoryMiB(device) > 0)
                .ToArray();
            if (usableDevices.Length > 1)
                candidates.Add(new DeviceBenchmarkCandidate(
                    usableDevices.Select(device => device.Id).ToArray(),
                    string.Join(" + ", usableDevices.Select(device => device.Name)),
                    usableDevices.Sum(GetAvailableGpuMemoryMiB)));
        }
        if (candidates.Count == 0)
            return [];

        var dedicatedCandidates = candidates
            .Where(candidate => candidate.DeviceIds.All(id => !integratedById[id]))
            .OrderByDescending(candidate => candidate.AvailableMiB)
            .ToArray();
        if (dedicatedCandidates.Length == 1)
        {
            var dedicated = dedicatedCandidates[0];
            DiagnosticLog.TryWrite(
                "CoderGpuScheduler",
                $"{Path.GetFileName(modelPath)} nutzt {dedicated.Name} (dedizierte GPU priorisiert); " +
                "llama.cpp passt die Layerzahl automatisch an den verfügbaren VRAM an.");
            return dedicated.DeviceIds;
        }

        var modelSizeMiB = EstimateRequiredMemoryMiB(modelPath);
        double cpuSpeed;
        try
        {
            reportProgress?.Invoke($"Coder-GPU-Test · CPU-Benchmark für {Path.GetFileName(modelPath)} …");
            cpuSpeed = await GetBenchmarkAsync(
                modelPath, cpuRuntime, "none", cpuThreads, cancellationToken,
                gpuLayers: 0);
        }
        catch (Exception error) when (
            error is IOException or InvalidOperationException or TimeoutException
                or UnauthorizedAccessException or JsonException or FormatException
                or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            if (dedicatedCandidates.Length > 0)
            {
                var dedicated = dedicatedCandidates[0];
                DiagnosticLog.TryWrite(
                    "CoderGpuScheduler",
                    $"{Path.GetFileName(modelPath)} nutzt {dedicated.Name}; " +
                    "CPU-Benchmark fehlgeschlagen, dedizierte GPU wird trotzdem priorisiert.");
                return dedicated.DeviceIds;
            }
            return null;
        }

        DeviceBenchmarkCandidate? bestDedicatedCandidate = null;
        var bestDedicatedSpeed = 0d;
        DeviceBenchmarkCandidate? bestOverflowCandidate = null;
        var bestOverflowSpeed = 0d;
        foreach (var candidate in candidates.OrderBy(candidate =>
                     candidate.DeviceIds.Any(id => integratedById[id]) ? 1 : 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var usesIntegratedGpu = candidate.DeviceIds.Any(id => integratedById[id]);
            if (usesIntegratedGpu && bestDedicatedCandidate is not null)
                break;
            var deviceArg = string.Join("/", candidate.DeviceIds);
            var cacheDevice = string.Join("+", candidate.DeviceIds);
            try
            {
                reportProgress?.Invoke(
                    $"Coder-GPU-Test · {candidate.Name} für Hauptmodell {Path.GetFileName(modelPath)} …");
                var speed = await GetBenchmarkAsync(
                    modelPath,
                    acceleratorRuntime,
                    deviceArg,
                    cpuThreads,
                    cancellationToken,
                    cacheDevice,
                    candidate.DeviceIds.Count > 1,
                    gpuLayers);
                DiagnosticLog.TryWrite(
                    "CoderGpuScheduler",
                    $"{Path.GetFileName(modelPath)}-Benchmark {candidate.Name}: " +
                    $"{speed.ToString("0.0", CultureInfo.InvariantCulture)} tok/s, " +
                    $"{candidate.AvailableMiB} MiB konservativ verfügbar.");
                reportProgress?.Invoke(
                    $"Coder-GPU-Test · {candidate.Name}: {speed.ToString("0.0", CultureInfo.CurrentCulture)} tok/s");
                if (!usesIntegratedGpu && speed > bestDedicatedSpeed)
                {
                    bestDedicatedSpeed = speed;
                    bestDedicatedCandidate = candidate;
                }
                else if (usesIntegratedGpu
                         && speed >= cpuSpeed * 1.15
                         && speed > bestOverflowSpeed)
                {
                    bestOverflowSpeed = speed;
                    bestOverflowCandidate = candidate;
                }
            }
            catch (Exception error) when (
                error is IOException or InvalidOperationException or TimeoutException
                    or UnauthorizedAccessException or JsonException or FormatException
                    or System.ComponentModel.Win32Exception or ArgumentException
                    or NotSupportedException)
            {
                DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            }
        }

        var bestCandidate = bestDedicatedCandidate ?? bestOverflowCandidate;
        var bestSpeed = bestDedicatedCandidate is not null
            ? bestDedicatedSpeed
            : bestOverflowSpeed;
        if (bestCandidate is null)
        {
            if (dedicatedCandidates.Length > 0)
            {
                var dedicated = dedicatedCandidates[0];
                DiagnosticLog.TryWrite(
                    "CoderGpuScheduler",
                    $"{Path.GetFileName(modelPath)} nutzt {dedicated.Name}; " +
                    "dedizierte GPU bleibt aktiv, obwohl der GPU-Benchmark fehlgeschlagen ist.");
                return dedicated.DeviceIds;
            }
            DiagnosticLog.TryWrite(
                "CoderGpuScheduler",
                $"{Path.GetFileName(modelPath)} bleibt auf CPU; keine dedizierte GPU war verfügbar " +
                "und kein iGPU-Overflow-Profil war mindestens 15 % schneller.");
            return [];
        }

        DiagnosticLog.TryWrite(
            "CoderGpuScheduler",
            $"{Path.GetFileName(modelPath)} nutzt {bestCandidate.Name}" +
            (bestDedicatedCandidate is not null ? " (dedizierte GPU priorisiert)" : " (iGPU-Overflow)") + ": " +
            $"{bestSpeed.ToString("0.0", CultureInfo.InvariantCulture)} tok/s " +
            $"gegen {cpuSpeed.ToString("0.0", CultureInfo.InvariantCulture)} tok/s CPU.");
        return bestCandidate.DeviceIds;
    }

    private static async Task<IReadOnlyList<GpuDevice>> ReadDevicesAsync(
        LlamaRuntime runtime, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = runtime.ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(runtime.ExecutablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("--list-devices");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            return [];

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException($"{runtime.Kind} --list-devices überschritt das 15-Sekunden-Zeitlimit.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        var output = await stdoutTask;
        var errorOutput = await stderrTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"{runtime.Kind} --list-devices endete mit Exitcode {process.ExitCode}: {errorOutput.Trim()}");

        var devices = new List<GpuDevice>();
        foreach (Match match in Regex.Matches(
                     output + Environment.NewLine + errorOutput,
                     @"^\s*(?<id>[A-Za-z]+\d+)\s*:\s*(?<name>.+?)\s*\((?<total>\d+)\s*MiB,\s*(?<free>\d+)\s*MiB free\)",
                     RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            if (!long.TryParse(match.Groups["total"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var totalMiB)
                || !long.TryParse(match.Groups["free"].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var freeMiB)
                || totalMiB <= 0
                || freeMiB < 0)
                continue;

            var name = match.Groups["name"].Value.Trim();
            devices.Add(new GpuDevice(
                match.Groups["id"].Value,
                name,
                totalMiB,
                freeMiB,
                IsIntegratedDevice(name, totalMiB)));
        }
        return devices;
    }

    private static IReadOnlyList<GpuDevice> ApplyNvidiaMemorySnapshots(
        IReadOnlyList<GpuDevice> devices,
        IReadOnlyList<NvidiaGpuMemorySnapshot> nvidiaDevices)
    {
        if (nvidiaDevices.Count == 0)
            return devices;

        return devices.Select(device =>
        {
            var nvidia = nvidiaDevices.FirstOrDefault(snapshot =>
                device.Name.Contains(snapshot.Name, StringComparison.OrdinalIgnoreCase)
                || snapshot.Name.Contains(device.Name, StringComparison.OrdinalIgnoreCase));
            return nvidia is null
                ? device
                : device with
                {
                    TotalMiB = nvidia.TotalMiB,
                    FreeMiB = nvidia.FreeMiB,
                    IsIntegrated = false
                };
        }).ToArray();
    }

    private static bool IsIntegratedDevice(string name, long totalMiB) =>
        totalMiB > 12 * 1024
        && (name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Integrated", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Iris", StringComparison.OrdinalIgnoreCase)
            || name.Contains("UHD Graphics", StringComparison.OrdinalIgnoreCase));

    private static long GetAvailableGpuMemoryMiB(GpuDevice device)
    {
        var availableMiB = device.IsIntegrated
            ? Math.Min(device.FreeMiB, IntegratedGpuBudgetMiB)
            : device.FreeMiB;
        return Math.Max(0, availableMiB - DedicatedGpuReserveMiB);
    }

    private static long EstimateRequiredMemoryMiB(string modelPath)
    {
        try
        {
            var modelMiB = new FileInfo(modelPath).Length / (1024d * 1024d);
            return (long)Math.Ceiling(modelMiB * 1.25 + 1024);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            return 0;
        }
    }

    private static async Task<double> GetBenchmarkAsync(
        string modelPath,
        LlamaRuntime runtime,
        string deviceId,
        int cpuThreads,
        CancellationToken cancellationToken,
        string? deviceName = null,
        bool splitLayers = false,
        int gpuLayers = 99)
    {
        var benchmarkPath = Path.Combine(
            Path.GetDirectoryName(runtime.ExecutablePath) ?? AppContext.BaseDirectory,
            "llama-bench.exe");
        if (!File.Exists(benchmarkPath))
            throw new FileNotFoundException("Die Runtime enthält kein llama-bench.exe.", benchmarkPath);

        var key = CreateCacheKey(
            modelPath, benchmarkPath, $"{deviceId}:{deviceName}", cpuThreads, gpuLayers, splitLayers);
        await BenchmarkLock.WaitAsync(cancellationToken);
        try
        {
            EnsureCacheLoaded();
            lock (CacheLock)
            {
                if (_cache.TryGetValue(key, out var cached))
                    return cached;
            }

            var speed = await RunBenchmarkAsync(
                benchmarkPath, modelPath, deviceId, cpuThreads, cancellationToken, splitLayers, gpuLayers);
            lock (CacheLock)
            {
                _cache[key] = speed;
                SaveCache();
            }
            return speed;
        }
        finally
        {
            BenchmarkLock.Release();
        }
    }

    private static async Task<double> RunBenchmarkAsync(
        string benchmarkPath,
        string modelPath,
        string deviceId,
        int cpuThreads,
        CancellationToken cancellationToken,
        bool splitLayers,
        int gpuLayers)
    {
        var gpu = !string.Equals(deviceId, "none", StringComparison.OrdinalIgnoreCase);
        var startInfo = new ProcessStartInfo
        {
            FileName = benchmarkPath,
            WorkingDirectory = Path.GetDirectoryName(benchmarkPath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        AddArgument(startInfo, "-m", modelPath);
        AddArgument(startInfo, "-p", "0");
        AddArgument(startInfo, "-n", BenchmarkGenerationTokens.ToString(CultureInfo.InvariantCulture));
        AddArgument(startInfo, "-b", "128");
        AddArgument(startInfo, "-ub", "128");
        AddArgument(startInfo, "-t", Math.Max(1, cpuThreads).ToString(CultureInfo.InvariantCulture));
        AddArgument(startInfo, "-ngl", gpu
            ? Math.Max(1, gpuLayers).ToString(CultureInfo.InvariantCulture)
            : "0");
        AddArgument(startInfo, "-dev", deviceId);
        AddArgument(startInfo, "-sm", splitLayers ? "layer" : "none");
        if (gpu)
        {
            AddArgument(startInfo, "-fitt", string.Join(",", deviceId
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(_ => "512")));
            AddArgument(startInfo, "-fitc", "8192");
        }
        AddArgument(startInfo, "-o", "json");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("llama-bench konnte nicht gestartet werden.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException(
                $"llama-bench für {Path.GetFileName(modelPath)} auf {deviceId} überschritt fünf Minuten.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        var output = await stdoutTask;
        var errorOutput = await stderrTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"llama-bench für {deviceId} endete mit Exitcode {process.ExitCode}: {errorOutput.Trim()}");

        var results = JsonNode.Parse(output) as JsonArray
            ?? throw new JsonException("llama-bench lieferte kein JSON-Array.");
        foreach (var result in results.OfType<JsonObject>())
        {
            if (ReadInt(result["n_gen"]) == BenchmarkGenerationTokens
                && ReadDouble(result["avg_ts"]) is > 0 and var tokensPerSecond)
                return tokensPerSecond;
        }

        throw new FormatException("llama-bench lieferte keinen gültigen Generationen-Messwert.");
    }

    private static string CreateCacheKey(
        string modelPath, string benchmarkPath, string deviceId, int cpuThreads, int gpuLayers, bool splitLayers)
    {
        var model = new FileInfo(modelPath);
        var benchmark = new FileInfo(benchmarkPath);
        return string.Join(
            "|",
            Path.GetFullPath(modelPath),
            model.Length.ToString(CultureInfo.InvariantCulture),
            model.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            Path.GetFullPath(benchmarkPath),
            benchmark.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            deviceId,
            cpuThreads.ToString(CultureInfo.InvariantCulture),
            gpuLayers.ToString(CultureInfo.InvariantCulture),
            splitLayers ? "layer" : "none");
    }

    private static void EnsureCacheLoaded()
    {
        lock (CacheLock)
        {
            if (_cacheLoaded)
                return;
            _cacheLoaded = true;
            if (!File.Exists(CachePath))
                return;
            try
            {
                _cache = JsonSerializer.Deserialize<Dictionary<string, double>>(
                             File.ReadAllText(CachePath))
                         ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or JsonException)
            {
                _cache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
            }
        }
    }

    private static void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var temporaryPath = CachePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_cache, JsonOptions));
            File.Move(temporaryPath, CachePath, overwrite: true);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticLog.TryWriteException("CoderGpuScheduler", error);
        }
    }

    private static int? ReadInt(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<int>(out var intValue))
            return intValue;
        return value.TryGetValue<long>(out var longValue) && longValue is >= 0 and <= int.MaxValue
            ? (int)longValue
            : null;
    }

    private static double? ReadDouble(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<double>(out var doubleValue))
            return doubleValue;
        if (value.TryGetValue<int>(out var intValue))
            return intValue;
        if (value.TryGetValue<long>(out var longValue))
            return longValue;
        return null;
    }

    private static void AddArgument(ProcessStartInfo startInfo, string name, string value)
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private sealed record GpuDevice(
        string Id, string Name, long TotalMiB, long FreeMiB, bool IsIntegrated);
    private sealed record DeviceBenchmarkCandidate(
        IReadOnlyList<string> DeviceIds, string Name, long AvailableMiB);
}
