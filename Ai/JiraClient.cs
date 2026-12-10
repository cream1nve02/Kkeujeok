using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kkeujeok.Model;

namespace Kkeujeok.Ai;

/// <summary>
/// Jira REST: 이슈 만들기와 그 화면에 필요한 칸 정보.
/// 주소·프로젝트는 profile.json 의 Jira, 토큰은 JIRA_API_TOKEN 환경 변수.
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

    private static bool Cloud(JiraSettings s) => s.Email.Length > 0;
    private static string Api(JiraSettings s) => Cloud(s) ? "/rest/api/3" : "/rest/api/2";

    // ───────────────────────── 칸 정보 ─────────────────────────

    public sealed record Choice(string Id, string Label);
    public sealed record JiraUser(string Id, string Name);

    /// <summary>이슈 만들기 화면의 칸 하나 (createmeta).</summary>
    public sealed class Field
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Required { get; init; }
        /// <summary>schema.type: string, number, date, datetime, user, option, priority, array …</summary>
        public string Type { get; init; } = "";
        /// <summary>array 일 때 항목 종류 (option, user, component …).</summary>
        public string Items { get; init; } = "";
        /// <summary>schema.custom (예: …:textarea).</summary>
        public string Custom { get; init; } = "";
        public List<Choice> Choices { get; init; } = new();
        public JsonNode Default { get; init; }

        public bool IsUser => Type == "user" || (Type == "array" && Items == "user");
        public bool IsMulti => Type == "array";
    }

    /// <summary>이 창에서 따로 다루거나 넣을 수 없는 칸.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "summary", "description", "issuetype", "project", "reporter", "attachment", "issuelinks", "parent",
    };

    /// <summary>프로젝트·이슈 유형의 이슈 만들기 칸 (필수 먼저, 그다음 Jira 순서).</summary>
    public static async Task<List<Field>> CreateFieldsAsync(JiraSettings s, CancellationToken ct = default)
    {
        string basePath = $"{Api(s)}/issue/createmeta/{Uri.EscapeDataString(s.ProjectKey)}/issuetypes";
        var types = await GetAsync(s, basePath + "?maxResults=200", ct);
        var typeList = (types?["issueTypes"] ?? types?["values"])?.AsArray() ?? new JsonArray();
        var type = typeList.FirstOrDefault(t => string.Equals(t?["name"]?.GetValue<string>(), s.IssueType, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"{s.ProjectKey} 프로젝트에 '{s.IssueType}' 이슈 유형이 없습니다. " +
                   "있는 유형: " + string.Join(", ", typeList.Select(t => t?["name"]?.GetValue<string>())));

        var meta = await GetAsync(s, $"{basePath}/{type["id"]!.GetValue<string>()}?maxResults=200", ct);
        var fields = new List<Field>();
        foreach (var f in (meta?["fields"] ?? meta?["values"])?.AsArray() ?? new JsonArray())
        {
            string id = f?["fieldId"]?.GetValue<string>() ?? f?["key"]?.GetValue<string>() ?? "";
            if (id.Length == 0 || Skipped.Contains(id)) continue;
            fields.Add(ParseField(id, f));
        }
        return fields.OrderByDescending(f => f.Required).ToList();
    }

    private static Field ParseField(string id, JsonNode f)
    {
        var schema = f["schema"];
        return new Field
        {
            Id = id,
            Name = f["name"]?.GetValue<string>() ?? id,
            Required = f["required"]?.GetValue<bool>() == true,
            Type = schema?["type"]?.GetValue<string>() ?? "",
            Items = schema?["items"]?.GetValue<string>() ?? "",
            Custom = schema?["custom"]?.GetValue<string>() ?? "",
            Choices = (f["allowedValues"]?.AsArray() ?? new JsonArray())
                .Select(v => new Choice(v?["id"]?.ToString() ?? "", v?["value"]?.GetValue<string>() ?? v?["name"]?.GetValue<string>() ?? ""))
                .Where(c => c.Id.Length > 0).ToList(),
            Default = f["hasDefaultValue"]?.GetValue<bool>() == true ? f["defaultValue"]?.DeepClone() : null,
        };
    }

    // ───────────────────────── 이슈 항목 (담당자·카메라 …) ─────────────────────────

    /// <summary>이미 있는 이슈에서 고칠 수 있는 항목들(editmeta)과 지금 값. 요약·설명·상태·첨부 등은 이슈 창이 따로 다룬다.</summary>
    public static async Task<(List<Field> Fields, Dictionary<string, JsonNode> Values)> EditFieldsAsync(JiraSettings s, string key, CancellationToken ct = default)
    {
        string path = $"{Api(s)}/issue/{Uri.EscapeDataString(key)}";
        var meta = await GetAsync(s, path + "/editmeta", ct);
        var fields = new List<Field>();
        foreach (var (id, f) in meta?["fields"] as JsonObject ?? new JsonObject())
        {
            if (f == null || Skipped.Contains(id) || EditSkipped.Contains(id)) continue;
            bool settable = (f["operations"] as JsonArray)?.Any(o => o?.ToString() == "set") ?? true;
            if (settable) fields.Add(ParseField(id, f));
        }
        var values = new Dictionary<string, JsonNode>();
        if (fields.Count > 0)
        {
            var issue = await GetAsync(s, path + "?fields=" + string.Join(",", fields.Select(f => f.Id)), ct);
            foreach (var f in fields)
                if (issue?["fields"]?[f.Id] is JsonNode v) values[f.Id] = v.DeepClone();
        }
        return (fields.OrderByDescending(f => f.Required).ToList(), values);
    }

    private static readonly HashSet<string> EditSkipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "comment", "status", "resolution", "environment", "labels", "issuetype", "timetracking", "worklog", "watches", "votes",
    };

    public static Task SetFieldsAsync(JiraSettings s, string key, IReadOnlyDictionary<string, JsonNode> values, CancellationToken ct = default)
    {
        var fields = new JsonObject();
        foreach (var (id, v) in values) fields[id] = v?.DeepClone();
        return SendAsync(s, HttpMethod.Put, $"{Api(s)}/issue/{Uri.EscapeDataString(key)}", new JsonObject { ["fields"] = fields }, ct);
    }

    /// <summary>항목 값을 사람이 읽는 글로 (이름 · 선택값 · 날짜 …, 여러 개는 쉼표).</summary>
    public static string FieldText(JsonNode v) => v switch
    {
        null => "",
        JsonArray arr => string.Join(", ", arr.Select(FieldText).Where(t => t.Length > 0)),
        JsonObject o when Type(o) == "doc" => string.Join("\n", BodyLines(o)), // 여러 줄 글 칸 (문서 형식)
        JsonObject o => (o["displayName"] ?? o["value"] ?? o["name"] ?? o["key"])?.ToString() ?? "",
        JsonValue val => val.ToString() switch { "True" or "true" => "예", "False" or "false" => "아니요", var t => t },
        _ => "",
    };

    /// <summary>두 값이 같은지 비교용 열쇠 (사람 = accountId, 선택 = id, 그 밖은 글).</summary>
    public static string FieldKey(JsonNode v) => v switch
    {
        null => "",
        JsonArray arr => string.Join("|", arr.Select(FieldKey).Where(t => t.Length > 0).OrderBy(t => t)),
        JsonObject o when Type(o) == "doc" => string.Join("\n", BodyLines(o).Select(l => l.Trim()).Where(l => l.Length > 0)),
        JsonObject o => (o["accountId"] ?? o["id"] ?? o["name"] ?? o["value"])?.ToString() ?? "",
        JsonValue val => val.ToString(),
        _ => "",
    };

    /// <summary>프로젝트 최근 이슈에서 사람 칸마다 들어갔던 사람들 (많이 나온 순).</summary>
    public static async Task<Dictionary<string, List<JiraUser>>> RecentUsersAsync(JiraSettings s, IEnumerable<string> fieldIds, CancellationToken ct = default)
    {
        var ids = fieldIds.ToList();
        var result = ids.ToDictionary(id => id, _ => new List<JiraUser>());
        if (ids.Count == 0) return result;

        var query = new JsonObject
        {
            ["jql"] = $"project = \"{s.ProjectKey}\" ORDER BY created DESC",
            ["maxResults"] = 100,
            ["fields"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray()),
        };
        var body = await SendAsync(s, HttpMethod.Post, Cloud(s) ? "/rest/api/3/search/jql" : "/rest/api/2/search", query, ct);
        foreach (var id in ids)
        {
            var users = new List<JiraUser>();
            foreach (var issue in body?["issues"]?.AsArray() ?? new JsonArray())
            {
                var v = issue?["fields"]?[id];
                foreach (var u in v is JsonArray arr ? arr.ToList() : new List<JsonNode> { v })
                {
                    string uid = u?["accountId"]?.GetValue<string>() ?? u?["name"]?.GetValue<string>() ?? "";
                    if (uid.Length > 0) users.Add(new JiraUser(uid, u["displayName"]?.GetValue<string>() ?? uid));
                }
            }
            result[id] = users.GroupBy(u => u.Id).OrderByDescending(g => g.Count()).Select(g => g.First()).ToList();
        }
        return result;
    }

    /// <summary>이름·이메일로 사람 찾기 (회사 계정만, 최대 20명).</summary>
    public static async Task<List<JiraUser>> SearchUsersAsync(JiraSettings s, string query, CancellationToken ct = default)
    {
        string q = Uri.EscapeDataString(query.Trim());
        var body = await GetAsync(s, Cloud(s) ? $"/rest/api/3/user/search?query={q}&maxResults=20"
                                              : $"/rest/api/2/user/search?username={q}&maxResults=20", ct);
        return (body as JsonArray ?? new JsonArray())
            .Where(u => u?["active"]?.GetValue<bool>() != false
                        && (u?["accountType"] == null || u["accountType"]!.GetValue<string>() == "atlassian")) // 앱·봇 계정 빼기
            .Select(u => new JiraUser(UserIdOf(u), u?["displayName"]?.GetValue<string>() ?? UserIdOf(u)))
            .Where(u => u.Id.Length > 0)
            .ToList();
    }

    /// <summary>사람 값: Cloud = {accountId}, Server = {name}.</summary>
    public static JsonObject UserValue(JiraSettings s, string id) =>
        Cloud(s) ? new JsonObject { ["accountId"] = id } : new JsonObject { ["name"] = id };

    /// <summary>값에서 사람 id 를 꺼낸다 (기억해 둔 값 → 화면 선택용).</summary>
    public static string UserIdOf(JsonNode v) => v?["accountId"]?.GetValue<string>() ?? v?["name"]?.GetValue<string>() ?? "";

    /// <summary>여러 줄 글 칸 값: Cloud 의 textarea 는 문서 형식(ADF).</summary>
    public static JsonNode TextValue(JiraSettings s, Field f, string text) =>
        Cloud(s) && f.Custom.EndsWith(":textarea", StringComparison.Ordinal) ? Adf(text) : JsonValue.Create(text);

    // ───────────────────────── 이슈 만들기 ─────────────────────────

    /// <summary>이슈를 만들고 키(ABC-123)를 돌려준다. values = 칸 id → Jira 값.</summary>
    public static async Task<string> CreateIssueAsync(JiraSettings s, string summary, JsonNode description,
                                                      IDictionary<string, JsonNode> values, CancellationToken ct = default)
    {
        var fields = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = s.ProjectKey },
            ["summary"] = summary,
            ["issuetype"] = new JsonObject { ["name"] = s.IssueType },
        };
        if (description != null)
            fields["description"] = description;
        foreach (var (name, value) in s.ExtraFields) // profile.json 에 고정해 둔 값
            fields[name] = value?.DeepClone();
        foreach (var (name, value) in values)
            fields[name] = value?.DeepClone();

        var body = await SendAsync(s, HttpMethod.Post, $"{Api(s)}/issue", new JsonObject { ["fields"] = fields }, ct);
        string key = body?["key"]?.GetValue<string>() ?? "";
        if (key.Length == 0) throw new InvalidOperationException("Jira 응답에 이슈 키가 없습니다.");
        return key;
    }

    // ───────────────────────── HTTP ─────────────────────────

    private static Task<JsonNode> GetAsync(JiraSettings s, string path, CancellationToken ct) =>
        SendAsync(s, HttpMethod.Get, path, null, ct);

    private static async Task<JsonNode> SendAsync(JiraSettings s, HttpMethod method, string path, JsonNode json, CancellationToken ct)
    {
        string token = Token;
        if (token.Length == 0) throw new InvalidOperationException($"{TokenVariable} 환경 변수가 없습니다.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(method, s.BaseUrl + path);
        if (json != null) request.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = Cloud(s)
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Email}:{token}")))
            : new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Jira 가 거절했습니다 ({(int)response.StatusCode}). {ErrorText(body)}".Trim());
        return body.Length == 0 ? null : JsonNode.Parse(body);
    }

    /// <summary>설명 표의 한 줄: 항목 이름, 색(패널 종류: info·note·success·warning·error), 내용(줄마다 글머리표).</summary>
    public sealed record DescriptionRow(string Label, string Panel, string Text);

    /// <summary>
    /// "항목 | 설명" 표로 된 설명. Cloud = 문서 형식(ADF) 표 + 색 패널, Server = 위키 표기 표.
    /// </summary>
    public static JsonNode TableDescription(JiraSettings s, IEnumerable<DescriptionRow> rows)
    {
        var list = rows.ToList();
        static IEnumerable<string> Lines(string text) =>
            text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim().TrimStart('-', '•', '·').Trim()).Where(l => l.Length > 0);

        if (!Cloud(s))
        {
            var b = new System.Text.StringBuilder("||항목||설명||\n");
            foreach (var r in list)
                b.Append($"|*{r.Label}*|{string.Join("\n", Lines(r.Text).Select(l => "* " + l))} |\n");
            return JsonValue.Create(b.ToString());
        }

        static JsonObject Text(string t, bool strong = false)
        {
            var node = new JsonObject { ["type"] = "text", ["text"] = t };
            if (strong) node["marks"] = new JsonArray(new JsonObject { ["type"] = "strong" });
            return node;
        }
        static JsonObject Para(params JsonNode[] content) =>
            content.Length == 0 ? new JsonObject { ["type"] = "paragraph" }
                                : new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(content) };
        static JsonObject Cell(string type, params JsonNode[] content) =>
            new() { ["type"] = type, ["content"] = new JsonArray(content) };

        var table = new JsonArray(new JsonObject
        {
            ["type"] = "tableRow",
            ["content"] = new JsonArray(Cell("tableHeader", Para(Text("항목"))), Cell("tableHeader", Para(Text("설명")))),
        });
        foreach (var r in list)
        {
            var label = new JsonObject
            {
                ["type"] = "panel", ["attrs"] = new JsonObject { ["panelType"] = r.Panel },
                ["content"] = new JsonArray(Para(Text(r.Label, strong: true))),
            };
            var lines = Lines(r.Text).ToList();
            JsonNode body = lines.Count == 0
                ? Para()
                : new JsonObject
                {
                    ["type"] = "bulletList",
                    ["content"] = new JsonArray(lines.Select(l => (JsonNode)new JsonObject
                    {
                        ["type"] = "listItem", ["content"] = new JsonArray(Para(Text(l))),
                    }).ToArray()),
                };
            table.Add(new JsonObject { ["type"] = "tableRow", ["content"] = new JsonArray(Cell("tableCell", label), Cell("tableCell", body)) });
        }
        return new JsonObject
        {
            ["type"] = "doc", ["version"] = 1,
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "table", ["attrs"] = new JsonObject { ["isNumberColumnEnabled"] = false, ["layout"] = "default" },
                ["content"] = table,
            }),
        };
    }

    // ───────────────────────── 진행 줄 붙이기 ─────────────────────────

    /// <summary>
    /// 이슈 설명 표의 '진행' 칸 끝에 줄(글머리표)을 붙인다. 설명을 읽어 → 표에서 해당 칸을 찾아 → 덧붙여 → 다시 저장.
    /// 표가 없거나 Server 면 같은 내용을 댓글로 단다. 반환: true = 설명에 붙임, false = 댓글로 남김.
    /// </summary>
    public static async Task<bool> AddProgressAsync(JiraSettings s, string key, IReadOnlyList<string> lines,
                                                    string label = "진행", CancellationToken ct = default)
    {
        string path = $"{Api(s)}/issue/{Uri.EscapeDataString(key)}";
        if (Cloud(s))
        {
            var issue = await GetAsync(s, path + "?fields=description", ct);
            var doc = issue?["fields"]?["description"];
            if (doc != null && AppendToRow(doc, label, lines))
            {
                await SendAsync(s, HttpMethod.Put, path,
                    new JsonObject { ["fields"] = new JsonObject { ["description"] = doc.DeepClone() } }, ct);
                return true;
            }
        }
        JsonNode comment = Cloud(s)
            ? new JsonObject { ["type"] = "doc", ["version"] = 1, ["content"] = new JsonArray(Bullets(lines)) }
            : JsonValue.Create(string.Join("\n", lines.Select(l => "* " + l)));
        await SendAsync(s, HttpMethod.Post, path + "/comment", new JsonObject { ["body"] = comment }, ct);
        return false;
    }

    /// <summary>문서(ADF) 안 표에서 첫 칸 글자가 label 인 줄을 찾아, 둘째 칸 글머리표 끝에 lines 를 붙인다.</summary>
    public static bool AppendToRow(JsonNode doc, string label, IReadOnlyList<string> lines)
    {
        foreach (var row in Descendants(doc).Where(n => Type(n) == "tableRow"))
        {
            var cells = (row["content"] as JsonArray)?.Where(c => Type(c) is "tableCell" or "tableHeader").ToList();
            if (cells == null || cells.Count < 2) continue;
            string head = string.Concat(Descendants(cells[0]).Select(n => n?["text"]?.GetValue<string>() ?? "")).Trim();
            if (head != label) continue;

            var content = cells[1]!["content"] as JsonArray;
            if (content == null) cells[1]!["content"] = content = new JsonArray();
            var list = content.LastOrDefault(n => Type(n) == "bulletList");
            if (list == null)
            {
                // 빈 문단만 있으면 치우고 글머리표 목록을 새로
                foreach (var empty in content.Where(n => Type(n) == "paragraph" && n?["content"] is not JsonArray { Count: > 0 }).ToList())
                    content.Remove(empty);
                list = Bullets(lines);
                content.Insert(0, list);
                return true;
            }
            var items = (JsonArray)list["content"]!;
            foreach (var l in lines) items.Add(BulletItem(l));
            return true;
        }
        return false;
    }

    // ───────────────────────── 이슈 보기 ─────────────────────────

    public sealed record IssueComment(string Author, DateTime Created, string Text);

    /// <summary>
    /// 이슈 보기 창에 쓰는 내용. Sections = 설명 표의 (항목, 줄들), 표 밖 글은 항목 이름 "".
    /// 설명 속 이미지는 줄에 "[이미지 n]" 으로 나오고, Media[n-1] 이 그 이미지(문서 조각)다. 저장할 때 이 번호로 다시 놓는다.
    /// </summary>
    public sealed record IssueView(string Key, string Summary, string Status, string StatusCategory,
                                   string Assignee, string Priority, DateTime Updated,
                                   List<DescSection> Sections, List<JsonNode> Media,
                                   List<IssueComment> Comments, int CommentTotal, List<Attachment> Attachments);

    public sealed record Attachment(string Id, string Filename, string MimeType, long Size);

    /// <summary>설명 속 이미지(문서 조각)에 해당하는 첨부파일 (파일 이름으로 찾음, 없으면 null).</summary>
    public static Attachment AttachmentOf(IssueView issue, JsonNode media)
    {
        string name = Descendants(media).FirstOrDefault(n => Type(n) == "media")?["attrs"]?["alt"]?.ToString() ?? "";
        return name.Length == 0 ? null : issue.Attachments.FirstOrDefault(a => a.Filename == name);
    }

    /// <summary>이슈에 파일을 첨부한다 (이름, 내용).</summary>
    public static async Task UploadAttachmentAsync(JiraSettings s, string key, string fileName, byte[] bytes, CancellationToken ct = default)
    {
        string token = Token;
        if (token.Length == 0) throw new InvalidOperationException($"{TokenVariable} 환경 변수가 없습니다.");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{s.BaseUrl}{Api(s)}/issue/{Uri.EscapeDataString(key)}/attachments");
        request.Headers.Authorization = Cloud(s)
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Email}:{token}")))
            : new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Atlassian-Token", "no-check"); // 첨부 API 필수 머리말
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", fileName);
        request.Content = form;
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"첨부를 올리지 못했습니다 ({(int)response.StatusCode}). {ErrorText(await response.Content.ReadAsStringAsync(ct))}".Trim());
    }

    /// <summary>첨부파일 내용 받기 (읽기만).</summary>
    public static async Task<byte[]> DownloadAttachmentAsync(JiraSettings s, string id, CancellationToken ct = default)
    {
        string token = Token;
        if (token.Length == 0) throw new InvalidOperationException($"{TokenVariable} 환경 변수가 없습니다.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{s.BaseUrl}{Api(s)}/attachment/content/{Uri.EscapeDataString(id)}");
        request.Headers.Authorization = Cloud(s)
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Email}:{token}")))
            : new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>설명 표의 한 칸: 항목 이름, 항목 칸의 색(패널 종류: info·note·success·warning·error, 없으면 ""), 내용 줄들.</summary>
    public sealed record DescSection(string Label, string Panel, List<string> Lines);

    private static readonly System.Text.RegularExpressions.Regex ImageLineRx = new(@"^\s*\[이미지 (\d+)\]\s*$");

    /// <summary>"[이미지 3]" 같은 줄이면 번호(1부터), 아니면 0.</summary>
    public static int ImageNumber(string line)
    {
        var m = ImageLineRx.Match(line);
        return m.Success && int.TryParse(m.Groups[1].Value, out int n) ? n : 0;
    }

    public static string ImageLine(int number) => $"[이미지 {number}]";

    /// <summary>이슈를 읽기만 한다 (요약·상태·담당·설명·최근 댓글).</summary>
    public static async Task<IssueView> GetIssueAsync(JiraSettings s, string key, CancellationToken ct = default)
    {
        var issue = await GetAsync(s, $"{Api(s)}/issue/{Uri.EscapeDataString(key)}" +
                                      "?fields=summary,status,assignee,priority,updated,description,comment,attachment", ct);
        return ParseIssue(issue, key);
    }

    /// <summary>이슈 응답(JSON) → 보기용 내용.</summary>
    public static IssueView ParseIssue(JsonNode issue, string key)
    {
        var f = issue?["fields"];
        string Str(JsonNode n) => n is JsonValue v && v.TryGetValue(out string t) ? t : "";
        DateTime When(JsonNode n) => DateTime.TryParse(Str(n), out var d) ? d : DateTime.MinValue;

        var media = new List<JsonNode>();
        var sections = DescriptionSections(f?["description"], media);
        var all = f?["comment"]?["comments"] as JsonArray ?? new JsonArray();
        var comments = all.TakeLast(5).Select(c => new IssueComment(
            Str(c?["author"]?["displayName"]), When(c?["created"]),
            string.Join("\n", BodyLines(c?["body"])))).ToList();
        int total = f?["comment"]?["total"] is JsonValue tv && tv.TryGetValue(out int n) ? n : all.Count;

        return new IssueView(Str(issue?["key"]).Length > 0 ? Str(issue?["key"]) : key, Str(f?["summary"]),
            Str(f?["status"]?["name"]), Str(f?["status"]?["statusCategory"]?["key"]),
            Str(f?["assignee"]?["displayName"]), Str(f?["priority"]?["name"]), When(f?["updated"]),
            sections, media, comments, total,
            (f?["attachment"] as JsonArray ?? new JsonArray())
                .Select(a => new Attachment(Str(a?["id"]), Str(a?["filename"]), Str(a?["mimeType"]),
                                            a?["size"] is JsonValue sz && sz.TryGetValue(out long len) ? len : 0)).ToList());
    }

    // ───────────────────────── 이슈 고치기 ─────────────────────────

    public sealed record Transition(string Id, string Name, string To);

    /// <summary>지금 상태에서 갈 수 있는 상태들 (워크플로 전환).</summary>
    public static async Task<List<Transition>> TransitionsAsync(JiraSettings s, string key, CancellationToken ct = default)
    {
        var body = await GetAsync(s, $"{Api(s)}/issue/{Uri.EscapeDataString(key)}/transitions", ct);
        return (body?["transitions"] as JsonArray ?? new JsonArray())
            .Select(t => new Transition(t?["id"]?.ToString() ?? "", t?["name"]?.ToString() ?? "", t?["to"]?["name"]?.ToString() ?? ""))
            .Where(t => t.Id.Length > 0).ToList();
    }

    public static Task TransitionAsync(JiraSettings s, string key, string transitionId, CancellationToken ct = default) =>
        SendAsync(s, HttpMethod.Post, $"{Api(s)}/issue/{Uri.EscapeDataString(key)}/transitions",
                  new JsonObject { ["transition"] = new JsonObject { ["id"] = transitionId } }, ct);

    public static Task AddCommentAsync(JiraSettings s, string key, string text, CancellationToken ct = default) =>
        SendAsync(s, HttpMethod.Post, $"{Api(s)}/issue/{Uri.EscapeDataString(key)}/comment",
                  new JsonObject { ["body"] = Cloud(s) ? Adf(text) : JsonValue.Create(text) }, ct);

    /// <summary>
    /// 요약(null = 그대로)과 설명 표의 칸들(항목 → 줄들)을 고친다. 설명은 저장 직전에 다시 읽어서
    /// 고친 칸만 바꾸므로 그사이 웹에서 바뀐 다른 칸은 지켜진다. 이미지는 줄 속 "[이미지 n]" 자리에 놓는다 (media = 열 때 읽은 이미지들).
    /// 반환: 표에서 못 찾은 항목들.
    /// </summary>
    public static async Task<List<string>> UpdateIssueAsync(JiraSettings s, string key, string summary,
                                                            IReadOnlyDictionary<string, List<string>> rows,
                                                            IReadOnlyList<JsonNode> media = null, CancellationToken ct = default)
    {
        string path = $"{Api(s)}/issue/{Uri.EscapeDataString(key)}";
        var fields = new JsonObject();
        var missing = new List<string>();
        if (summary != null) fields["summary"] = summary;
        if (rows.Count > 0)
        {
            if (!Cloud(s)) throw new InvalidOperationException("설명 표 고치기는 Jira Cloud 에서만 됩니다.");
            var doc = (await GetAsync(s, path + "?fields=description", ct))?["fields"]?["description"];
            if (doc == null) missing.AddRange(rows.Keys);
            else
            {
                foreach (var (label, lines) in rows)
                    if (!ReplaceRow(doc, label, lines, media)) missing.Add(label);
                fields["description"] = doc.DeepClone();
            }
        }
        if (fields.Count > 0) await SendAsync(s, HttpMethod.Put, path, new JsonObject { ["fields"] = fields }, ct);
        return missing;
    }

    /// <summary>
    /// 표에서 첫 칸이 label 인 줄의 둘째 칸 내용을 lines 로 바꾼다. 글은 글머리표(앞에 공백 = 아래 단계),
    /// "[이미지 n]" 줄은 media[n-1] 이미지를 그 자리에. 줄에 없는 이미지는 이 칸에서 빠진다 (첨부파일은 이슈에 남음).
    /// media 가 null 이면 칸에 있던 이미지를 뒤에 그대로 붙인다.
    /// </summary>
    public static bool ReplaceRow(JsonNode doc, string label, IReadOnlyList<string> lines, IReadOnlyList<JsonNode> media = null)
    {
        foreach (var row in Descendants(doc).Where(n => Type(n) == "tableRow"))
        {
            var cells = (row["content"] as JsonArray)?.Where(c => Type(c) is "tableCell" or "tableHeader").ToList();
            if (cells == null || cells.Count < 2 || cells.All(c => Type(c) == "tableHeader")) continue;
            if (InlineText(cells[0]).Trim() != label) continue;

            var content = new JsonArray();
            var text = new List<string>(); // 이미지 사이의 글 줄들 → 글머리표 목록 하나
            void FlushText() { if (text.Count > 0) { content.Add(NestedBullets(text)); text = new List<string>(); } }
            foreach (var line in lines.Where(l => l.Trim().Length > 0))
            {
                int n = media == null ? 0 : ImageNumber(line);
                if (n >= 1 && n <= media.Count) { FlushText(); content.Add(media[n - 1].DeepClone()); }
                else text.Add(line);
            }
            FlushText();
            if (media == null)
                foreach (var m in Descendants(cells[1]).Where(n => Type(n) is "mediaSingle" or "mediaGroup").ToList())
                    content.Add(m.DeepClone());
            if (content.Count == 0) content.Add(new JsonObject { ["type"] = "paragraph" });
            cells[1]!["content"] = content;
            return true;
        }
        return false;
    }

    /// <summary>줄들 → 글머리표 목록. 앞에 공백이 있는 줄은 바로 위 항목의 아래 단계.</summary>
    private static JsonObject NestedBullets(List<string> lines)
    {
        var top = new JsonArray();
        foreach (var raw in lines)
        {
            bool child = raw.Length > 0 && char.IsWhiteSpace(raw[0]) && top.Count > 0;
            var item = BulletItem(raw.Trim().TrimStart('•', '-', '·').Trim());
            if (!child) { top.Add(item); continue; }
            var parent = (JsonObject)top[^1]!;
            var parentContent = (JsonArray)parent["content"]!;
            if (parentContent.LastOrDefault(n => Type(n) == "bulletList") is not JsonObject sub)
                parentContent.Add(sub = new JsonObject { ["type"] = "bulletList", ["content"] = new JsonArray() });
            ((JsonArray)sub["content"]!).Add(item);
        }
        return new JsonObject { ["type"] = "bulletList", ["content"] = top };
    }

    /// <summary>설명 → (항목, 줄들). 표의 줄마다 첫 칸 = 항목, 둘째 칸 = 줄들. Server(위키 글)는 통째로 한 묶음.</summary>
    private static List<DescSection> DescriptionSections(JsonNode doc, List<JsonNode> media)
    {
        var result = new List<DescSection>();
        if (doc is JsonValue wiki) { result.Add(new("", "", wiki.ToString().Replace("\r\n", "\n").Split('\n').ToList())); return result; }
        if (doc == null) return result;

        var loose = new List<string>();
        foreach (var block in doc["content"] as JsonArray ?? new JsonArray())
        {
            if (Type(block) != "table") { loose.AddRange(BlockLines(block, 0, media)); continue; }
            foreach (var row in Descendants(block).Where(n => Type(n) == "tableRow"))
            {
                var cells = (row["content"] as JsonArray)?.Where(c => Type(c) is "tableCell" or "tableHeader").ToList();
                if (cells == null || cells.Count == 0) continue;
                if (cells.All(c => Type(c) == "tableHeader")) continue; // "항목 | 설명" 머리줄
                string label = InlineText(cells[0]).Trim();
                string panel = Descendants(cells[0]).FirstOrDefault(n => Type(n) == "panel")?["attrs"]?["panelType"]?.ToString() ?? "";
                var lines = cells.Skip(1).SelectMany(c => BlockLines(c, 0, media)).ToList();
                result.Add(new(label, panel, lines));
            }
        }
        if (loose.Count > 0) result.Insert(0, new("", "", loose));
        return result;
    }

    private static List<string> BodyLines(JsonNode body) =>
        body is JsonValue v ? v.ToString().Replace("\r\n", "\n").Split('\n').ToList()
                            : (body?["content"] as JsonArray ?? new JsonArray()).SelectMany(b => BlockLines(b, 0)).ToList();

    /// <summary>문서 덩어리 → 화면용 줄. 글머리표는 "• ", 이미지는 media 에 모으고 "[이미지 n]" (media 가 null 이면 "[이미지]").</summary>
    private static IEnumerable<string> BlockLines(JsonNode n, int depth, List<JsonNode> media = null)
    {
        switch (Type(n))
        {
            case "paragraph":
            case "heading":
                foreach (var line in InlineText(n).Split('\n'))
                    if (line.Trim().Length > 0) yield return new string(' ', depth * 2) + line.TrimEnd();
                break;
            case "listItem":
                bool first = true;
                foreach (var child in n["content"] as JsonArray ?? new JsonArray())
                {
                    if (first && Type(child) == "paragraph")
                    {
                        yield return new string(' ', depth * 2) + "• " + InlineText(child).Replace("\n", " ").Trim();
                        first = false;
                        continue;
                    }
                    foreach (var l in BlockLines(child, depth + 1, media)) yield return l;
                }
                break;
            case "mediaSingle":
            case "mediaGroup":
            case "media":
                if (media == null) { yield return new string(' ', depth * 2) + "[이미지]"; break; }
                media.Add(n.DeepClone());
                yield return new string(' ', depth * 2) + ImageLine(media.Count);
                break;
            case "rule":
                break;
            default: // doc, bulletList, orderedList, panel, tableCell, blockquote, codeBlock …
                if (Type(n) == "codeBlock") { foreach (var l in InlineText(n).Split('\n')) yield return l; break; }
                foreach (var child in n["content"] as JsonArray ?? new JsonArray())
                    foreach (var l in BlockLines(child, depth, media)) yield return l;
                break;
        }
    }

    /// <summary>문단 안 글자만 이어 붙인다 (멘션·이모지·링크 포함, 줄바꿈 = \n).</summary>
    private static string InlineText(JsonNode n)
    {
        var sb = new StringBuilder();
        foreach (var d in Descendants(n))
        {
            switch (Type(d))
            {
                case "text": sb.Append(d["text"]?.ToString()); break;
                case "hardBreak": sb.Append('\n'); break;
                case "mention": sb.Append(d["attrs"]?["text"]?.ToString()); break;
                case "emoji": sb.Append(d["attrs"]?["text"]?.ToString() ?? d["attrs"]?["shortName"]?.ToString()); break;
                case "inlineCard": sb.Append(d["attrs"]?["url"]?.ToString()); break;
                case "date":
                    if (long.TryParse(d["attrs"]?["timestamp"]?.ToString(), out long ms))
                        sb.Append(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("yyyy-MM-dd"));
                    break;
            }
        }
        return sb.ToString();
    }

    private static string Type(JsonNode n) => n is JsonObject o && o["type"] is JsonValue v ? v.GetValue<string>() : "";

    private static IEnumerable<JsonNode> Descendants(JsonNode n)
    {
        if (n == null) yield break;
        yield return n;
        if (n["content"] is JsonArray arr)
            foreach (var c in arr)
                foreach (var d in Descendants(c)) yield return d;
    }

    private static JsonObject BulletItem(string line) => new()
    {
        ["type"] = "listItem",
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "paragraph",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = line }),
        }),
    };

    private static JsonObject Bullets(IEnumerable<string> lines) => new()
    {
        ["type"] = "bulletList",
        ["content"] = new JsonArray(lines.Select(l => (JsonNode)BulletItem(l)).ToArray()),
    };

    /// <summary>Jira Cloud 문서 형식 (Atlassian Document Format): 줄마다 문단 하나.</summary>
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
