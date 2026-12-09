using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Anthropic;
using Anthropic.Models.Messages;
using Kkeujeok.Model;

namespace Kkeujeok.Ai;

/// <summary>
/// 기간 보고서(월간)의 공통 부분: 기간 안의 완료한 할 일 · 남은 할 일 · 메모 · 회의록을 모으고,
/// AI(Claude)로 초안을 쓰거나, 로그인이 없으면 모은 내용을 그대로 정리한다.
/// </summary>
internal abstract class PeriodReport
{
    private const string ModelId = "claude-opus-5-5";
    protected static readonly CultureInfo Korean = new("ko-KR");
    private static readonly Regex MemoHeader = new(@"^◆ (\d{1,2})월 (\d{1,2})일");

    protected PeriodReport(DateTime start, DateTime end)
    {
        Start = start;
        End = end;
    }

    /// <summary>기록을 모으는 기간 [Start, End).</summary>
    public DateTime Start { get; }
    public DateTime End { get; }

    public abstract string WindowTitle { get; }
    /// <summary>창 위쪽에 보일 기간 이름.</summary>
    public abstract string Label { get; }
    /// <summary>reports 폴더 안 저장 파일 이름.</summary>
    public abstract string DraftFileName { get; }
    public abstract PeriodReport Move(int steps);
    public abstract bool IsCurrent { get; }

    protected abstract string SystemPrompt { get; }
    protected abstract void AppendPromptHeader(StringBuilder b, Source s);
    public abstract string WritePlain(Source s);

    /// <summary>복사할 때 쓸 글 (월간은 엑셀 두 칸용으로 바꾼다).</summary>
    public virtual string ToClipboard(string text) => text.Replace("\n", "\r\n");
    public virtual string CopiedMessage => "복사했어요";

    protected bool InPeriod(DateTime t) => t >= Start && t < End;

    // ───────────────────────── 기록 모으기 ─────────────────────────

    public sealed class Source
    {
        public List<TaskItem> Done { get; } = new();
        public List<TaskItem> Open { get; } = new();
        public List<(DateTime Day, List<string> Lines)> Memo { get; } = new();
        public List<(Meeting Meeting, MeetingNotes Notes)> Meetings { get; } = new();
        /// <summary>지난 보고서에 세웠던 계획 (월간: 지난달 '금월 계획').</summary>
        public string PreviousPlan { get; set; } = "";
        /// <summary>사용자가 정한 분류 (월간보고). 없으면 AI 가 정한다.</summary>
        public Dictionary<TaskItem, string> Categories { get; } = new();
        /// <summary>기간에 걸친 일정 단계 (일정표).</summary>
        public List<string> Schedule { get; } = new();

        public bool IsEmpty => Done.Count == 0 && Open.Count == 0 && Memo.Count == 0
                               && Meetings.Count == 0 && PreviousPlan.Length == 0;
    }

    public virtual Source Collect(DashData data, Func<Meeting, MeetingNotes> loadNotes, string reportsDir)
    {
        var s = new Source();
        s.Done.AddRange(data.Todos.Where(t => t.Done && InPeriod(t.DoneDay)).OrderBy(t => t.DoneAt ?? t.CreatedAt));
        s.Open.AddRange(data.Todos.Where(t => !t.Done)
                                  .OrderBy(t => t.DueDate ?? DateTime.MaxValue)
                                  .ThenBy(t => t.CreatedAt));
        s.Memo.AddRange(MemoByDay(data.Memo).Where(m => InPeriod(m.Day)));

        foreach (var m in data.Meetings.Where(m => m.Status == MeetingStatus.Done && InPeriod(m.StartedAt))
                                       .OrderBy(m => m.StartedAt))
        {
            MeetingNotes notes = null;
            try { notes = loadNotes(m); } catch { /* 회의록 파일이 없거나 깨졌으면 제목만 */ }
            s.Meetings.Add((m, notes));
        }

        var today = DateTime.Today;
        foreach (var e in data.Evaluations)
            foreach (var st in e.Steps.Where(st => st.Start < End && st.End >= Start))
                s.Schedule.Add($"- {e.Name} / {st.Name} / {st.Start:yyyy-MM-dd} ~ {st.End:yyyy-MM-dd} / {st.StatusText(today)}"
                               + (st.Owner.Length > 0 ? $" / 담당 {st.Owner}" : ""));
        return s;
    }

