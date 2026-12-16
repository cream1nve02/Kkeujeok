using System.Text;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace Kkeujeok.Transcription;

/// <summary>
/// 이 노트북에서 Whisper(large-v3-turbo, q5_0 양자화)로 받아쓰기.
/// 그래픽카드(Vulkan)로 돌리고, 쓸 수 없으면 CPU 로 한다.
/// 음성은 밖으로 나가지 않는다. 모델은 처음 한 번 Hugging Face 에서 내려받아 models 폴더에 둔다.
/// </summary>
internal sealed class WhisperTranscriber
{
    private const GgmlType ModelType = GgmlType.LargeV3Turbo;
    private const QuantizationType Quantization = QuantizationType.Q5_0;

    /// <summary>안내용 대략 크기.</summary>
    public const string ApproxModelSize = "약 550MB";

    private readonly string _modelPath;

    public WhisperTranscriber(string dataDir)
    {
        _modelPath = Path.Combine(dataDir, "models", "ggml-large-v3-turbo-q5_0.bin");
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    public bool ModelExists => File.Exists(_modelPath);

    /// <summary>모델이 없으면 내려받는다. progress: 받은 MB.</summary>
    public async Task EnsureModelAsync(IProgress<string> progress, CancellationToken ct)
    {
        if (ModelExists) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_modelPath));
        string partPath = _modelPath + ".part";

        using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ModelType, Quantization, ct))
        using (var target = File.Create(partPath))
        {
            var buffer = new byte[1 << 20];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                progress.Report($"음성인식 모델 받는 중 {total / (1024 * 1024)}MB");
            }
        }
        File.Move(partPath, _modelPath, overwrite: true);
    }

    /// <summary>16kHz 모노 WAV → "[hh:mm:ss] 문장" 줄들. progress: 진행률 %.</summary>
    public async Task<string> TranscribeAsync(string wavPath, IProgress<int> progress, CancellationToken ct)
    {
        try
        {
            return await TranscribeAsync(wavPath, useGpu: true, progress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan)
        {
            // 그래픽 메모리 부족 등: 느려도 CPU 로 끝까지
            return await TranscribeAsync(wavPath, useGpu: false, progress, ct);
        }
    }

    private async Task<string> TranscribeAsync(string wavPath, bool useGpu, IProgress<int> progress, CancellationToken ct)
    {
        using var factory = WhisperFactory.FromPath(_modelPath, new WhisperFactoryOptions { UseGpu = useGpu });
        await using var processor = factory.CreateBuilder()
            .WithLanguage("ko")
            .WithProgressHandler(p => progress.Report(p))
            .Build();

        var sb = new StringBuilder();
        await using var audio = File.OpenRead(wavPath);
        await foreach (var segment in processor.ProcessAsync(audio, ct))
        {
            string text = segment.Text.Trim();
            if (text.Length == 0) continue;
            sb.AppendLine($"[{segment.Start:hh\\:mm\\:ss}] {text}");
        }
        return sb.ToString();
    }
}
