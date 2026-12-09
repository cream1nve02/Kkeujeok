using System.Text.Json.Serialization;

namespace Kkeujeok.Model;

/// <summary>회의록 하나가 지금 어느 단계인지.</summary>
public enum MeetingStatus
{
    Recording,     // 녹음 중
    Transcribing,  // 음성 → 글자 (Whisper, 이 노트북에서)
    Summarizing,   // 글자 → 회의록 (Claude API)
    Done,
    Failed,
}

/// <summary>
/// 녹음 한 번 = 회의 하나. 큰 데이터(음성, 받아쓰기, 회의록)는 data.json 이 아니라
/// %APPDATA%\Kkeujeok\meetings\{Id}\ 폴더에 따로 둔다.
/// </summary>
public sealed class Meeting
{
    /// <summary>폴더 이름으로도 쓰는 ID (yyyyMMdd-HHmmss).</summary>
    public string Id { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public int DurationSec { get; set; }

    /// <summary>요약이 지어준 제목. 요약 전에는 빈 문자열.</summary>
    public string Title { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MeetingStatus Status { get; set; } = MeetingStatus.Recording;

    /// <summary>실패했을 때 사용자에게 보여줄 이유.</summary>
    public string Error { get; set; } = "";

    /// <summary>실패한 단계 (다시 시도할 때 여기서부터).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MeetingStatus FailedAt { get; set; } = MeetingStatus.Transcribing;

    /// <summary>할 일 목록으로 보낸 실행 항목 수 (중복 전송 방지 표시용).</summary>
    public int ActionItemsSent { get; set; }

    [JsonIgnore]
    public string DisplayTitle => Title.Length > 0 ? Title : $"{StartedAt:M'/'d HH:mm} 회의";

    [JsonIgnore]
    public string DurationText => DurationSec >= 3600
        ? $"{DurationSec / 3600}:{DurationSec % 3600 / 60:00}:{DurationSec % 60:00}"
        : $"{DurationSec / 60}:{DurationSec % 60:00}";
}

/// <summary>Claude 가 돌려주는 회의록 (구조화 출력 스키마와 1:1).</summary>
public sealed class MeetingNotes
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";
    [JsonPropertyName("decisions")] public List<string> Decisions { get; set; } = new();
    [JsonPropertyName("action_items")] public List<ActionItem> ActionItems { get; set; } = new();
    [JsonPropertyName("topics")] public List<Topic> Topics { get; set; } = new();
    [JsonPropertyName("open_questions")] public List<string> OpenQuestions { get; set; } = new();

    public sealed class ActionItem
    {
        [JsonPropertyName("task")] public string Task { get; set; } = "";
        [JsonPropertyName("owner")] public string Owner { get; set; } = "";
        /// <summary>YYYY-MM-DD 또는 빈 문자열.</summary>
        [JsonPropertyName("due")] public string Due { get; set; } = "";

        public DateTime? DueDate => DateTime.TryParseExact(Due, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }

    public sealed class Topic
    {
        [JsonPropertyName("heading")] public string Heading { get; set; } = "";
        [JsonPropertyName("points")] public List<string> Points { get; set; } = new();
    }

    /// <summary>복사/저장용 마크다운 (노션 등에 그대로 붙여넣기 좋게).</summary>
    public string ToMarkdown(Meeting meeting)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# {(Title.Length > 0 ? Title : meeting.DisplayTitle)}");
        sb.AppendLine($"{meeting.StartedAt:yyyy-MM-dd HH:mm} · {meeting.DurationText}");
        sb.AppendLine();
        sb.AppendLine("## 요약");
        sb.AppendLine(Summary);
        AppendList(sb, "결정 사항", Decisions);
        if (ActionItems.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 할 일");
            foreach (var a in ActionItems)
            {
                string meta = string.Join(" · ", new[] { a.Owner, a.Due }.Where(s => !string.IsNullOrWhiteSpace(s)));
                sb.AppendLine($"- [ ] {a.Task}{(meta.Length > 0 ? $" ({meta})" : "")}");
            }
        }
        foreach (var t in Topics)
        {
            sb.AppendLine();
            sb.AppendLine($"## {t.Heading}");
            foreach (var p in t.Points) sb.AppendLine($"- {p}");
        }
        AppendList(sb, "남은 질문", OpenQuestions);
        return sb.ToString();
    }

    private static void AppendList(System.Text.StringBuilder sb, string heading, List<string> items)
    {
        if (items.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine($"## {heading}");
        foreach (var i in items) sb.AppendLine($"- {i}");
    }
}
