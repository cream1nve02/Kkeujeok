namespace Kkeujeok.Model;

/// <summary>아침 알림 글: 마감 지난 할 일 · 오늘 마감 · 오늘 시작하는 단계 · 지연된 단계.</summary>
public static class Briefing
{
    private const int MaxNames = 4;

    /// <summary>(제목, 본문). 알릴 게 없으면 본문이 빈 문자열.</summary>
    public static (string Title, string Text) Build(DashData data, DateTime today)
    {
        today = today.Date;
        // 단계에서 올라온 할 일(StepId)은 아래 단계 쪽에서 세므로 뺀다
        var open = data.Todos.Where(t => !t.Done && t.StepId == null).ToList();
        var overdue = open.Where(t => t.DueDate?.Date < today).OrderBy(t => t.DueDate).Select(t => t.Text).ToList();
        var dueToday = open.Where(t => t.DueDate?.Date == today).Select(t => t.Text).ToList();

        var steps = data.Evaluations.Where(e => e.IsTest)
            .SelectMany(e => e.Steps.Select(s => (Item: e, Step: s)))
            .Where(x => x.Step.Status is not (StepStatus.Done or StepStatus.Hold)).ToList();
        var startToday = steps.Where(x => x.Step.Start.Date == today).Select(x => $"{x.Item.FullName} · {x.Step.ShortName}").ToList();
        var late = steps.Where(x => x.Step.End.Date < today).Select(x => $"{x.Item.FullName} · {x.Step.ShortName} (지연)").ToList();

        var counts = new List<string>();
        if (overdue.Count > 0) counts.Add($"마감 지남 {overdue.Count}");
        if (dueToday.Count > 0) counts.Add($"오늘 마감 {dueToday.Count}");
        if (startToday.Count > 0) counts.Add($"오늘 시작 {startToday.Count}");
        if (late.Count > 0) counts.Add($"지연 단계 {late.Count}");

        string title = $"오늘 할 일 · {today.ToString("M'/'d(ddd)", new System.Globalization.CultureInfo("ko-KR"))}";
        if (counts.Count == 0) return (title, "");

        var names = overdue.Concat(late).Concat(dueToday).Concat(startToday).Distinct().ToList();
        var lines = new List<string> { string.Join(" · ", counts) };
        lines.AddRange(names.Take(MaxNames).Select(n => "· " + n));
        if (names.Count > MaxNames) lines.Add($"외 {names.Count - MaxNames}개");
        return (title, string.Join("\n", lines));
    }
}