    /// <summary>메모를 "◆ 12월 8일 화요일" 머리줄 기준으로 날짜별로 나눈다 (머리줄 앞 내용은 날짜를 몰라 뺀다).</summary>
    private static IEnumerable<(DateTime Day, List<string> Lines)> MemoByDay(string memo)
    {
        var today = DateTime.Today;
        DateTime? day = null;
        var lines = new List<string>();

        foreach (string raw in (memo ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            var header = MemoHeader.Match(line);
            if (header.Success)
            {
                if (day.HasValue && lines.Count > 0) yield return (day.Value, lines);
                int month = int.Parse(header.Groups[1].Value), date = int.Parse(header.Groups[2].Value);
                day = SafeDate(today.Year, month, date);
                if (day > today.AddDays(1)) day = SafeDate(today.Year - 1, month, date); // 연말→연초 넘어간 메모
                lines = new List<string>();
                continue;
            }
            if (line.Length == 0 || line.All(c => c == '─' || c == '-')) continue; // 빈 줄, 구분선
            lines.Add(line);
        }
        if (day.HasValue && lines.Count > 0) yield return (day.Value, lines);

        static DateTime? SafeDate(int y, int m, int d) =>
            m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateTime(y, m, d) : null;
    }

    // ───────────────────────── AI 초안 ─────────────────────────

    /// <summary>
    /// SDK 가 쓸 인증이 있는지 미리 본다 (없으면 SDK 가 재시도하느라 한참 기다리게 된다).
    /// ANTHROPIC_API_KEY 환경변수, 또는 `ant auth login` 이 남기는 credentials 폴더.
    /// </summary>
    public static bool HasCredentials()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"))) return true;
        var dirs = new[]
        {
            Environment.GetEnvironmentVariable("ANTHROPIC_CONFIG_DIR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Anthropic"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "anthropic"),
        };
        return dirs.Any(d => !string.IsNullOrEmpty(d) && Directory.Exists(Path.Combine(d, "credentials"))
                             && Directory.EnumerateFiles(Path.Combine(d, "credentials")).Any());
    }

    public async Task<string> WriteWithAiAsync(Source s, CancellationToken ct)
    {
        AnthropicClient client = new();
        var response = await client.Messages.Create(new MessageCreateParams
        {
            Model = ModelId,
            MaxTokens = 8000,
            System = SystemPrompt,
            OutputConfig = new OutputConfig { Effort = Effort.Medium },
            Messages = [new UserMessageParam { Content = BuildPrompt(s) }],
        }, ct);

        string text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text)).Trim();
        if (text.Length == 0)
            throw new InvalidOperationException($"빈 응답을 받았습니다 (stop_reason: {response.StopReason}).");
        return text;
    }

    /// <summary>할 일 부분 (월간은 사용자가 고른 항목으로 바꾼다).</summary>
    protected virtual void AppendTasks(StringBuilder b, Source s)
    {
        var today = DateTime.Today;
        b.AppendLine("<completed_tasks>");
        foreach (var t in s.Done)
        {
            string late = t.DaysLate > 0 ? $", 마감 {t.DueDate:M'/'d}보다 {t.DaysLate}일 늦음" : "";
            b.AppendLine($"- {t.DoneDay.ToString("M'/'d(ddd)", Korean)} 완료: {t.Text}{late}");
        }
        b.AppendLine("</completed_tasks>");
        b.AppendLine();

        b.AppendLine("<open_tasks>");
        foreach (var t in s.Open)
        {
            string due = t.DueDate is DateTime d
                ? (d < today ? $"마감 {d:M'/'d} 지남" : $"마감 {d.ToString("M'/'d(ddd)", Korean)}")
                : "마감 없음";
            b.AppendLine($"- {t.Text} ({due}, {t.CreatedAt:M'/'d} 추가)");
        }
        b.AppendLine("</open_tasks>");
        b.AppendLine();

    }

    private string BuildPrompt(Source s)
    {
        var today = DateTime.Today;
        var b = new StringBuilder();
        AppendPromptHeader(b, s);
        b.AppendLine($"오늘: {today.ToString("yyyy-MM-dd (ddd)", Korean)}");
        b.AppendLine();

        if (s.PreviousPlan.Length > 0)
        {
            b.AppendLine("<previous_plan>");
            b.AppendLine(s.PreviousPlan);
            b.AppendLine("</previous_plan>");
            b.AppendLine();
        }

        AppendTasks(b, s);
        b.AppendLine("<memo>");
        foreach (var (day, lines) in s.Memo)
        {
            b.AppendLine($"[{day.ToString("M'/'d(ddd)", Korean)}]");
            foreach (var l in lines) b.AppendLine(l);
        }
        b.AppendLine("</memo>");
        b.AppendLine();

        b.AppendLine("<schedule>");
        foreach (var line in s.Schedule) b.AppendLine(line);
        b.AppendLine("</schedule>");
        b.AppendLine();

        b.AppendLine("<meetings>");
        foreach (var (m, n) in s.Meetings)
        {
            b.AppendLine($"[{m.StartedAt.ToString("M'/'d(ddd) HH:mm", Korean)}] {m.DisplayTitle}");
            if (n == null) continue;
            if (n.Summary.Length > 0) b.AppendLine("요약: " + n.Summary);
            foreach (var d in n.Decisions) b.AppendLine("결정: " + d);
            foreach (var a in n.ActionItems)
                b.AppendLine("할 일: " + a.Task + (a.Owner.Length > 0 ? $" (담당 {a.Owner})" : "") + (a.Due.Length > 0 ? $" (기한 {a.Due})" : ""));
            foreach (var q in n.OpenQuestions) b.AppendLine("남은 질문: " + q);
        }
        b.AppendLine("</meetings>");
        return b.ToString();
    }
}

