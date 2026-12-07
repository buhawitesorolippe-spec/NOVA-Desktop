using System.Globalization;
using System.Speech.Recognition;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using Vosk;

namespace Nova.Desktop;

internal sealed record SpeechRecognitionResult(
    string Text,
    bool HasLowConfidenceSpeech,
    double? Confidence = null);

internal static class SpeechRecognitionService
{
    private const int VoskSampleRate = 16_000;
    private const int AudioBufferBytes = 32 * 1024;

    public static async Task<SpeechRecognitionResult> RecognizeWaveAsync(
        Stream waveStream,
        string cultureName,
        double minimumConfidence,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        if (!waveStream.CanRead || !waveStream.CanSeek)
            throw new ArgumentException(
                "Die Spracherkennung benötigt einen lesbaren, durchsuchbaren WAV-Stream.",
                nameof(waveStream));
        cancellationToken.ThrowIfCancellationRequested();

        var culture = CultureInfo.GetCultureInfo(cultureName);
        var confidenceThreshold = Math.Clamp(minimumConfidence, 0, 1);
        if (culture.TwoLetterISOLanguageName.Equals("de", StringComparison.OrdinalIgnoreCase))
        {
            var modelPath = await VoskAudioTranscriber.EnsureModelInstalledAsync(
                progress ?? new Progress<string>(_ => { }), cancellationToken);
            return await Task.Run(
                () => RecognizeWithVosk(
                    waveStream, modelPath, confidenceThreshold, cancellationToken),
                cancellationToken);
        }

        return await RecognizeWithSystemSpeechAsync(
            waveStream, culture, confidenceThreshold, cancellationToken);
    }

    private static SpeechRecognitionResult RecognizeWithVosk(
        Stream waveStream,
        string modelPath,
        double minimumConfidence,
        CancellationToken cancellationToken)
    {
        waveStream.Position = 0;
        using var reader = new WaveFileReader(waveStream);
        if (reader.WaveFormat.Encoding != WaveFormatEncoding.Pcm
            || reader.WaveFormat.SampleRate != VoskSampleRate
            || reader.WaveFormat.Channels != 1
            || reader.WaveFormat.BitsPerSample != 16)
            throw new InvalidDataException(
                "Das Diktat liegt nicht im erforderlichen 16-kHz-Mono-PCM-Format vor.");

        using var model = new Model(modelPath);
        using var recognizer = new VoskRecognizer(model, VoskSampleRate);
        recognizer.SetWords(true);
        var transcript = new StringBuilder();
        var confidenceTotal = 0d;
        var confidenceCount = 0;
        var hasLowConfidenceSpeech = false;
        var sampleCount = 0;
        var peakAmplitude = 0d;
        var sumSquares = 0d;
        var buffer = new byte[AudioBufferBytes];
        int bytesRead;
        while ((bytesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var offset = 0; offset + 1 < bytesRead; offset += sizeof(short))
            {
                var sample = BitConverter.ToInt16(buffer, offset) / 32768d;
                peakAmplitude = Math.Max(peakAmplitude, Math.Abs(sample));
                sumSquares += sample * sample;
                sampleCount++;
            }
            if (recognizer.AcceptWaveform(buffer, bytesRead))
                AppendVoskResult(
                    transcript, recognizer.Result(), minimumConfidence,
                    ref confidenceTotal, ref confidenceCount, ref hasLowConfidenceSpeech);
        }

        cancellationToken.ThrowIfCancellationRequested();
        AppendVoskResult(
            transcript, recognizer.FinalResult(), minimumConfidence,
            ref confidenceTotal, ref confidenceCount, ref hasLowConfidenceSpeech);
        var averageConfidence = confidenceCount == 0
            ? (double?)null
            : confidenceTotal / confidenceCount;
        if (averageConfidence is { } confidence && confidence < minimumConfidence)
            hasLowConfidenceSpeech = true;

        var rmsAmplitude = sampleCount == 0 ? 0 : Math.Sqrt(sumSquares / sampleCount);
        var transcriptText = transcript.ToString().Trim();
        DiagnosticLog.TryWrite(
            "SpeechRecognition",
            $"Engine=Vosk, Samples={sampleCount}, DurationSeconds={(sampleCount / (double)VoskSampleRate).ToString("F2", CultureInfo.InvariantCulture)}, " +
            $"Peak={peakAmplitude.ToString("F4", CultureInfo.InvariantCulture)}, " +
            $"RMS={rmsAmplitude.ToString("F4", CultureInfo.InvariantCulture)}, " +
            $"Words={confidenceCount}, MeanConfidence={averageConfidence?.ToString("F3", CultureInfo.InvariantCulture) ?? "n/a"}, " +
            $"LowConfidence={hasLowConfidenceSpeech}, OutputCharacters={transcriptText.Length}.");

        return new SpeechRecognitionResult(
            transcriptText,
            hasLowConfidenceSpeech,
            averageConfidence);
    }

