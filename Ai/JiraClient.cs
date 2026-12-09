using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kkeujeok.Model;

namespace Kkeujeok.Ai;

/// <summary>
/// Jira 이슈 만들기 (REST). 주소·프로젝트는 profile.json 의 Jira, 토큰은 JIRA_API_TOKEN 환경 변수.
///   Email 이 있으면 Jira Cloud: Basic(이메일:API 토큰), /rest/api/3
///   Email 이 없으면 Server/Data Center: Bearer(개인 액세스 토큰), /rest/api/2
/// </summary>
internal static class JiraClient
{
    public const string TokenVariable = "JIRA_API_TOKEN";

    public static string Token =>
        Environment.GetEnvironmentVariable(TokenVariable)
        ?? Environment.GetEnvironmentVariable(TokenVariable, EnvironmentVariableTarget.User) // 켠 뒤에 설정한 경우
        ?? "";

    public static string IssueUrl(JiraSettings s, string key) => $"{s.BaseUrl}/browse/{Uri.EscapeDataString(key)}";

    /// <summary>이슈를 만들고 키(ABC-123)를 돌려준다.</summary>
    public static async Task<string> CreateIssueAsync(JiraSettings s, string summary, string description, CancellationToken ct = default)
    {
        string token = Token;
        if (token.Length == 0) throw new InvalidOperationException($"{TokenVariable} 환경 변수가 없습니다.");
        bool cloud = s.Email.Length > 0;

        var fields = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = s.ProjectKey },
            ["summary"] = summary,
            ["issuetype"] = new JsonObject { ["name"] = s.IssueType },
        };
        if (description.Length > 0)
            fields["description"] = cloud ? Adf(description) : description;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{s.BaseUrl}/rest/api/{(cloud ? 3 : 2)}/issue")
        {
            Content = new StringContent(new JsonObject { ["fields"] = fields }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = cloud
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Email}:{token}")))
            : new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Jira 가 거절했습니다 ({(int)response.StatusCode}). {ErrorText(body)}".Trim());

        string key = JsonNode.Parse(body)?["key"]?.GetValue<string>() ?? "";
        if (key.Length == 0) throw new InvalidOperationException("Jira 응답에 이슈 키가 없습니다.");
        return key;
    }

    /// <summary>Jira Cloud 설명 칸 형식 (Atlassian Document Format): 줄마다 문단 하나.</summary>
    private static JsonObject Adf(string text)
    {
        var content = new JsonArray();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var para = new JsonObject { ["type"] = "paragraph" };
            if (line.Length > 0)
                para["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = line });
            content.Add(para);
        }
        return new JsonObject { ["type"] = "doc", ["version"] = 1, ["content"] = content };
    }

    /// <summary>Jira 오류 응답에서 사람이 읽을 부분만.</summary>
    private static string ErrorText(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            var messages = new List<string>();
            if (node?["errorMessages"] is JsonArray arr) messages.AddRange(arr.Select(a => a?.ToString() ?? ""));
            if (node?["errors"] is JsonObject errs) messages.AddRange(errs.Select(kv => $"{kv.Key}: {kv.Value}"));
            return string.Join(" ", messages.Where(m => m.Length > 0));
        }
        catch (JsonException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }
}
