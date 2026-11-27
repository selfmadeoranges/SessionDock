using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SessionDock.Core.Tests;

/// <summary>
/// 실제 Codex 파일의 구조를 본뜬 테스트용 샘플. 키 이름과 값의 종류는 실제 파일과 같고, 값은 가짜다. 대화 내용은 넣지 않는다.
/// - rollout 기록: %USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-*.jsonl
/// - 제목 색인: %USERPROFILE%\.codex\session_index.jsonl
/// 시각은 <see cref="ClaudeFiles.BaseTime"/>에서 분 단위로 더해 쓴다. 그래야 Claude 샘플과 활동 순서를 비교할 수 있다.
/// </summary>
internal static class CodexFiles
{
    // Codex(serde_json)처럼 따옴표는 \"로 적고 한글은 그대로 둔다.
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 처음부터 읽은 rollout 줄. 수집기가 처음 보는 파일, 또는 압축이 풀려 다시 나타난 파일을 읽은 경우다.
    /// </summary>
    public static CodexRolloutLines ReadFromStart(string file, params string[] lines)
    {
        return new CodexRolloutLines(file, true, lines);
    }

    /// <summary>
    /// 지난번 이후 rollout 파일 끝에 새로 붙은 줄.
    /// </summary>
    public static CodexRolloutLines ReadAppended(string file, params string[] lines)
    {
        return new CodexRolloutLines(file, false, lines);
    }

