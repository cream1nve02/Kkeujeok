namespace Kkeujeok.Model;

/// <summary>자동완성용 한글 비교: "ㄱ" 처럼 초성만 쳐도 "가나상사"·"금강전자"가 걸리게.</summary>
public static class Hangul
{
    private const string Initials = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";

    /// <summary>완성형 글자의 초성 (한글 음절이 아니면 그대로).</summary>
    private static char InitialOf(char c) =>
        c is >= '가' and <= '힣' ? Initials[(c - 0xAC00) / 588] : c;

    private static bool CharMatches(char candidate, char typed) =>
        char.ToLowerInvariant(candidate) == char.ToLowerInvariant(typed)
        || (Initials.IndexOf(typed) >= 0 && InitialOf(candidate) == typed);

    private static bool MatchesAt(string candidate, string typed, int start)
    {
        if (start + typed.Length > candidate.Length) return false;
        for (int i = 0; i < typed.Length; i++)
            if (!CharMatches(candidate[start + i], typed[i])) return false;
        return true;
    }

    /// <summary>앞에서부터 맞으면 0, 중간에서 맞으면 1, 안 맞으면 -1 (작을수록 위에).</summary>
    public static int MatchRank(string candidate, string typed)
    {
        if (typed.Length == 0) return 0;
        if (MatchesAt(candidate, typed, 0)) return 0;
        for (int i = 1; i < candidate.Length; i++)
            if (MatchesAt(candidate, typed, i)) return 1;
        return -1;
    }

    /// <summary>후보 중 맞는 것 (원래 순서 = 최근 순 유지, 앞에서 맞는 것 먼저).</summary>
    public static List<string> Filter(IEnumerable<string> candidates, string typed, int max = 8) =>
        candidates.Select((c, i) => (c, i, r: MatchRank(c, typed.Trim())))
                  .Where(x => x.r >= 0)
                  .OrderBy(x => x.r).ThenBy(x => x.i)
                  .Select(x => x.c).Take(max).ToList();
}