    private static void AppendVoskResult(
        StringBuilder transcript,
        string resultJson,
        double minimumConfidence,
        ref double confidenceTotal,
        ref int confidenceCount,
        ref bool hasLowConfidenceSpeech)
    {
        using var document = JsonDocument.Parse(resultJson);
        var root = document.RootElement;
        if (root.TryGetProperty("text", out var textElement)
            && textElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(textElement.GetString()))
        {
            if (transcript.Length > 0)
                transcript.Append(' ');
            transcript.Append(textElement.GetString()!.Trim());
        }

        if (!root.TryGetProperty("result", out var words)
            || words.ValueKind != JsonValueKind.Array)
            return;

        var segmentConfidence = new List<double>();
        foreach (var word in words.EnumerateArray())
        {
            if (!word.TryGetProperty("conf", out var confidenceElement)
                || !confidenceElement.TryGetDouble(out var confidence))
                continue;
            segmentConfidence.Add(confidence);
            confidenceTotal += confidence;
            confidenceCount++;
        }
        if (segmentConfidence.Count > 0
            && segmentConfidence.Average() < minimumConfidence)
            hasLowConfidenceSpeech = true;
    }

    private static Task<SpeechRecognitionResult> RecognizeWithSystemSpeechAsync(
        Stream waveStream,
        CultureInfo culture,
        double minimumConfidence,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        waveStream.Position = 0;

        var recognizedText = new StringBuilder();
        var lowConfidenceSpeech = false;
        var completion = new TaskCompletionSource<SpeechRecognitionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SpeechRecognitionEngine? recognizer = null;
        CancellationTokenRegistration cancellationRegistration = default;
        try
        {
            var speechRecognizer = new SpeechRecognitionEngine(culture);
            recognizer = speechRecognizer;
            speechRecognizer.LoadGrammar(new DictationGrammar());
            speechRecognizer.SetInputToWaveStream(waveStream);
            speechRecognizer.SpeechRecognized += (_, args) =>
            {
                if (string.IsNullOrWhiteSpace(args.Result.Text))
                    return;
                if (args.Result.Confidence < minimumConfidence)
                    lowConfidenceSpeech = true;
                if (recognizedText.Length > 0)
                    recognizedText.Append(' ');
                recognizedText.Append(args.Result.Text.Trim());
            };
            speechRecognizer.RecognizeCompleted += (_, args) =>
            {
                cancellationRegistration.Dispose();
                speechRecognizer.Dispose();
                if (args.Error is not null)
                    completion.TrySetException(args.Error);
                else if (args.Cancelled)
                    completion.TrySetCanceled(cancellationToken);
                else
                    completion.TrySetResult(new SpeechRecognitionResult(
                        recognizedText.ToString(), lowConfidenceSpeech));
            };
            cancellationRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    speechRecognizer.RecognizeAsyncCancel();
                }
                catch (InvalidOperationException)
                {
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
            speechRecognizer.RecognizeAsync(RecognizeMode.Multiple);
            return completion.Task;
        }
        catch
        {
            cancellationRegistration.Dispose();
            recognizer?.Dispose();
            throw;
        }
    }
}
