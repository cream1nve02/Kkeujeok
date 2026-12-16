using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

// NAudio 3 는 새 Builder API 를 권하지만, 기존 WasapiCapture/WasapiOut 도 그대로 동작한다.
#pragma warning disable CS0618

namespace Kkeujeok.Audio;

/// <summary>
/// 마이크 + PC 소리(스피커로 나가는 소리)를 동시에 녹음한다.
///   - 녹음 중: 각각 원래 포맷 그대로(16비트로만 줄여서) mic.wav / system.wav 에 쓴다.
///   - 끝낸 뒤: 둘을 모노 16kHz 로 바꿔 섞어 audio.wav 하나로 만든다 (Whisper 입력 포맷).
/// 둘 중 하나가 없거나 실패해도 나머지 하나로 계속한다.
/// </summary>
internal sealed class MeetingRecorder : IDisposable
{
    public const int TargetSampleRate = 16000;

    private readonly string _folder;
    private readonly List<Source> _sources = new();
    private WasapiOut _silencePlayer;

    public MeetingRecorder(string folder) => _folder = folder;

    /// <summary>녹음 중인 장치 설명 (예: "마이크 + PC 소리").</summary>
    public string SourceDescription { get; private set; } = "";

    /// <summary>최근 소리 크기 0~1 (UI 레벨 표시용, 읽으면 0으로 초기화).</summary>
    public float TakePeak()
    {
        float peak = 0;
        foreach (var s in _sources) peak = Math.Max(peak, s.TakePeak());
        return Math.Min(1f, peak);
    }

    /// <summary>이보다 작으면 꺼진 마이크로 본다 (켜진 마이크는 조용한 방에서도 잡음이 이보다 크다).</summary>
    private const float DeadPeak = 0.0001f;
    /// <summary>이보다 작으면 말소리가 아니라 방 잡음으로 본다.</summary>
    private const float SpeechPeak = 0.015f;

    private static readonly TimeSpan DeadAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(60);

    /// <summary>마이크에 소리가 안 들어오는 것 같으면 안내 문구, 괜찮으면 null.</summary>
    public string MicProblem()
    {
        var mic = _sources.FirstOrDefault(s => s.Capture is not WasapiLoopbackCapture);
        if (mic == null) return "마이크를 열지 못해 PC 소리만 녹음 중";
        if (mic.SilentFor(DeadPeak) >= DeadAfter) return "마이크 소리가 안 들어옵니다. 음소거를 확인하세요";

        // 화상회의에서 듣고만 있을 때는 마이크가 조용한 게 정상 → PC 소리까지 조용할 때만
        if (_sources.All(s => s.SilentFor(SpeechPeak) >= QuietAfter)) return "말소리가 너무 작습니다. 마이크를 가까이 두세요";
        return null;
    }

    /// <summary>녹음 시작. 장치를 하나도 열 수 없으면 예외.</summary>
    public void Start()
    {
        Directory.CreateDirectory(_folder);
        var errors = new List<string>();

        TryAdd(() => new WasapiCapture(), "mic.wav", "마이크", errors);
        TryAdd(() => new WasapiLoopbackCapture(), "system.wav", "PC 소리", errors);

        if (_sources.Count == 0)
            throw new InvalidOperationException("녹음할 장치를 열 수 없습니다.\n" + string.Join("\n", errors));

        // 루프백은 아무 소리도 안 나갈 때 데이터가 끊긴다 → 무음을 계속 틀어 시간축을 유지
        var loopback = _sources.FirstOrDefault(s => s.Capture is WasapiLoopbackCapture);
        if (loopback != null)
        {
            try
            {
                _silencePlayer = new WasapiOut(AudioClientShareMode.Shared, 100);
                _silencePlayer.Init(new SilenceProvider(loopback.Capture.WaveFormat));
                _silencePlayer.Play();
            }
            catch { _silencePlayer?.Dispose(); _silencePlayer = null; } // 없어도 녹음은 된다
        }

        foreach (var s in _sources) s.Capture.StartRecording();
        SourceDescription = string.Join(" + ", _sources.Select(s => s.Label));
    }

    private void TryAdd(Func<WasapiCapture> create, string fileName, string label, List<string> errors)
    {
        try
        {
            var capture = create();
            _sources.Add(new Source(capture, Path.Combine(_folder, fileName), label));
        }
        catch (Exception ex)
        {
            errors.Add($"{label}: {ex.Message}");
        }
    }

    /// <summary>녹음을 멈추고 파일을 닫는다.</summary>
    public async Task StopAsync()
    {
        await Task.WhenAll(_sources.Select(s => s.StopAsync()));
        _silencePlayer?.Stop();
    }

    /// <summary>mic.wav + system.wav → audio.wav (16kHz 모노 16비트). 원본은 지운다.</summary>
    public static void MixToFile(string folder, string outputPath)
    {
        var raw = new[] { "mic.wav", "system.wav" }
            .Select(f => Path.Combine(folder, f))
            .Where(f => File.Exists(f) && new FileInfo(f).Length > 1024)
            .ToList();
        if (raw.Count == 0) throw new InvalidOperationException("녹음된 소리가 없습니다.");

        // 다 섞은 뒤에 제 이름으로 바꾼다: 도중에 꺼져도 덜 만든 파일을 완성본으로 잘못 쓰지 않게 (원본도 그대로 남음)
        string partPath = outputPath + ".part";
        var readers = raw.Select(f => new AudioFileReader(f)).ToList();
        try
        {
            var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(TargetSampleRate, 1));
            foreach (var reader in readers)
            {
                ISampleProvider mono = new DownmixToMono(reader);
                if (mono.WaveFormat.SampleRate != TargetSampleRate)
                    mono = new WdlResamplingSampleProvider(mono, TargetSampleRate);
                mixer.AddMixerInput(mono);
            }
            WaveFileWriter.CreateWaveFile16(partPath, mixer);
        }
        finally
        {
            foreach (var r in readers) r.Dispose();
        }
        File.Move(partPath, outputPath, overwrite: true);

