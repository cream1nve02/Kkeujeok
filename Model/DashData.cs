using System.Text.Json.Serialization;

namespace Kkeujeok.Model;

/// <summary>할 일 항목 하나. 추가한 날(CreatedAt)과 완료한 시각(DoneAt)으로 날짜별 정리를 한다.</summary>
public sealed class TaskItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? DoneAt { get; set; }

    /// <summary>테스트 단계에서 올라온 할 일이면 그 단계 Id (ScheduleSync). 직접 적은 할 일은 null.</summary>
    public string StepId { get; set; }

    /// <summary>마감일 (날짜만, 시각은 00:00). 없으면 null.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>마감까지 남은 날 수 (오늘 마감 = 0, 지났으면 음수). 마감일이 없으면 null.</summary>
    public int? DaysUntilDue(DateTime today) => DueDate is DateTime due ? (due.Date - today.Date).Days : null;

    /// <summary>마감보다 며칠 늦게 완료했는지 (제때 했으면 0).</summary>
    [JsonIgnore]
    public int DaysLate => Done && DueDate is DateTime due && DoneAt is DateTime doneAt
        ? Math.Max(0, (doneAt.Date - due.Date).Days) : 0;

    /// <summary>완료 기록에서 어느 날짜에 둘지. 예전 데이터처럼 DoneAt 이 없으면 추가한 날.</summary>
    [JsonIgnore]
    public DateTime DoneDay => (DoneAt ?? CreatedAt).Date;

    public override string ToString() => Text;
}

/// <summary>v1 의 체크리스트. 지금은 불러올 때 할 일로 합치는 용도로만 남아 있다.</summary>
public sealed class Checklist
{
    public string Name { get; set; } = "";
    public List<TaskItem> Items { get; set; } = new();
}

/// <summary>복사했던 글 하나 (클립보드 기록).</summary>
public sealed class ClipItem
{
    public string Text { get; set; } = "";
    public DateTime CopiedAt { get; set; } = DateTime.Now;
    public bool Pinned { get; set; }
}

public sealed class WindowSettings
{
    public int X { get; set; } = int.MinValue;
    public int Y { get; set; } = int.MinValue;
    public int Width { get; set; }
    public int Height { get; set; }
    public bool TopMost { get; set; } = true;
    public bool Docked { get; set; } = true;

    /// <summary>모니터 전체 쓰기 (그 모니터에서 최대화). Docked 와 함께 켜지지 않는다.</summary>
    public bool Fill { get; set; }

    /// <summary>일정 탭 간트 배율: true = 주간(날마다), false = 월간.</summary>
    public bool ScheduleWeekly { get; set; } = true;

    /// <summary>본창에서 아래 일정 영역이 차지하는 비율 (0~1).</summary>
    public double ScheduleShare { get; set; } = 0.55;

    /// <summary>일정 추가할 때 쓸 유형 (profile.json 의 Templates 번호).</summary>
    public int ScheduleTemplate { get; set; }

    /// <summary>할 일 탭의 목록 접기 (입력은 일정 입력칸에서, 목록은 완료 기록·순서 볼 때만 펼침).</summary>
    public bool TodoCollapsed { get; set; } = true;
    public double Opacity { get; set; } = 1.0;
    public int ActiveTab { get; set; }

    /// <summary>아침 알림을 마지막으로 띄운 날 (하루 한 번).</summary>
    public DateTime? LastBriefing { get; set; }

    /// <summary>본문 글씨 배율 (1 = 기본).</summary>
    public double TextScale { get; set; } = 1.0;
}

/// <summary>디스크에 저장되는 전체 상태.</summary>
public sealed class DashData
{
    /// <summary>진행 중 + 완료된 할 일 전부. 완료 항목은 화면에서 완료 날짜별로 묶인다.</summary>
    public List<TaskItem> Todos { get; set; } = new();

    public string Memo { get; set; } = "";

    /// <summary>회의록 목록 (내용은 meetings 폴더에 따로 저장).</summary>
    public List<Meeting> Meetings { get; set; } = new();

    /// <summary>클립보드 기록 (최신이 앞). 고정한 항목은 지우기·개수 제한에서 빠진다.</summary>
    public List<ClipItem> Clips { get; set; } = new();

    /// <summary>일정 (단계가 있는 업무, 아래 일정표).</summary>
    public List<EvalItem> Evaluations { get; set; } = new();

    /// <summary>한 번 적은 업체 이름 (최근 순). 업체 칸 자동완성용.</summary>
    public List<string> Customers { get; set; } = new();

    /// <summary>Jira 이슈 만들 때 고른 사람: "업체|칸" → accountId (다음에 같은 업체면 그 사람으로).</summary>
    public Dictionary<string, string> JiraPicks { get; set; } = new();

    public WindowSettings Window { get; set; } = new();

    // ── v1 호환: 읽기만 하고 Todos 로 합친 뒤 null 로 비워 저장하지 않는다 ──
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TaskItem> Archive { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Checklist> Checklists { get; set; }

    /// <summary>JSON 의 null 값을 정상화하고, v1 의 보관함/체크리스트를 할 일로 합친다.</summary>
    public void Normalize()
    {
        Todos ??= new();
        Memo ??= "";
        Window ??= new();
        Meetings ??= new();
        Clips ??= new();
        Evaluations ??= new();
        Customers ??= new();
        JiraPicks ??= new();
        Customers.RemoveAll(string.IsNullOrWhiteSpace);
        Evaluations.RemoveAll(e => e == null);
        foreach (var e in Evaluations)
        {
            e.Name ??= "";
            e.Customer ??= "";
            e.Cause ??= "";
            e.Fix ??= "";
            e.JiraKey ??= "";
            if (string.IsNullOrEmpty(e.Kind)) e.Kind = e.IsTest ? e.GuessKind() : "";
            e.Steps ??= new();
            e.Steps.RemoveAll(st => st == null);
            foreach (var st in e.Steps) { st.Name ??= ""; st.Owner ??= ""; if (st.End < st.Start) st.End = st.Start; }
        }
        Clips.RemoveAll(c => c == null || string.IsNullOrEmpty(c.Text));
        Meetings.RemoveAll(m => m == null || string.IsNullOrEmpty(m.Id));
        foreach (var m in Meetings) { m.Title ??= ""; m.Error ??= ""; }

        if (Archive != null)
            Todos.AddRange(Archive.Where(t => t != null));
        Archive = null;

        if (Checklists != null)
        {
            foreach (var list in Checklists.Where(c => c?.Items != null))
                Todos.AddRange(list.Items.Where(t => t != null));
        }
        Checklists = null;

        Todos.RemoveAll(t => t == null);
        foreach (var t in Todos) t.Text ??= "";

        Window.Opacity = Math.Clamp(Window.Opacity, 0.5, 1.0);
        if (double.IsNaN(Window.TextScale) || Window.TextScale <= 0) Window.TextScale = 1.0;
    }
}
