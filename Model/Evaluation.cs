using System.Text.Json.Serialization;

namespace Kkeujeok.Model;

/// <summary>평가 단계를 직접 정한 상태. Auto 면 날짜를 보고 예정/진행/지연을 정한다.</summary>
public enum StepStatus { Auto, Progress, Done, Hold }

/// <summary>일정의 한 단계 (예: 1.준비, 2.진행 …).</summary>
public sealed class EvalStep
{
    /// <summary>할 일과 연결할 때 쓰는 고유 번호.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>시작일이 되어 할 일로 한 번 올렸는지 (지운 할 일을 다시 만들지 않으려고).</summary>
    public bool TodoCreated { get; set; }

    public string Name { get; set; } = "";

    /// <summary>"1.준비 (자료 조사, …)" → "준비"</summary>
    [JsonIgnore]
    public string ShortName
    {
        get
        {
            string s = Name.Split('(')[0].Trim();
            int dot = s.IndexOf('.');
            return dot >= 0 && dot < 3 && dot + 1 < s.Length ? s[(dot + 1)..].Trim() : s;
        }
    }
    public string Owner { get; set; } = "";
    public DateTime Start { get; set; } = DateTime.Today;
    public DateTime End { get; set; } = DateTime.Today;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StepStatus Status { get; set; } = StepStatus.Auto;

    /// <summary>화면·엑셀에 쓰는 현황: 완료 / 보류 / 지연 / 진행 / 예정.</summary>
    public string StatusText(DateTime today) => Status switch
    {
        StepStatus.Done => "완료",
        StepStatus.Hold => "보류",
        _ when End.Date < today.Date => "지연",
        _ when Status == StepStatus.Progress || today.Date >= Start.Date => "진행",
        _ => "예정",
    };
}

/// <summary>일정 하나: 단계가 있는 업무(일정표의 Item 한 칸) 또는 예전 데이터의 일반 일정.</summary>
public sealed class EvalItem
{
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<EvalStep> Steps { get; set; } = new();

    /// <summary>관련 업체 (고객사). 없으면 빈 문자열.</summary>
    public string Customer { get; set; } = "";

    /// <summary>"[A사] 설치 이슈" → ("A사", "설치 이슈"). 앞에 [ ] 가 없으면 ("", 원문).</summary>
    public static (string Customer, string Name) SplitCustomer(string text)
    {
        text = text.Trim();
        if (text.StartsWith('[') && text.IndexOf(']') is int close and > 1)
        {
            string rest = text[(close + 1)..].Trim();
            if (rest.Length > 0) return (text[1..close].Trim(), rest);
        }
        return ("", text);
    }

    /// <summary>종류 (유형의 Kind). 표의 종류 칸에서 직접 고칠 수 있다.</summary>
    public string Kind { get; set; } = "";

    /// <summary>마무리 기록: 원인 (이슈일 때).</summary>
    public string Cause { get; set; } = "";

    /// <summary>마무리 기록: 조치·결과.</summary>
    public string Fix { get; set; } = "";

    /// <summary>연결된 Jira 이슈 키 (예: ABC-123). 없으면 빈 문자열.</summary>
    public string JiraKey { get; set; } = "";

