using System.Text.Json;
using Kkeujeok.Audio;
using Kkeujeok.Model;
using Kkeujeok.Transcription;

namespace Kkeujeok.Ai;

/// <summary>
/// 녹음이 끝난 회의를 차례로 처리한다: 소리 섞기 → 받아쓰기(Whisper) → 회의록(Claude).
/// UI 스레드에서 만들고 UI 스레드에서 부른다. 무거운 일은 Task.Run 으로 넘기고,
/// 상태 변경/진행률은 UI 스레드에서 Changed 이벤트로 알린다.
/// 각 단계 결과를 파일로 남기므로, 중간에 꺼져도 다음 실행 때 남은 단계부터 이어서 한다.
/// </summary>
internal sealed class MeetingPipeline
{
    public const string AudioFile = "audio.wav";
    public const string TranscriptFile = "transcript.txt";
    public const string NotesJsonFile = "notes.json";
    public const string NotesMarkdownFile = "notes.md";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _meetingsDir;
    private readonly Queue<Meeting> _queue = new();
    private readonly Dictionary<string, string> _progress = new();
    private bool _running;

    public MeetingPipeline(string dataDir)
    {
        _meetingsDir = Path.Combine(dataDir, "meetings");
        Transcriber = new WhisperTranscriber(dataDir);
    }

    public WhisperTranscriber Transcriber { get; }

    /// <summary>회의 상태나 진행률이 바뀜 (UI 스레드).</summary>
    public event Action<Meeting> Changed;

    public string FolderOf(Meeting m) => Path.Combine(_meetingsDir, m.Id);
    public string PathOf(Meeting m, string file) => Path.Combine(FolderOf(m), file);

    /// <summary>처리 중일 때 보여줄 진행 문구 (없으면 null).</summary>
    public string ProgressOf(Meeting m) => _progress.GetValueOrDefault(m.Id);

    public bool IsQueued(Meeting m) => _queue.Contains(m) || _progress.ContainsKey(m.Id);

    public MeetingNotes LoadNotes(Meeting m)
    {
        string path = PathOf(m, NotesJsonFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<MeetingNotes>(File.ReadAllText(path)) : null;
    }

    /// <summary>처리 대기열에 넣는다. resummarize 면 받아쓰기는 두고 회의록만 다시.</summary>
    public void Enqueue(Meeting m, bool resummarize = false)
    {
        if (IsQueued(m)) return;
        if (resummarize) TryDelete(PathOf(m, NotesJsonFile));
        m.Status = File.Exists(PathOf(m, TranscriptFile)) ? MeetingStatus.Summarizing : MeetingStatus.Transcribing;
        m.Error = "";
        _queue.Enqueue(m);
        Changed?.Invoke(m);
        if (!_running) _ = RunAsync();
    }

    private async Task RunAsync()
    {
        _running = true;
        try
        {
            while (_queue.Count > 0)
                await ProcessAsync(_queue.Dequeue());
        }
        finally
        {
            _running = false;
        }
    }

    private async Task ProcessAsync(Meeting m)
    {
        var stage = MeetingStatus.Transcribing;
        void Report(string text) { _progress[m.Id] = text; Changed?.Invoke(m); }

        try
        {
            string transcriptPath = PathOf(m, TranscriptFile);
            if (!File.Exists(transcriptPath))
            {
                SetStatus(m, MeetingStatus.Transcribing);
                string audioPath = PathOf(m, AudioFile);
                if (MeetingRecorder.LengthOf(audioPath) == TimeSpan.Zero) // 없거나, 만들다 꺼져서 깨진 파일 → 원본에서 다시
                {
                    Report("소리 정리 중…");
                    await Task.Run(() => MeetingRecorder.MixToFile(FolderOf(m), audioPath));
                }

                // 소리가 거의 없는 파일을 Whisper 에 넣으면 앱이 통째로 튕길 수 있다
                if (MeetingRecorder.LengthOf(audioPath) < TimeSpan.FromSeconds(1))
                    throw new InvalidOperationException("녹음이 1초도 안 돼 받아쓸 수 없습니다.");

                await Transcriber.EnsureModelAsync(new Progress<string>(Report), CancellationToken.None);

                Report("받아쓰는 중…");
                var percent = new Progress<int>(p => Report($"받아쓰는 중 {p}%"));
                string text = await Task.Run(() => Transcriber.TranscribeAsync(audioPath, percent, CancellationToken.None));
                await File.WriteAllTextAsync(transcriptPath, text);
            }

            stage = MeetingStatus.Summarizing;
            if (!File.Exists(PathOf(m, NotesJsonFile)))
            {
                SetStatus(m, MeetingStatus.Summarizing);
                Report("회의록 정리 중… (Claude)");
                string transcript = await File.ReadAllTextAsync(transcriptPath);
                if (string.IsNullOrWhiteSpace(transcript))
                    throw new InvalidOperationException("알아들은 말이 없습니다. 마이크 소리가 들어갔는지 확인해 주세요.");

                var notes = await Task.Run(() => MeetingSummarizer.SummarizeAsync(transcript, m, CancellationToken.None));
                await File.WriteAllTextAsync(PathOf(m, NotesJsonFile), JsonSerializer.Serialize(notes, JsonOptions));
                await File.WriteAllTextAsync(PathOf(m, NotesMarkdownFile), notes.ToMarkdown(m));
                m.Title = notes.Title ?? "";
            }

            m.Error = "";
            SetStatus(m, MeetingStatus.Done);
        }
        catch (Exception ex)
        {
            m.FailedAt = stage;
            m.Error = stage == MeetingStatus.Summarizing ? MeetingSummarizer.Explain(ex) : ex.Message;
            SetStatus(m, MeetingStatus.Failed);
        }
        finally
        {
            _progress.Remove(m.Id);
            Changed?.Invoke(m);
        }
    }

    private void SetStatus(Meeting m, MeetingStatus status)
    {
        m.Status = status;
        Changed?.Invoke(m);
    }

    /// <summary>회의 폴더를 휴지통으로.</summary>
    public void DeleteFiles(Meeting m)
    {
        string folder = FolderOf(m);
        if (!Directory.Exists(folder)) return;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* 없으면 그만 */ }
    }
}
