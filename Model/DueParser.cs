namespace Kkeujeok.Model;

/// <summary>
/// 입력 끝에 붙인 "~마감" 표기를 읽는다. 예)
///   보고서 제출 ~금        → 이번 주 금요일 (오늘이 금요일이면 오늘)
///   보고서 제출 ~12/15     → 12월 15일 (12.15, 12-15 도 가능; 지난 날짜면 내년)
///   보고서 제출 ~15일      → 이번 달 15일 (지났으면 다음 달)
///   보고서 제출 ~내일      → 오늘 / 내일 / 모레
///   보고서 제출 ~+3        → 3일 뒤
/// "~금까지" 처럼 "까지"를 붙여도 된다. "~"는 마지막 단어에만 적용되므로
/// "3~4시 회의" 같은 문장은 마감으로 읽지 않는다.
/// </summary>
public static class DueParser
{
    private const string DayNames = "일월화수목금토"; // DayOfWeek 순서 (일=0)

    /// <returns>마감 표기를 뗀 본문과 마감일. 표기가 없거나 못 읽으면 (원문, null).</returns>
    public static (string Text, DateTime? Due) Parse(string input, DateTime today)
    {
        string trimmed = input.Trim();
        int tilde = trimmed.LastIndexOf('~');
        if (tilde < 0) return (trimmed, null);

        string token = trimmed[(tilde + 1)..].Trim();
        if (token.Length == 0 || token.Contains(' ')) return (trimmed, null);

        DateTime? due = ParseToken(token, today.Date);
        if (due == null) return (trimmed, null);

        string text = trimmed[..tilde].TrimEnd();
        return (text.Length == 0 ? trimmed : text, due);
    }

    public static DateTime? ParseToken(string token, DateTime today)
    {
        string t = token.EndsWith("까지") ? token[..^2] : token;

        switch (t)
        {
            case "오늘": return today;
            case "내일": return today.AddDays(1);
            case "모레": return today.AddDays(2);
        }

        // 요일: "금" / "금요일"
        if (t.Length == 1 || (t.Length == 3 && t.EndsWith("요일")))
        {
            int dow = DayNames.IndexOf(t[0]);
            if (dow >= 0) return today.AddDays((dow - (int)today.DayOfWeek + 7) % 7);
        }

        // N일 뒤: "+3"
        if (t.StartsWith('+') && int.TryParse(t[1..], out int after) && after is >= 0 and <= 3650)
            return today.AddDays(after);

        // 이번 달 N일: "15일"
        if (t.EndsWith('일') && int.TryParse(t[..^1], out int dayOfMonth) && dayOfMonth is >= 1 and <= 31)
        {
            for (int monthOffset = 0; monthOffset < 3; monthOffset++) // 31일이 없는 달은 건너뜀
            {
                var month = new DateTime(today.Year, today.Month, 1).AddMonths(monthOffset);
                var candidate = SafeDate(month.Year, month.Month, dayOfMonth);
                if (candidate >= today) return candidate;
            }
            return null;
        }

        // 월/일: "12/15", "12.15", "12-15"
        var parts = t.Split('/', '.', '-');
        if (parts.Length == 2 && int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int d))
        {
            var candidate = SafeDate(today.Year, m, d);
            if (candidate != null && candidate < today) candidate = SafeDate(today.Year + 1, m, d);
            return candidate;
        }

        return null;
    }

    private static DateTime? SafeDate(int year, int month, int day)
    {
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day);
    }
}