    [JsonIgnore]
    public bool IsIssue => Kind.Contains("이슈") || Kind.Contains("issue", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasRecord => Cause.Length > 0 || Fix.Length > 0;

    /// <summary>"원인: … / 조치: …" 한 줄.</summary>
    [JsonIgnore]
    public string RecordText => string.Join(" / ", new[]
    {
        Cause.Length > 0 ? "원인: " + Cause : "",
        Fix.Length > 0 ? (IsIssue ? "조치: " : "결과: ") + Fix : "",
    }.Where(s => s.Length > 0));

    /// <summary>"[업체] 이름"</summary>
    [JsonIgnore]
    public string FullName => Customer.Length > 0 ? $"[{Customer}] {Name}" : Name;

    /// <summary>예전 데이터처럼 종류가 비었으면 첫 단계 이름이 같은 유형의 종류로 짐작.</summary>
    public string GuessKind()
    {
        if (Steps.Count == 0) return "";
        return Templates.FirstOrDefault(t => t.Steps.Count > 0 && t.Steps[0].Name == Steps[0].Name)?.Kind ?? "";
    }

    /// <summary>true = 단계가 있는 일정, false = 예전 데이터의 일반 일정(한 줄: 미팅, 출장 등).</summary>
    public bool IsTest { get; set; } = true;

    /// <summary>일반 일정 하나.</summary>
    public static EvalItem CreateEvent(string name, DateTime start, DateTime end) => new()
    {
        Name = name,
        IsTest = false,
        Steps = { new EvalStep { Name = name, Start = start.Date, End = (end < start ? start : end).Date } },
    };

    [JsonIgnore]
    public bool IsFinished => Steps.Count > 0 && Steps.All(s => s.Status == StepStatus.Done);

    /// <summary>일정 유형 (profile.json). 0번이 기본.</summary>
    public static IReadOnlyList<EvalTemplate> Templates => Profile.Current.Templates;

    private static string Squash(string s) => s.Replace(" ", "").Replace("-", "").ToLowerInvariant();

    /// <summary>기본 유형(0번)을 쓰는 중이면 이름에 든 낱말로 유형을 고른다 (예: "이슈" → 이슈 대응).</summary>
    public static int GuessTemplate(string name, int chosen)
    {
        if (chosen != 0) return chosen;
        string n = Squash(name);
        for (int i = 1; i < Templates.Count; i++)
            if (Templates[i].Keywords.Any(k => k.Length > 0 && n.Contains(Squash(k)))) return i;
        return 0;
    }

    /// <summary>
    /// 유형의 단계를 시작일부터 차례로 잡는다 (다음 단계는 앞 단계 끝난 다음 날, OverlapPrevious 면 같은 날).
    /// 유형에 TargetStep 이 있고 target(~날짜)이 오면: 그 단계 = target 날, 그 앞 단계들은 target 앞으로 당겨 붙이고
    /// (첫 단계는 오늘, 둘째 단계가 남는 날을 채움), 뒤 단계는 이어서.
    /// </summary>
    public static EvalItem Create(string name, DateTime start, string owner, int template, DateTime? target = null)
    {
        var t = Templates[Math.Clamp(template, 0, Templates.Count - 1)];
        start = start.Date;
        var item = new EvalItem { Name = name, Kind = t.Kind };
        foreach (var s in t.Steps) item.Steps.Add(new EvalStep { Name = s.Name, Owner = owner });

        int pinned = t.TargetStep is int ts && target is DateTime d && d.Date >= start ? ts : -1;
        if (pinned < 0)
        {
            // 처음부터 차례로 (~날짜가 있으면 그날 시작)
            if (target is DateTime d0 && t.TargetStep == null && d0.Date >= start) start = d0.Date;
            PlaceForward(item, t, 0, start);
            return item;
        }

        var day = target.Value.Date;
        var steps = item.Steps;
        steps[pinned].Start = day;
        steps[pinned].End = day.AddDays(t.Steps[pinned].Days - 1);

        // 앞 단계: 뒤에서부터 target 앞으로 붙인다 (오늘보다 앞으로는 못 감)
        var end = day.AddDays(-1);
        for (int i = pinned - 1; i >= 1; i--)
        {
            var e = end < start ? start : end;
            var b = e.AddDays(-(t.Steps[i].Days - 1));
            steps[i].Start = b < start ? start : b;
            steps[i].End = e;
            end = steps[i].Start.AddDays(-1);
        }
        if (pinned >= 1)
        {
            steps[0].Start = start;
            steps[0].End = start.AddDays(t.Steps[0].Days - 1);
            if (steps[0].End > day) steps[0].End = day;
            if (pinned >= 2) steps[1].Start = start; // 남는 날은 둘째 단계가 채움
        }

        PlaceForward(item, t, pinned + 1, steps[pinned].End.AddDays(1));
        return item;
    }

    /// <summary>from 번째 단계부터 day 에 시작해 차례로 잡는다.</summary>
    private static void PlaceForward(EvalItem item, EvalTemplate t, int from, DateTime day)
    {
        for (int i = from; i < item.Steps.Count; i++)
        {
            var s = t.Steps[i];
            if (s.OverlapPrevious && i > 0) day = item.Steps[i - 1].End;
            item.Steps[i].Start = day;
            item.Steps[i].End = day.AddDays(s.Days - 1);
            day = item.Steps[i].End.AddDays(1);
        }
    }
}