/// <summary>
/// 월간 업무 보고: 전월 업무 / 금월 계획. 분류·말투는 profile.json.
/// 사용자가 할 일마다 넣을 곳(전월 업무 / 금월 계획 / 빼기)과 분류를 고르고, 고른 항목으로만 보고서를 쓴다.
/// 메모·회의록·지난달 계획은 그 항목의 세부 내용을 채우는 데만 쓴다.
/// </summary>
internal sealed class MonthlyReport : PeriodReport
{
    public const string DoneMarker = "=== 전월 업무";
    public const string PlanMarker = "=== 금월 계획";

    public enum Target { Done, Plan, Skip }
    public static readonly string[] TargetNames = { "전월 업무", "금월 계획", "빼기" };
    /// <summary>"자동" + profile.json 의 분류.</summary>
    public static string[] CategoryNames => new[] { "자동" }.Concat(Profile.Current.ReportCategories.Select(c => c.Name)).ToArray();

    public sealed class Pick
    {
        public Target Target { get; set; }
        public string Category { get; set; } = "자동";
    }

    public MonthlyReport(DateTime anyDayInMonth)
        : base(FirstOf(anyDayInMonth).AddMonths(-1), FirstOf(anyDayInMonth).AddMonths(1))
    {
        Month = FirstOf(anyDayInMonth);
    }

    private static DateTime FirstOf(DateTime d) => new(d.Year, d.Month, 1);

    /// <summary>보고하는 달 (금월).</summary>
    public DateTime Month { get; }
    private DateTime PrevMonth => Month.AddMonths(-1);

    public override string WindowTitle => "월간보고";
    public override string Label => $"{Month:yyyy}년 {Month.Month}월 보고  (전월 {PrevMonth.Month}월 · 금월 {Month.Month}월)";
    public override string DraftFileName => $"month-{Month:yyyy-MM}.txt";
    public override PeriodReport Move(int steps) => new MonthlyReport(Month.AddMonths(steps));
    public override bool IsCurrent => Month == FirstOf(DateTime.Today);

    // ───────────────────────── 할 일 고르기 ─────────────────────────

    private Dictionary<string, Pick> _picks = new();
    private string PicksFileName => $"month-{Month:yyyy-MM}.picks.json";

    private static string KeyOf(TaskItem t) => $"{t.CreatedAt:O}|{t.Text}";

    /// <summary>고를 수 있는 할 일: 전월~금월에 완료한 것 + 아직 진행 중인 것 (완료 → 진행 순, 날짜순).</summary>
    public List<TaskItem> Candidates(DashData data) =>
        data.Todos.Where(t => t.Done && InPeriod(t.DoneDay)).OrderBy(t => t.DoneAt ?? t.CreatedAt)
            .Concat(data.Todos.Where(t => !t.Done).OrderBy(t => t.DueDate ?? DateTime.MaxValue).ThenBy(t => t.CreatedAt))
            .ToList();

    /// <summary>고른 적 없으면: 완료한 일은 전월 업무, 진행 중인 일은 금월 계획.</summary>
    public Pick PickFor(TaskItem t) =>
        _picks.TryGetValue(KeyOf(t), out var p) ? p : new Pick { Target = t.Done ? Target.Done : Target.Plan };

    public void SetPick(TaskItem t, Pick pick) => _picks[KeyOf(t)] = pick;

    public void LoadPicks(string reportsDir)
    {
        string path = Path.Combine(reportsDir, PicksFileName);
        try
        {
            _picks = File.Exists(path)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Pick>>(File.ReadAllText(path)) ?? new()
                : new();
        }
        catch { _picks = new(); }
    }

