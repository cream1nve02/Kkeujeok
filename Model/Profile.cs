using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kkeujeok.Model;

/// <summary>일정 유형의 한 단계.</summary>
public sealed class TemplateStep
{
    public string Name { get; set; } = "";

    /// <summary>기본 일수 (1 이상).</summary>
    public int Days { get; set; } = 1;

    /// <summary>true 면 앞 단계가 끝나는 날 바로 시작 (하루 겹침). false 면 다음 날 시작.</summary>
    public bool OverlapPrevious { get; set; }

    public TemplateStep() { }
    public TemplateStep(string name, int days, bool overlap = false) { Name = name; Days = days; OverlapPrevious = overlap; }
}

/// <summary>일정 유형: 단계 구성과 이름으로 고를 때 쓰는 낱말.</summary>
public sealed class EvalTemplate
{
    /// <summary>[유형] 메뉴에 보이는 이름.</summary>
    public string Name { get; set; } = "";

    /// <summary>표의 종류 칸에 들어가는 글자.</summary>
    public string Kind { get; set; } = "";

    /// <summary>일정 이름에 이 낱말이 있으면 이 유형으로 (기본 유형을 쓸 때만). 대소문자·띄어쓰기·'-' 무시.</summary>
    public List<string> Keywords { get; set; } = new();

    /// <summary>
    /// 이름 끝 "~날짜"를 이 단계(0부터)의 날로 잡는다. 앞 단계들은 그날 앞으로 당겨 배치.
    /// 없으면 "~날짜"는 첫 단계 시작일.
    /// </summary>
    public int? TargetStep { get; set; }

    public List<TemplateStep> Steps { get; set; } = new();
}

/// <summary>월간보고 분류 (▷ 제목).</summary>
public sealed class ReportCategory
{
    public string Name { get; set; } = "";

    /// <summary>AI 가 분류를 정할 때 보는 설명.</summary>
    public string Description { get; set; } = "";

    public ReportCategory() { }
    public ReportCategory(string name, string description) { Name = name; Description = description; }
}

/// <summary>Jira 연결. 토큰은 이 파일에 적지 않고 JIRA_API_TOKEN 환경 변수로.</summary>
public sealed class JiraSettings
{
    /// <summary>예: https://회사.atlassian.net (비우면 Jira 기능을 쓰지 않음)</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Jira Cloud 로그인 이메일. 비우면 서버/데이터센터용 개인 토큰(PAT)으로 본다.</summary>
    public string Email { get; set; } = "";

    /// <summary>이슈를 만들 프로젝트 키 (예: ABC).</summary>
    public string ProjectKey { get; set; } = "";

    /// <summary>이슈 유형 이름 (예: Task, Bug, 작업).</summary>
    public string IssueType { get; set; } = "Task";

    /// <summary>
    /// 프로젝트가 필수로 요구하는 칸 등, 이슈 만들 때 같이 보낼 값 (Jira REST 의 fields 형식 그대로).
    /// 예: { "customfield_10050": [ { "value": "하루 이내" } ], "customfield_10029": { "accountId": "..." } }
    /// </summary>
    public System.Text.Json.Nodes.JsonObject ExtraFields { get; set; } = new();

    /// <summary>이슈 만들기 창에 보일 칸 id (예: customfield_10029). 비우면 Jira 가 알려 주는 칸 전부 (필수 칸은 항상).</summary>
    public List<string> ShowFields { get; set; } = new();

    [JsonIgnore]
    public bool IsConfigured => BaseUrl.Trim().Length > 0 && ProjectKey.Trim().Length > 0;
}

/// <summary>
/// 사람마다 다른 설정: 일정 유형, 월간보고 분류·말투. %APPDATA%\Kkeujeok\profile.json 을 고쳐 바꾼다.
/// 파일이 없으면 기본값으로 만든다.
/// </summary>
public sealed class Profile
{
    [JsonPropertyName("_도움말")]
    public string Help { get; set; } =
        "이 파일을 고치고 Kkeujeok 을 다시 켜면 적용됩니다. Templates = 일정 유형(단계 이름·일수), " +
        "ReportRole = 월간보고를 쓰는 사람 소개, ReportCategories = 월간보고 분류, ReportExample = 보고 형식 예시(비우면 기본), " +
        "BriefingTime = 아침 알림 시각(비우면 끔), Jira = 이슈 만들기 연결(토큰은 JIRA_API_TOKEN 환경 변수).";

    public List<EvalTemplate> Templates { get; set; } = new();

    /// <summary>월간보고 AI 에게 알려 주는 사용자 소개 (예: "제조업 품질팀 엔지니어").</summary>
    public string ReportRole { get; set; } = "";

    public List<ReportCategory> ReportCategories { get; set; } = new();

    /// <summary>월간보고 출력 형식 예시. 비우면 분류 이름으로 기본 예시를 만든다.</summary>
    public string ReportExample { get; set; } = "";

