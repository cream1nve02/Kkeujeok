using System.Text.RegularExpressions;

namespace Kkeujeok.Model;

/// <summary>메모를 "◆ 12월 8일 화요일" 머리줄 기준으로 날짜별로 나눈다.</summary>
public static class MemoDays
{
    private static readonly Regex Header = new(@"^◆ (\d{1,2})월 (\d{1,2})일");

    /// <summary>
    /// (날짜, 그날 줄들). 첫 머리줄 앞 내용은 날짜를 몰라 Day = null.
    /// 빈 줄과 구분선은 뺀다.
    /// </summary>
    public static IEnumerable<(DateTime? Day, List<string> Lines)> Split(string memo)
    {
        var today = DateTime.Today;
        DateTime? day = null;
        var lines = new List<string>();

        foreach (string raw in (memo ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            var header = Header.Match(line);
            if (header.Success)
            {
                if (lines.Count > 0) yield return (day, lines);
                int month = int.Parse(header.Groups[1].Value), date = int.Parse(header.Groups[2].Value);
                day = SafeDate(today.Year, month, date);
                if (day > today.AddDays(1)) day = SafeDate(today.Year - 1, month, date); // 연말→연초 넘어간 메모
                lines = new List<string>();
                continue;
            }
            if (line.Length == 0 || line.All(c => c == '─' || c == '-')) continue; // 빈 줄, 구분선
            lines.Add(line);
        }
        if (lines.Count > 0) yield return (day, lines);

        static DateTime? SafeDate(int y, int m, int d) =>
            m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateTime(y, m, d) : null;
    }
}