    public void SavePicks(string reportsDir)
    {
        Directory.CreateDirectory(reportsDir);
        File.WriteAllText(Path.Combine(reportsDir, PicksFileName), System.Text.Json.JsonSerializer.Serialize(_picks));
    }

    public override Source Collect(DashData data, Func<Meeting, MeetingNotes> loadNotes, string reportsDir)
    {
        var s = base.Collect(data, loadNotes, reportsDir);
        s.Done.Clear();
        s.Open.Clear();
        foreach (var t in Candidates(data))
        {
            var pick = PickFor(t);
            if (pick.Target == Target.Skip) continue;
            (pick.Target == Target.Done ? s.Done : s.Open).Add(t);
            if (pick.Category != "자동") s.Categories[t] = pick.Category;
        }

        // 지난달 월간보고에 세웠던 '금월 계획' (세부 내용 참고용)
        string previous = Path.Combine(reportsDir, $"month-{PrevMonth:yyyy-MM}.txt");
        if (File.Exists(previous))
        {
            var (_, plan) = Split(File.ReadAllText(previous));
            s.PreviousPlan = plan.Trim();
        }
        return s;
    }

    // ───────────────────────── AI 초안 ─────────────────────────

    protected override string SystemPrompt => BuildSystemPrompt(Profile.Current);

    internal static string BuildSystemPrompt(Profile p)
    {
        string role = string.IsNullOrWhiteSpace(p.ReportRole) ? "직장인" : p.ReportRole.Trim();
        var cats = p.ReportCategories;
        string catList = string.Join(", ", cats.Select(c => $"\"▷ {c.Name}\""));
        string catHelp = string.Join(" ", cats.Where(c => c.Description.Length > 0).Select(c => $"{c.Name} = {c.Description}."));
        string example = string.IsNullOrWhiteSpace(p.ReportExample) ? DefaultExample(cats) : p.ReportExample.Trim();
        return $"""
            너는 {role}의 월간 업무 보고 초안을 쓰는 비서다.
            보고 양식에 "전월 업무" 칸과 "금월 계획" 칸이 있고, 각 칸에 아래 형식의 글을 넣는다.

            입력:
            - report_done_items: 사용자가 "전월 업무"에 넣겠다고 고른 할 일.
            - report_plan_items: 사용자가 "금월 계획"에 넣겠다고 고른 할 일.
            - previous_plan, memo, meetings, schedule(일정: 이름 / 단계 / 기간 / 현황): 참고 기록. 고른 항목의 세부 내용(진행 내용, 결과, 수량, 반응 등)을 채우는 데만 쓴다.

            작성 규칙:
            - 항목은 고른 할 일로만 만든다. 참고 기록에만 있는 일을 새 항목으로 추가하지 마라.
              같은 업무에 대한 할 일 여러 개는 한 항목으로 합치고 세부로 나눈다.
            - 기록에 없는 내용은 절대 지어내지 마라. 수치, 수량, 사람 이름, 업체명, 모델명은 기록에 있는 것만 원문 그대로.
              세부 내용을 찾을 수 없으면 할 일 문장을 다듬어 한 줄 세부로 쓴다.
            - 카테고리는 {catList} 중 해당되는 것만, 이 순서로.
              할 일에 [분류: ...]가 붙어 있으면 반드시 그 카테고리에 넣는다. 없으면 내용을 보고 정한다: {catHelp}
            - 카테고리 아래 항목은 "1. ", "2. " 번호. 업체가 기록에 있으면 "[업체] 주제" 형태로, 모델명이 있으면 그대로 쓴다.
              전월 업무에서 해결이 확인된 이슈는 항목 제목 끝에 " -> 해결완료".
            - 항목 아래 세부는 " - 내용", 그 아래 더 세부는 "   · 내용" 으로 들여쓴다.
            - 문장은 개조식 명사형으로 짧게: "~ 진행", "~ 확인", "~ 검토", "~ 필요", "~ 예정", "~ 추진".
            - 마크다운 기호(#, **, 표) 금지. 일반 텍스트.
            - 출력은 아래 두 구분줄과 내용만. 다른 설명을 붙이지 마라. 고른 항목이 없는 칸은 " - 없음".

            출력 형식:
            {example}
            (위 예시는 형식만 보여주는 것이다. 예시의 내용을 결과에 옮기지 마라.)
            """;
    }

