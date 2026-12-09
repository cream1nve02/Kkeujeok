using System.Globalization;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using Kkeujeok.Model;

namespace Kkeujeok.Ai;

/// <summary>
/// 받아쓰기 텍스트 → 회의록 (요약, 결정 사항, 할 일, 주제별 정리, 남은 질문).
/// Claude API 를 구조화 출력(JSON 스키마)으로 호출해 항상 같은 모양의 결과를 받는다.
/// 인증은 SDK 기본값: `ant auth login` 으로 로그인한 프로필 또는 ANTHROPIC_API_KEY 환경변수.
/// </summary>
internal static class MeetingSummarizer
{
    private const string ModelId = "claude-opus-5-5";

    private const string SystemPrompt =
        """
        너는 회의 기록을 정리하는 비서다. 입력은 음성인식(Whisper)으로 받아쓴 한국어 회의 내용이며,
        "[hh:mm:ss] 문장" 형식의 줄로 되어 있다. 화자 구분은 없고, 인식 오류(비슷한 발음의 엉뚱한 단어,
        반복, 무음 구간의 헛 인식)가 섞여 있을 수 있다. 문맥상 명백한 인식 오류는 바로잡아 정리하되,
        녹음에 없는 내용을 지어내지 마라.

        작성 규칙:
        - 모든 내용은 한국어로, 짧고 명확한 문장으로 쓴다.
        - title: 회의 내용을 대표하는 20자 안팎의 제목.
        - summary: 회의 전체를 3~5문장으로.
        - decisions: 회의에서 확정된 것만. 논의만 하고 정하지 않은 것은 open_questions 로.
        - action_items: 누군가 하기로 한 일. task 는 할 일 목록에 그대로 넣을 수 있게 동사로 끝나는 한 줄.
          owner 는 이름이나 호칭이 언급됐을 때만, 아니면 빈 문자열.
          due 는 기한이 언급됐을 때만 YYYY-MM-DD (회의 날짜 기준으로 "다음 주 금요일" 같은 표현을 계산), 아니면 빈 문자열.
        - topics: 논의된 주제별로 heading 과 핵심 내용 points.
        - 해당 내용이 없으면 빈 배열.
        - 회의가 아닌 녹음(혼잣말, 강의, 영상 소리 등)이어도 같은 형식으로 내용을 정리한다.
        """;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<MeetingNotes> SummarizeAsync(string transcript, Meeting meeting, CancellationToken ct)
    {
        AnthropicClient client = new();

        var korean = new CultureInfo("ko-KR");
        string userText =
            $"회의 날짜: {meeting.StartedAt.ToString("yyyy-MM-dd (dddd) HH:mm", korean)}\n" +
            $"녹음 길이: {meeting.DurationText}\n\n" +
            $"<transcript>\n{transcript}\n</transcript>";

        var response = await client.Messages.Create(new MessageCreateParams
        {
            Model = ModelId,
            MaxTokens = 16000,
            System = SystemPrompt,
            OutputConfig = new OutputConfig
            {
                // 요약/정리 작업이라 깊은 추론은 필요 없다: 중간 정도로 비용과 속도를 아낀다
                Effort = Effort.Medium,
                Format = new JsonOutputFormat { Schema = BuildSchema() },
            },
            Messages = [new UserMessageParam { Content = userText }],
        }, ct);

        if (response.StopReason == StopReason.MaxTokens)
            throw new InvalidOperationException("회의록이 너무 길어 중간에 잘렸습니다.");

        string json = string.Concat(response.Content
            .Select(b => b.Value)
            .OfType<TextBlock>()
            .Select(t => t.Text));
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException($"빈 응답을 받았습니다 (stop_reason: {response.StopReason}).");

        return JsonSerializer.Deserialize<MeetingNotes>(json, JsonOptions)
               ?? throw new InvalidOperationException("회의록 형식을 읽지 못했습니다.");
    }

    /// <summary>MeetingNotes 와 같은 모양의 JSON 스키마. 구조화 출력은 모든 필드 required + additionalProperties:false.</summary>
    private static Dictionary<string, JsonElement> BuildSchema()
    {
        var str = new { type = "string" };
        var strList = new { type = "array", items = str };
        var schema = new
        {
            type = "object",
            properties = new
            {
                title = str,
                summary = str,
                decisions = strList,
                action_items = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new { task = str, owner = str, due = str },
                        required = new[] { "task", "owner", "due" },
                        additionalProperties = false,
                    },
                },
                topics = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new { heading = str, points = strList },
                        required = new[] { "heading", "points" },
                        additionalProperties = false,
                    },
                },
                open_questions = strList,
            },
            required = new[] { "title", "summary", "decisions", "action_items", "topics", "open_questions" },
            additionalProperties = false,
        };

        var element = JsonSerializer.SerializeToElement(schema);
        return element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }

    /// <summary>예외를 사용자용 안내로 바꾼다 (인증 문제면 로그인 방법까지).</summary>
    public static string Explain(Exception ex)
    {
        string msg = ex.Message;
        bool authProblem = msg.Contains("auth", StringComparison.OrdinalIgnoreCase)
                           || msg.Contains("401")
                           || msg.Contains("api key", StringComparison.OrdinalIgnoreCase)
                           || msg.Contains("credential", StringComparison.OrdinalIgnoreCase);
        if (authProblem)
            return "Claude API 로그인이 필요합니다. 터미널에서 `ant auth login` 을 실행하거나 " +
                   "ANTHROPIC_API_KEY 환경변수를 설정한 뒤 [다시 시도]를 누르세요.\n(" + msg + ")";
        if (msg.Contains("credit balance", StringComparison.OrdinalIgnoreCase))
            return "Claude API 크레딧이 부족합니다. Console 의 Billing 에서 충전 후 [다시 시도].\n(" + msg + ")";
        return msg;
    }
}
