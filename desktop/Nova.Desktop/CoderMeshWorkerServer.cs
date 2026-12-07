using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nova.Desktop;

internal sealed record CoderWorkerCompletion(string Content, GenerationMetrics? Metrics);

internal sealed class CoderMeshWorkerServer : IAsyncDisposable
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    private readonly Process _process;
    private readonly StringBuilder _errorLog = new();
    private readonly object _errorLock = new();
    private readonly Uri _chatEndpoint;
    private readonly Uri _healthEndpoint;

    private CoderMeshWorkerServer(Process process, int port)
    {
        _process = process;
        _chatEndpoint = new Uri($"http://127.0.0.1:{port}/v1/chat/completions");
        _healthEndpoint = new Uri($"http://127.0.0.1:{port}/health");
        _process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (string.IsNullOrWhiteSpace(eventArgs.Data))
                return;

            lock (_errorLock)
            {
                _errorLog.AppendLine(eventArgs.Data);
                if (_errorLog.Length > 16_000)
                    _errorLog.Remove(0, _errorLog.Length - 16_000);
            }
        };
    }

    public static async Task<CoderMeshWorkerServer> StartAsync(
        string modelPath,
        LlamaRuntime runtime,
        int cpuThreads,
        CancellationToken cancellationToken,
        string? gpuDeviceId = null,
        int gpuLayers = 0)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("Die ausgewählte Sub-Agent-Modelldatei fehlt.", modelPath);
        if (!File.Exists(runtime.ExecutablePath))
            throw new InvalidOperationException("Für den Sub-Agenten ist keine gültige llama.cpp-Runtime verfügbar.");
        if (gpuDeviceId is null
            && (!string.Equals(runtime.Kind, "CPU", StringComparison.OrdinalIgnoreCase) || gpuLayers != 0))
            throw new InvalidOperationException("CPU-Worker benötigen eine CPU-Runtime und null GPU-Layer.");
        if (gpuDeviceId is not null
            && (string.Equals(runtime.Kind, "CPU", StringComparison.OrdinalIgnoreCase) || gpuLayers <= 0))
            throw new InvalidOperationException("GPU-Worker benötigen eine GPU-Runtime, ein Gerät und GPU-Layer.");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var startInfo = new ProcessStartInfo
        {
            FileName = runtime.ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(runtime.ExecutablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        AddArgument(startInfo, "--model", modelPath);
        AddArgument(startInfo, "--host", "127.0.0.1");
        AddArgument(startInfo, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AddArgument(startInfo, "--ctx-size", "8192");
        AddArgument(startInfo, "--n-gpu-layers", gpuLayers.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        if (gpuDeviceId is not null)
        {
            AddArgument(startInfo, "--device", gpuDeviceId);
            AddArgument(startInfo, "--split-mode", "none");
            AddArgument(startInfo, "--fit-target", "512");
        }
        AddArgument(startInfo, "--threads", Math.Max(1, cpuThreads)
            .ToString(System.Globalization.CultureInfo.InvariantCulture));
        AddArgument(startInfo, "--batch-size", "256");
        AddArgument(startInfo, "--ubatch-size", "128");
        AddArgument(startInfo, "--parallel", "1");
        AddArgument(startInfo, "--flash-attn", "off");

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var server = new CoderMeshWorkerServer(process, port);
        var ready = false;
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Der parallele Sub-Agent-Modellserver konnte nicht gestartet werden.");
            process.BeginErrorReadLine();
            await server.WaitUntilReadyAsync(cancellationToken);
            ready = true;
            return server;
        }
        finally
        {
            if (!ready)
                await server.DisposeAsync();
        }
    }

    public async Task<CoderWorkerCompletion> CompleteAsync(
        JsonArray messages,
        int maxTokens,
        double temperature,
        CancellationToken cancellationToken)
    {
        var request = new JsonObject
        {
            ["model"] = "local-model",
            ["messages"] = messages.DeepClone(),
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
            ["stream"] = false,
            ["timings_per_token"] = true,
            ["response_format"] = new JsonObject { ["type"] = "json_object" }
        };

        try
        {
            return await SendCompletionAsync(request, cancellationToken);
        }
        catch (InvalidOperationException error) when (IsJsonFormatUnsupported(error.Message))
        {
            request.Remove("response_format");
            DiagnosticLog.TryWrite(
                "CoderMesh",
                "Der Worker-Server unterstützt keine erzwungene JSON-Ausgabe; " +
                "Worker nutzen den JSON-Prompt als Rückfall.");
            return await SendCompletionAsync(request, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _process.Dispose();
        }
    }

    private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process.HasExited)
                throw new InvalidOperationException(
                    $"Der parallele Sub-Agent-Modellserver wurde mit Exitcode {_process.ExitCode} beendet." +
                    GetErrorDetails());

            using var request = new HttpRequestMessage(HttpMethod.Get, _healthEndpoint);
            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                using var response = await Http.SendAsync(request, attemptTimeout.Token);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (
                !cancellationToken.IsCancellationRequested && attemptTimeout.IsCancellationRequested)
            {
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException(
            $"Der parallele Sub-Agent-Modellserver wurde nicht innerhalb von drei Minuten bereit." +
            GetErrorDetails());
    }

    private string GetErrorDetails()
    {
        lock (_errorLock)
        {
            var details = _errorLog.ToString().Trim();
            return details.Length == 0 ? "" : $"{Environment.NewLine}{details}";
        }
    }

    private async Task<CoderWorkerCompletion> SendCompletionAsync(
        JsonObject request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await Http.PostAsync(
            _chatEndpoint,
            new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"),
            cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Sub-Agent-Modellfehler (HTTP {(int)response.StatusCode}): {payload}{GetErrorDetails()}");

        try
        {
            var result = JsonNode.Parse(payload) as JsonObject
                ?? throw new JsonException("Die Antwort war kein JSON-Objekt.");
            var content = result["choices"]?[0]?["message"]?["content"]?.GetValue<string>()
                ?? throw new JsonException("Das Sub-Agent-Modell hat keinen Antworttext geliefert.");
            stopwatch.Stop();
            return new CoderWorkerCompletion(
                content,
                GenerationMetrics.FromResponse(result, content, stopwatch.Elapsed));
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException(
                $"Das Sub-Agent-Modell hat keine gültige Chat-Antwort geliefert: {error.Message}{GetErrorDetails()}");
        }
    }

    private static void AddArgument(ProcessStartInfo startInfo, string name, string value)
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    private static bool IsJsonFormatUnsupported(string message) =>
        message.Contains("HTTP 400", StringComparison.OrdinalIgnoreCase)
        && (message.Contains("response_format", StringComparison.OrdinalIgnoreCase)
            || message.Contains("json_object", StringComparison.OrdinalIgnoreCase));
}
