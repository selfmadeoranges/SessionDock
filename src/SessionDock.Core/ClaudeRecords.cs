using System.Text.Json;

namespace SessionDock.Core;

/// <summary>
/// Claude 세션 프로세스 파일(%USERPROFILE%\.claude\sessions\&lt;pid&gt;.json) 하나.
/// 문서가 없는 내부 파일이라 쓰는 필드만 읽는다(ADR 0002).
/// </summary>
internal sealed record ClaudeProcessRecord(
    string CliSessionId,
    string? HostSessionId,
    string Kind,
    string Status,
    string Cwd,
    string? Name,
    long StartedAt,
    long UpdatedAt,
    long StatusUpdatedAt)
{
    // status 값: "busy"(턴 진행 중), "waiting"(권한 승인이나 질문의 답을 기다림), "idle"(턴이 끝남).
    // "waiting"은 처음 조사 때 보이지 않았고, 사람을 기다리는 동안에만 나타난다(2026-11-26 확인).
    public const string BusyStatus = "busy";
    public const string WaitingStatus = "waiting";

    public bool IsInteractive => Kind == "interactive";

    /// <summary>
    /// 데스크톱 앱 세션은 Code 탭 메타데이터와 같은 local_ id로, 터미널 세션은 CLI 세션 id로 묶는다.
    /// </summary>
    public string SessionKey => HostSessionId ?? CliSessionId;

    public static ClaudeProcessRecord? Parse(string text)
    {
        using JsonDocument? document = JsonFields.ParseObject(text);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        string? sessionId = JsonFields.String(root, "sessionId");
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        return new ClaudeProcessRecord(
            sessionId,
            JsonFields.String(root, "hostSessionId"),
            JsonFields.String(root, "kind") ?? "",
            JsonFields.String(root, "status") ?? "",
            JsonFields.String(root, "cwd") ?? "",
            JsonFields.String(root, "name"),
            JsonFields.Int64(root, "startedAt"),
            JsonFields.Int64(root, "updatedAt"),
            JsonFields.Int64(root, "statusUpdatedAt"));
    }
}

/// <summary>
/// hook 기록기(SessionDock.Hook)가 이벤트 파일에 남긴 한 줄. 필드 이름은 Claude Code hook 입력과 같고,
/// time은 기록기가 시작된 시각(밀리초)이다.
/// </summary>
internal sealed record ClaudeHookEvent(long Time, string CliSessionId, string EventName, string? ToolName)
{
    public static ClaudeHookEvent? Parse(string line)
    {
        using JsonDocument? document = JsonFields.ParseObject(line);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        string? sessionId = JsonFields.String(root, "session_id");
        string? eventName = JsonFields.String(root, "hook_event_name");
        if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(eventName))
        {
            return null;
        }

        return new ClaudeHookEvent(
            JsonFields.Int64(root, "time"),
            sessionId,
            eventName,
            JsonFields.String(root, "tool_name"));
    }
}

/// <summary>
/// Claude 데스크톱 앱 Code 탭의 세션 메타데이터 파일(local_&lt;uuid&gt;.json) 하나.
/// </summary>
internal sealed record ClaudeMetadataRecord(
    string SessionId,
    string? CliSessionId,
    string? Title,
    string? OriginCwd,
    string? Cwd,
    bool IsArchived,
    long CreatedAt,
    long LastActivityAt,
    long LastFocusedAt)
{
    /// <summary>
    /// Claude 데스크톱 앱에서 Code 탭 세션을 여는 링크. 앱이 자기 세션 링크로 내놓는 형식이다(2026-11-26 확인).
    /// </summary>
    public static string AppLinkFor(string sessionId)
    {
        return "claude://claude.ai/epitaxy/" + sessionId;
    }

    public static ClaudeMetadataRecord? Parse(string text)
    {
        using JsonDocument? document = JsonFields.ParseObject(text);
        if (document == null)
        {
            return null;
        }

        JsonElement root = document.RootElement;
        string? sessionId = JsonFields.String(root, "sessionId");
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        return new ClaudeMetadataRecord(
            sessionId,
            JsonFields.String(root, "cliSessionId"),
            JsonFields.String(root, "title"),
            JsonFields.String(root, "originCwd"),
            JsonFields.String(root, "cwd"),
            JsonFields.Bool(root, "isArchived"),
            JsonFields.Int64(root, "createdAt"),
            JsonFields.Int64(root, "lastActivityAt"),
            JsonFields.Int64(root, "lastFocusedAt"));
    }
}
