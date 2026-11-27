using System.Text.Json;

namespace SessionDock.Core.Tests;

/// <summary>
/// 실제 Claude 파일의 구조를 본뜬 테스트용 샘플. 키 이름은 실제 파일과 같고, 값은 가짜다.
/// - 세션 프로세스 파일: %USERPROFILE%\.claude\sessions\&lt;pid&gt;.json
/// - Code 탭 메타데이터: ...\claude-code-sessions\&lt;account&gt;\&lt;org&gt;\local_&lt;uuid&gt;.json
/// </summary>
internal static class ClaudeFiles
{
    // 2026-11-26 무렵의 밀리초 시각. 테스트에서는 여기에 분 단위로 더해 쓴다.
    public const long BaseTime = 1_795_600_000_000;

    public static long Minutes(int minutes)
    {
        return BaseTime + minutes * 60_000L;
    }

    public static string Process(
        string cliSessionId,
        string? hostSessionId,
        string status = "idle",
        string kind = "interactive",
        string cwd = @"C:\git\SessionDock",
        string? name = null,
        int updatedMinute = 0,
        int? statusSecond = null,
        int startedMinute = 0)
    {
        long statusUpdatedAt = statusSecond.HasValue ? BaseTime + statusSecond.Value * 1000L : Minutes(updatedMinute);
        var file = new Dictionary<string, object?>
        {
            ["pid"] = 1234,
            ["sessionId"] = cliSessionId,
            ["cwd"] = cwd,
            ["startedAt"] = Minutes(startedMinute),
            ["procStart"] = "134401242177706716",
            ["version"] = "2.1.330",
            ["peerProtocol"] = 1,
            ["peerFeatures"] = new[] { "notify_idle" },
            ["kind"] = kind,
            ["entrypoint"] = hostSessionId == null ? "cli" : "claude-desktop",
            ["hostSessionId"] = hostSessionId,
            ["name"] = name,
            ["updatedAt"] = Minutes(updatedMinute),
            ["status"] = status,
            ["statusUpdatedAt"] = statusUpdatedAt,
        };
        return JsonSerializer.Serialize(file);
    }

    /// <summary>
    /// hook 기록기(SessionDock.Hook)가 이벤트 파일에 남기는 한 줄. 필드 이름은 Claude hook 입력과 같고 time만 더했다.
    /// </summary>
    public static string Hook(string cliSessionId, string eventName, string? toolName = null, int timeSecond = 0)
    {
        var line = new Dictionary<string, object?>
        {
            ["time"] = BaseTime + timeSecond * 1000L,
            ["session_id"] = cliSessionId,
            ["hook_event_name"] = eventName,
            ["tool_name"] = toolName,
        };
        return JsonSerializer.Serialize(line);
    }

    public static string Metadata(
        string sessionId,
        string? title,
        int lastActivityMinute,
        string originCwd = @"C:\git\SessionDock",
        string? cwd = null,
        bool isArchived = false,
        string? spawnedFromSessionId = null,
        int? lastFocusedSecond = null,
        int? createdMinute = null)
    {
        long lastFocusedAt = lastFocusedSecond.HasValue ? BaseTime + lastFocusedSecond.Value * 1000L : Minutes(lastActivityMinute);
        var file = new Dictionary<string, object?>
        {
            ["sessionId"] = sessionId,
            ["cliSessionId"] = "cli-" + sessionId,
            ["cwd"] = cwd ?? originCwd,
            ["originCwd"] = originCwd,
            ["title"] = title,
            ["titleSource"] = "auto",
            ["isArchived"] = isArchived,
            ["createdAt"] = Minutes(createdMinute ?? lastActivityMinute - 1),
            ["lastActivityAt"] = Minutes(lastActivityMinute),
            ["lastFocusedAt"] = lastFocusedAt,
            ["completedTurns"] = 3,
            ["model"] = "claude-opus-5-5",
        };

        if (spawnedFromSessionId != null)
        {
            file["spawnedFrom"] = new Dictionary<string, object?>
            {
                ["sessionId"] = spawnedFromSessionId,
                ["sideSession"] = true,
                ["wakeParent"] = true,
            };
        }

        return JsonSerializer.Serialize(file);
    }
}