    /// <summary>profile.json 에 예시가 없을 때: 분류 이름으로 만든 형식 예시.</summary>
    private static string DefaultExample(List<ReportCategory> cats)
    {
        string first = cats[0].Name, second = cats.Count > 1 ? cats[1].Name : cats[0].Name;
        return $"""
            === 전월 업무 ===
            ▷ {first}
            1. 신규 장비 도입 검토
             - 후보 2종 성능 비교 진행
               · 비교 결과 팀 공유
            
            ▷ {second}
            1. [A사] 설치 문의 -> 해결완료
             - 설정 오류 원인 확인 및 조치 안내
            === 금월 계획 ===
            ▷ {first}
            1. 신규 장비 도입 검토
             - 최종 선정 및 구매 요청 예정
            """;
    }

    protected override void AppendPromptHeader(StringBuilder b, Source s)
    {
        b.AppendLine($"보고 월(금월): {Month:yyyy}년 {Month.Month}월");
        b.AppendLine($"전월: {PrevMonth:yyyy}년 {PrevMonth.Month}월 ({PrevMonth:M'/'d} ~ {Month.AddDays(-1):M'/'d})");
    }

    protected override void AppendTasks(StringBuilder b, Source s)
    {
        var today = DateTime.Today;
        string Line(TaskItem t)
        {
            string state = t.Done ? $"{t.DoneDay.ToString("M'/'d", Korean)} 완료"
                         : t.DueDate is DateTime d ? (d < today ? $"진행 중, 마감 {d:M'/'d} 지남" : $"진행 중, 마감 {d:M'/'d}")
                         : "진행 중";
            string cat = s.Categories.TryGetValue(t, out var c) ? $" [분류: {c}]" : "";
            return $"- {t.Text} ({state}){cat}";
        }

        b.AppendLine("<report_done_items>");
        foreach (var t in s.Done) b.AppendLine(Line(t));
        b.AppendLine("</report_done_items>");
        b.AppendLine();
        b.AppendLine("<report_plan_items>");
        foreach (var t in s.Open) b.AppendLine(Line(t));
        b.AppendLine("</report_plan_items>");
        b.AppendLine();
    }

    /// <summary>AI 없이: 고른 항목을 분류별로 늘어놓는다 (분류를 안 정한 건 "▷ 업무").</summary>
    public override string WritePlain(Source s)
    {
        var b = new StringBuilder();
        b.AppendLine($"{DoneMarker} ({PrevMonth.Month}월) ===");
        AppendSection(s.Done, done: true);
        b.AppendLine();
        b.AppendLine($"{PlanMarker} ({Month.Month}월) ===");
        AppendSection(s.Open, done: false);
        return b.ToString().TrimEnd();

        void AppendSection(List<TaskItem> items, bool done)
        {
            if (items.Count == 0) { b.AppendLine(" - 없음"); return; }
            var groups = items.GroupBy(t => s.Categories.TryGetValue(t, out var c) ? c : Profile.Current.ReportCategories[0].Name)
                              .OrderBy(g => Array.IndexOf(CategoryNames, g.Key) is var i && i < 0 ? 99 : i);
            bool first = true;
            foreach (var g in groups)
            {
                if (!first) b.AppendLine();
                first = false;
                b.AppendLine($"▷ {g.Key}");
                int n = 1;
                foreach (var t in g)
                {
                    b.AppendLine($"{n++}. {t.Text}");
                    if (done && t.Done) b.AppendLine(" - 완료");
                    else if (t.DueDate is DateTime d) b.AppendLine($" - {d:M'/'d}까지 진행 예정");
                }
            }
        }
    }

    /// <summary>보고서 글을 (전월 업무, 금월 계획) 두 칸으로 나눈다. 구분줄은 빼고.</summary>
    public static (string Done, string Plan) Split(string text)
    {
        var done = new StringBuilder();
        var plan = new StringBuilder();
        StringBuilder target = done;
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith(DoneMarker)) { target = done; continue; }
            if (raw.StartsWith(PlanMarker)) { target = plan; continue; }
            target.Append(raw).Append('\n');
        }
        return (done.ToString().Trim('\n'), plan.ToString().Trim('\n'));
    }

    /// <summary>
    /// 엑셀용: 따옴표로 감싼 두 칸을 탭으로 이어서, '전월 업무' 칸에 붙여 넣으면 옆 '금월 계획' 칸까지 한 번에 들어가게.
    /// (따옴표 안의 줄바꿈은 엑셀이 한 칸 안의 줄바꿈으로 받는다)
    /// </summary>
    public override string ToClipboard(string text)
    {
        var (done, plan) = Split(text);
        static string Cell(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        return Cell(done) + "\t" + Cell(plan);
    }

    public override string CopiedMessage => "복사했어요 · 엑셀 '전월 업무' 칸을 선택하고 붙여 넣으면 두 칸에 들어가요";
}