    public static string Timestamp(int minute)
    {
        return DateTimeOffset.FromUnixTimeMilliseconds(ClaudeFiles.Minutes(minute))
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// rollout 첫 줄. 데스크톱 앱 스레드는 source가 "vscode", thread_source가 "user"다.
    /// </summary>
    public static string SessionMeta(
        string threadId,
        int minute,
        string cwd = @"C:\git\SessionDock",
        object? source = null,
        string? threadSource = "user",
        string? originator = "Codex Desktop")
    {
        var payload = new Dictionary<string, object?>
        {
            ["session_id"] = threadId,
            ["id"] = threadId,
            ["timestamp"] = Timestamp(minute),
            ["cwd"] = cwd,
            ["runtime_workspace_roots"] = new[] { cwd },
            ["cli_version"] = "0.169.0-alpha.11.1",
            ["source"] = source ?? "vscode",
        };

        if (originator != null)
        {
            payload["originator"] = originator;
        }

        // 예전 기록에는 thread_source가 없다.
        if (threadSource != null)
        {
            payload["thread_source"] = threadSource;
        }

        payload["model_provider"] = "openai";
        payload["base_instructions"] = new Dictionary<string, object?> { ["text"] = "(지운 기본 지시문)" };
        payload["history_mode"] = "full";
        payload["context_window"] = new Dictionary<string, object?> { ["window_id"] = "window-1" };
        return Line(minute, "session_meta", payload);
    }

    /// <summary>
    /// 서브에이전트 스레드의 첫 줄. source가 문자열이 아니라 부모 스레드를 가리키는 객체다.
    /// </summary>
    public static string SubagentMeta(string threadId, string parentThreadId, int minute)
    {
        var source = new Dictionary<string, object?>
        {
            ["subagent"] = new Dictionary<string, object?>
            {
                ["thread_spawn"] = new Dictionary<string, object?>
                {
                    ["parent_thread_id"] = parentThreadId,
                    ["depth"] = 1,
                    ["agent_path"] = "/root/worker",
                    ["agent_nickname"] = "Sagan",
                    ["agent_role"] = null,
                },
            },
        };
        return SessionMeta(threadId, minute, source: source, threadSource: "subagent");
    }

    public static string TaskStarted(int minute, string turnId = "turn-1")
    {
        return Event(minute, new Dictionary<string, object?>
        {
            ["type"] = "task_started",
            ["turn_id"] = turnId,
            ["started_at"] = ClaudeFiles.Minutes(minute) / 1000,
            ["model_context_window"] = 258400,
            ["collaboration_mode_kind"] = "default",
        });
    }

    public static string TaskComplete(int minute, string turnId = "turn-1")
    {
        return Event(minute, new Dictionary<string, object?>
        {
            ["type"] = "task_complete",
            ["turn_id"] = turnId,
            ["last_agent_message"] = "(지운 응답)",
            ["started_at"] = ClaudeFiles.Minutes(minute) / 1000 - 60,
            ["completed_at"] = ClaudeFiles.Minutes(minute) / 1000,
            ["duration_ms"] = 60000,
            ["time_to_first_token_ms"] = 1500,
        });
    }

    public static string TurnAborted(int minute, string turnId = "turn-1")
    {
        return Event(minute, new Dictionary<string, object?>
        {
            ["type"] = "turn_aborted",
            ["turn_id"] = turnId,
            ["reason"] = "interrupted",
            ["started_at"] = ClaudeFiles.Minutes(minute) / 1000 - 60,
            ["completed_at"] = ClaudeFiles.Minutes(minute) / 1000,
            ["duration_ms"] = 60000,
        });
    }

    /// <summary>
    /// 턴 이벤트가 아닌 event_msg. 토큰 사용량을 알린다.
    /// </summary>
    public static string TokenCount(int minute)
    {
        return Event(minute, new Dictionary<string, object?>
        {
            ["type"] = "token_count",
            ["info"] = null,
        });
    }

    public static string ToolCall(int minute, string arguments = "{}")
    {
        return Line(minute, "response_item", new Dictionary<string, object?>
        {
            ["type"] = "function_call",
            ["name"] = "example_tool",
            ["arguments"] = arguments,
            ["call_id"] = "call-1",
        });
    }

    public static string ToolResult(int minute)
    {
        return Line(minute, "response_item", new Dictionary<string, object?>
        {
            ["type"] = "function_call_output",
            ["call_id"] = "call-1",
            ["output"] = "(가짜 도구 결과)",
        });
    }

    /// <summary>
    /// 앱에서 스레드를 열 때 덧붙는 event_msg. 턴이 아니다.
    /// </summary>
    public static string ThreadSettingsApplied(int minute)
    {
        return Event(minute, new Dictionary<string, object?>
        {
            ["type"] = "thread_settings_applied",
            ["thread_settings"] = new Dictionary<string, object?> { ["model"] = "gpt-5" },
        });
    }

    /// <summary>
    /// 에이전트 응답 한 줄(response_item). 내용에 이벤트 이름이 들어 있어도 이벤트가 아니다.
    /// </summary>
    public static string AgentMessage(int minute, string text)
    {
        return Line(minute, "response_item", new Dictionary<string, object?>
        {
            ["type"] = "message",
            ["role"] = "assistant",
            ["content"] = new[] { new Dictionary<string, object?> { ["type"] = "output_text", ["text"] = text } },
        });
    }

    /// <summary>
    /// 사용자 메시지와 입력 출처. 본문은 테스트에서 만든 가짜 값만 쓴다.
    /// </summary>
    public static string UserMessage(int minute, string text, string? provenance = "user")
    {
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "message",
            ["role"] = "user",
            ["content"] = new[] { new Dictionary<string, object?> { ["type"] = "input_text", ["text"] = text } },
        };
        if (provenance != null)
        {
            payload["internal_chat_message_metadata_passthrough"] = new Dictionary<string, object?>
            {
                ["content_item_metadata"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["provenance"] = new Dictionary<string, object?> { ["type"] = provenance },
                    },
                },
            };
        }

        return Line(minute, "response_item", payload);
    }

    public static string IndexLine(string threadId, string threadName, int minute)
    {
        var line = new Dictionary<string, object?>
        {
            ["id"] = threadId,
            ["thread_name"] = threadName,
            ["updated_at"] = Timestamp(minute),
        };
        return JsonSerializer.Serialize(line, Options);
    }

    private static string Event(int minute, Dictionary<string, object?> payload)
    {
        return Line(minute, "event_msg", payload);
    }

    private static string Line(int minute, string type, Dictionary<string, object?> payload)
    {
        var line = new Dictionary<string, object?>
        {
            ["timestamp"] = Timestamp(minute),
            ["ordinal"] = minute,
            ["type"] = type,
            ["payload"] = payload,
        };
        return JsonSerializer.Serialize(line, Options);
    }
}
