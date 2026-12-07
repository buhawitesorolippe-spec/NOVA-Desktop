using System.Text;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Nova.Desktop;

internal sealed class MicrophoneCaptureSession : IDisposable
{
    private const int MaximumRecordingBytes = 32 * 1024 * 1024;

    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly Pcm16kMonoConverter _converter;
    private readonly MemoryStream _recordedPcm = new();
    private readonly object _recordingLock = new();
    private readonly TaskCompletionSource<Exception?> _recordingStopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _recordingLimitExceeded;
    private bool _started;

    public MicrophoneCaptureSession(string deviceId, int volume)
    {
        using var enumerator = new MMDeviceEnumerator();
        _device = enumerator.GetDevice(deviceId);
        _capture = new WasapiCapture(_device);
        _converter = new Pcm16kMonoConverter(_capture.WaveFormat, volume);
        _capture.DataAvailable += Capture_DataAvailable;
        _capture.RecordingStopped += Capture_RecordingStopped;
    }

    public void Start()
    {
        _capture.StartRecording();
        _started = true;
    }

    public void Stop()
    {
        if (_capture.CaptureState != CaptureState.Stopped)
            _capture.StopRecording();
    }

    public async Task<MemoryStream> StopAndGetWaveAsync(CancellationToken cancellationToken)
    {
        if (!_started)
            throw new InvalidOperationException("Die Mikrofonaufnahme wurde nicht gestartet.");
        Stop();
        var stopError = await _recordingStopped.Task.WaitAsync(
            TimeSpan.FromSeconds(10), cancellationToken);
        if (stopError is not null)
            throw new IOException("Die Mikrofonaufnahme wurde unerwartet beendet.", stopError);

        byte[] pcm;
        lock (_recordingLock)
        {
            if (_recordingLimitExceeded)
                throw new InvalidDataException("Das Diktat war zu lang. Die maximale Aufnahmedauer wurde überschritten.");
            pcm = _recordedPcm.ToArray();
        }
        if (pcm.Length == 0)
            throw new InvalidDataException("Das Mikrofon hat keine Audiodaten geliefert.");

        return CreateWaveStream(pcm);
    }

    public void Dispose()
    {
        Stop();
        if (_started)
            _recordingStopped.Task.Wait(TimeSpan.FromSeconds(2));
        _capture.DataAvailable -= Capture_DataAvailable;
        _capture.RecordingStopped -= Capture_RecordingStopped;
        _capture.Dispose();
        lock (_recordingLock)
            _recordedPcm.Dispose();
        _device.Dispose();
    }

    private void Capture_DataAvailable(object? sender, WaveInEventArgs args)
    {
        var converted = _converter.Convert(args.Buffer, args.BytesRecorded);
        if (converted.Length == 0)
            return;

        lock (_recordingLock)
        {
            if (_recordedPcm.Length + converted.Length > MaximumRecordingBytes)
            {
                _recordingLimitExceeded = true;
                return;
            }
            _recordedPcm.Write(converted);
        }
    }

    private void Capture_RecordingStopped(object? sender, StoppedEventArgs args) =>
        _recordingStopped.TrySetResult(args.Exception);

    private static MemoryStream CreateWaveStream(byte[] pcm)
    {
        var stream = new MemoryStream(checked(44 + pcm.Length));
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(checked(36 + pcm.Length));
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16_000);
            writer.Write(32_000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(pcm.Length);
            writer.Write(pcm);
        }
        stream.Position = 0;
        return stream;
    }

    private sealed class Pcm16kMonoConverter
    {
        private const int OutputRate = 16000;
        private readonly WaveFormat _format;
        private readonly int _volume;
        private readonly int _frameBytes;
        private readonly int _bytesPerSample;
        private readonly bool _isFloat;
        private readonly double _sourceStep;
        private double _sourcePosition;
        private double _previousSample;
        private long _frameIndex;
        private bool _hasPrevious;

        public Pcm16kMonoConverter(WaveFormat format, int volume)
        {
            if (format.Channels < 1 || format.SampleRate < OutputRate
                || format.BitsPerSample is not (8 or 16 or 24 or 32))
                throw new NotSupportedException(
                    $"Das Mikrofonformat {format} kann nicht in Spracherkennung umgewandelt werden.");
            _format = format;
            _volume = Math.Clamp(volume, 0, 200);
            _bytesPerSample = format.BitsPerSample / 8;
            _frameBytes = _bytesPerSample * format.Channels;
            _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                || format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32;
            _sourceStep = (double)format.SampleRate / OutputRate;
        }

        public byte[] Convert(byte[] input, int byteCount)
        {
            var output = new List<byte>(byteCount);
            var frames = byteCount / _frameBytes;
            for (var frame = 0; frame < frames; frame++)
            {
                var frameOffset = frame * _frameBytes;
                var monoSample = 0d;
                for (var channel = 0; channel < _format.Channels; channel++)
                    monoSample += ReadSample(input, frameOffset + channel * _bytesPerSample);
                monoSample = Math.Clamp(monoSample / _format.Channels, -1d, 1d);

                if (!_hasPrevious)
                {
                    _previousSample = monoSample;
                    _hasPrevious = true;
                    WriteSample(output, monoSample);
                    _sourcePosition += _sourceStep;
                    _frameIndex++;
                    continue;
                }

                while (_sourcePosition <= _frameIndex)
                {
                    var fraction = _sourcePosition - (_frameIndex - 1);
                    WriteSample(output, _previousSample + (monoSample - _previousSample) * fraction);
                    _sourcePosition += _sourceStep;
                }
                _previousSample = monoSample;
                _frameIndex++;
            }
            return output.ToArray();
        }

        private double ReadSample(byte[] data, int offset)
        {
            if (_isFloat)
                return Math.Clamp(BitConverter.ToSingle(data, offset), -1f, 1f);
            return _format.BitsPerSample switch
            {
                8 => (data[offset] - 128) / 128d,
                16 => BitConverter.ToInt16(data, offset) / 32768d,
                24 => ReadInt24(data, offset) / 8388608d,
                32 => BitConverter.ToInt32(data, offset) / 2147483648d,
                _ => throw new NotSupportedException("Nicht unterstützte Mikrofon-Bittiefe.")
            };
        }

        private void WriteSample(List<byte> output, double sample)
        {
            var value = (short)Math.Clamp(
                Math.Round(sample * _volume / 100d * short.MaxValue),
                short.MinValue,
                short.MaxValue);
            output.Add((byte)(value & 0xff));
            output.Add((byte)((value >> 8) & 0xff));
        }

        private static int ReadInt24(byte[] data, int offset)
        {
            var value = data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16;
            return (value & 0x800000) != 0 ? value | unchecked((int)0xff000000) : value;
        }
    }

}