    /// <summary>아침 알림 시각 "HH:mm". 비우면 끈다.</summary>
    public string BriefingTime { get; set; } = "09:00";

    public JiraSettings Jira { get; set; } = new();

    /// <summary>오늘의 알림 시각. 비었거나 잘못 적었으면 null.</summary>
    [JsonIgnore]
    public TimeSpan? Briefing => TimeSpan.TryParse(BriefingTime, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1) ? t : null;

    // ───────────────────────── 기본값 ─────────────────────────

    public static Profile CreateDefault() => new()
    {
        Templates =
        {
            new EvalTemplate
            {
                Name = "기본 업무", Kind = "업무",
                Steps = { new("1.준비", 2), new("2.진행", 5), new("3.점검", 2), new("4.마무리", 1) },
            },
            new EvalTemplate
            {
                Name = "장기 테스트", Kind = "장기 테스트", Keywords = { "longrun", "롱런", "장기" },
                Steps = { new("1.셋업 준비", 3), new("2.테스트 진행", 7), new("3.결과 정리", 2) },
            },
            new EvalTemplate
            {
                Name = "이슈 대응", Kind = "이슈 대응", Keywords = { "이슈", "issue", "장애", "불량" }, TargetStep = 3,
                Steps = { new("1.이슈 등록", 1), new("2.원인 분석", 2), new("3.조치 방안 결정", 1), new("4.조치", 1), new("5.결과 보고", 1) },
            },
            new EvalTemplate
            {
                Name = "단계 직접 구성", Kind = "기타",
                Steps = { new("1.진행", 3) },
            },
        },
        ReportCategories =
        {
            new("주요 업무", "내가 맡은 프로젝트·개발·테스트 진행"),
            new("지원", "고객이나 다른 팀의 요청, 문의, 이슈 대응"),
            new("기타", "미팅, 교육, 문서 작업 등"),
        },
    };

    // ───────────────────────── 불러오기 ─────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글을 그대로 써서 손으로 고치기 쉽게
    };

    /// <summary>지금 쓰는 설정. <see cref="Load"/> 전에는 기본값.</summary>
    public static Profile Current { get; private set; } = CreateDefault();

    public static string FilePath { get; private set; }

    /// <summary>profile.json 을 읽는다. 없으면 기본값으로 만들고, 읽을 수 없으면 기본값을 쓰고 경고를 돌려준다.</summary>
    public static string Load(string dataDir)
    {
        FilePath = Path.Combine(dataDir, "profile.json");
        try
        {
            if (!File.Exists(FilePath))
            {
                Current = CreateDefault();
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOptions));
                return null;
            }
            string raw = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<Profile>(raw, JsonOptions) ?? CreateDefault();
            Current = Normalize(loaded);
            if (!raw.Contains("\"Jira\""))
            {
                // 예전 파일: 새 설정 칸(알림 시각, Jira)을 보이게 다시 쓴다. 기존 값은 그대로.
                Current.Help = new Profile().Help;
                File.Copy(FilePath, FilePath + ".bak", overwrite: true);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOptions));
            }
            return null;
        }
        catch (Exception ex)
        {
            Current = CreateDefault();
            return $"profile.json 을 읽지 못해 기본 설정으로 시작합니다.\n{ex.Message}";
        }
    }

    private static Profile Normalize(Profile p)
    {
        var defaults = CreateDefault();
        p.Templates = (p.Templates ?? new()).Where(t => t != null && t.Steps is { Count: > 0 }).ToList();
        if (p.Templates.Count == 0) p.Templates = defaults.Templates;
        foreach (var t in p.Templates)
        {
            t.Name ??= ""; t.Kind ??= ""; t.Keywords ??= new();
            t.Steps.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Name));
            foreach (var s in t.Steps) s.Days = Math.Max(1, s.Days);
            if (t.TargetStep is int ts && (ts < 0 || ts >= t.Steps.Count)) t.TargetStep = null;
        }
        p.Templates.RemoveAll(t => t.Steps.Count == 0);
        if (p.Templates.Count == 0) p.Templates = defaults.Templates;

        p.ReportCategories = (p.ReportCategories ?? new()).Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name)).ToList();
        if (p.ReportCategories.Count == 0) p.ReportCategories = defaults.ReportCategories;
        p.ReportRole ??= "";
        p.ReportExample ??= "";
        p.BriefingTime ??= "";
        p.Jira ??= new();
        p.Jira.BaseUrl = (p.Jira.BaseUrl ?? "").Trim().TrimEnd('/');
        p.Jira.Email = (p.Jira.Email ?? "").Trim();
        p.Jira.ProjectKey = (p.Jira.ProjectKey ?? "").Trim();
        if (string.IsNullOrWhiteSpace(p.Jira.IssueType)) p.Jira.IssueType = "Task";
        p.Jira.ExtraFields ??= new();
        p.Jira.ShowFields = (p.Jira.ShowFields ?? new()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToList();
        return p;
    }
}