        foreach (var f in raw)
        {
            try { File.Delete(f); } catch { /* 지우지 못해도 회의록에는 지장 없음 */ }
        }
    }

    /// <summary>WAV 에 들어 있는 소리 길이. 없거나 깨진 파일(만들다 꺼져서 머리말 길이가 0 등)이면 0.</summary>
    public static TimeSpan LengthOf(string wavPath)
    {
        try
        {
            using var reader = new WaveFileReader(wavPath);
            return reader.TotalTime;
        }
        catch { return TimeSpan.Zero; }
    }

    public void Dispose()
    {
        foreach (var s in _sources) s.Dispose();
        _silencePlayer?.Dispose();
    }

    // ───────────────────────── 장치 하나 ─────────────────────────

    /// <summary>캡처 장치 하나와 그 출력 파일. float 샘플은 16비트로 줄여 디스크 사용량을 반으로.</summary>
    private sealed class Source : IDisposable
    {
        private readonly WaveFileWriter _writer;
        private readonly bool _isFloat;
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[] _convertBuffer = Array.Empty<byte>();
        private float _peak;
        private long _lastSpeech = Environment.TickCount64;
        private long _lastSignal = Environment.TickCount64;

        public Source(WasapiCapture capture, string path, string label)
        {
            Capture = capture;
            Label = label;
            var format = capture.WaveFormat;
            _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                       || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);
            var fileFormat = _isFloat ? new WaveFormat(format.SampleRate, 16, format.Channels) : format;
            _writer = new WaveFileWriter(path, fileFormat);

            capture.DataAvailable += OnData;
            capture.RecordingStopped += (_, _) =>
            {
                _writer.Dispose(); // WAV 헤더 길이 확정
                _stopped.TrySetResult();
            };
        }

        public WasapiCapture Capture { get; }
        public string Label { get; }

        public float TakePeak() => Interlocked.Exchange(ref _peak, 0f);

        /// <summary>threshold 를 넘는 소리가 마지막으로 들어온 뒤 지난 시간 (장치가 끊겨 데이터가 안 와도 늘어난다).</summary>
        public TimeSpan SilentFor(float threshold) =>
            TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref threshold >= SpeechPeak ? ref _lastSpeech : ref _lastSignal));

        private void Heard(float peak)
        {
            if (peak > _peak) _peak = peak;
            if (peak > DeadPeak) Interlocked.Exchange(ref _lastSignal, Environment.TickCount64);
            if (peak > SpeechPeak) Interlocked.Exchange(ref _lastSpeech, Environment.TickCount64);
        }

        private void OnData(object sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded == 0) return;
            if (!_isFloat)
            {
                _writer.Write(e.Buffer, 0, e.BytesRecorded);
                Heard(Capture.WaveFormat.BitsPerSample == 16 ? Peak16(e.Buffer, e.BytesRecorded) : 1f); // 다른 포맷은 재지 않는다
                return;
            }

            int samples = e.BytesRecorded / 4;
            if (_convertBuffer.Length < samples * 2) _convertBuffer = new byte[samples * 2];
            float peak = 0;
            for (int i = 0; i < samples; i++)
            {
                float v = BitConverter.ToSingle(e.Buffer, i * 4);
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                short s = (short)(Math.Clamp(v, -1f, 1f) * short.MaxValue);
                _convertBuffer[i * 2] = (byte)s;
                _convertBuffer[i * 2 + 1] = (byte)(s >> 8);
            }
            _writer.Write(_convertBuffer, 0, samples * 2);
            Heard(peak);
        }

        private static float Peak16(byte[] buffer, int bytes)
        {
            int peak = 0;
            for (int i = 0; i + 1 < bytes; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(buffer, i)));
            return peak / 32768f;
        }

        public Task StopAsync()
        {
            try { Capture.StopRecording(); }
            catch { _writer.Dispose(); _stopped.TrySetResult(); }
            return _stopped.Task;
        }

        public void Dispose()
        {
            Capture.Dispose();
            _writer.Dispose();
        }
    }

    /// <summary>채널 수와 상관없이 평균을 내 모노로.</summary>
    private sealed class DownmixToMono : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _channels;
        private float[] _buffer = Array.Empty<float>();

        public DownmixToMono(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            if (_channels == 1) return _source.Read(buffer);

            int needed = buffer.Length * _channels;
            if (_buffer.Length < needed) _buffer = new float[needed];
            int read = _source.Read(_buffer.AsSpan(0, needed));
            int frames = read / _channels;
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                for (int c = 0; c < _channels; c++) sum += _buffer[f * _channels + c];
                buffer[f] = sum / _channels;
            }
            return frames;
        }
    }
}
