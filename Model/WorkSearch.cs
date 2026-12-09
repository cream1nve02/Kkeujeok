namespace Kkeujeok.Model;

/// <summary>검색 결과 한 줄.</summary>
public sealed class SearchHit
{
    /// <summary>할 일 / 일정 / 메모 / 회의록</summary>
    public string Kind { get; init; } = "";
    public DateTime? Date { get; init; }
    public string Title { get; init; } = "";
    /// <summary>찾은 낱말이 든 부분 (일정의 마무리 기록, 회의록 문장 등). 없으면 빈 문자열.</summary>
    public string Detail { get; init; } = "";
    /// <summary>TaskItem, EvalItem, Meeting, 또는 메모 줄(string).</summary>
    public object Target { get; init; }
}

/// <summary>
/// 할 일 · 일정 · 메모 · 회의록을 한꺼번에 찾는다.
/// 띄어쓰기로 나눈 낱말이 모두 들어 있어야 맞는 것으로 본다 (대소문자 무시).
/// </summary>
public static class WorkSearch
{
    public static List<SearchHit> Find(DashData data, Func<Meeting, MeetingNotes> loadNotes, string query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<SearchHit>();
        if (words.Length == 0) return hits;
        bool Match(string text) => words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

        foreach (var e in data.Evaluations)
        {
            string all = string.Join(" ", new[] { e.Customer, e.Name, e.Kind, e.Cause, e.Fix, e.JiraKey }
                                          .Concat(e.Steps.Select(s => s.Name + " " + s.Owner)));
            if (!Match(all)) continue;
            string state = !e.IsTest ? "" : e.IsFinished ? "끝남" : "진행 중";
            hits.Add(new SearchHit
            {
                Kind = "일정",
                Date = e.Steps.Count > 0 ? e.Steps.Min(s => s.Start) : e.CreatedAt.Date,
                Title = e.FullName + (state.Length > 0 ? $"  ({state})" : ""),
                Detail = e.HasRecord ? e.RecordText : MatchedStep(e),
                Target = e,
            });
        }

        foreach (var t in data.Todos.Where(t => Match(t.Text)))
            hits.Add(new SearchHit
            {
                Kind = "할 일",
                Date = t.Done ? t.DoneDay : t.CreatedAt.Date,
                Title = t.Text,
                Detail = t.Done ? $"{t.DoneDay:M'/'d} 완료" : t.DueDate is DateTime d ? $"마감 {d:M'/'d}" : "진행 중",
                Target = t,
            });

        foreach (var (day, lines) in MemoDays.Split(data.Memo))
            foreach (var line in lines.Where(Match))
                hits.Add(new SearchHit { Kind = "메모", Date = day, Title = line.Trim(), Target = line });

        foreach (var m in data.Meetings.Where(m => m.Status == MeetingStatus.Done))
        {
            MeetingNotes n = null;
            try { n = loadNotes(m); } catch { /* 파일이 없으면 제목만 */ }
            var parts = new List<string> { m.DisplayTitle };
            if (n != null)
            {
                parts.Add(n.Summary);
                parts.AddRange(n.Decisions);
                parts.AddRange(n.ActionItems.Select(a => a.Task));
                parts.AddRange(n.Topics.SelectMany(t => t.Points.Prepend(t.Heading)));
                parts.AddRange(n.OpenQuestions);
            }
            if (!Match(string.Join(" ", parts))) continue;
            // 낱말이 하나라도 든 문장을 보여 준다
            string detail = parts.Skip(1).FirstOrDefault(p => words.Any(w => p.Contains(w, StringComparison.OrdinalIgnoreCase))) ?? "";
            hits.Add(new SearchHit { Kind = "회의록", Date = m.StartedAt.Date, Title = m.DisplayTitle, Detail = detail, Target = m });
        }

        return hits.OrderByDescending(h => h.Date ?? DateTime.MinValue).ToList();

        string MatchedStep(EvalItem e) =>
            e.Steps.Select(s => s.Name).FirstOrDefault(s => words.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase))) ?? "";
    }
}
