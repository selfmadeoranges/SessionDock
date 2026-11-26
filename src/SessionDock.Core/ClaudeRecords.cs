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
    long UpdatedAt)
{
    public bool IsInteractive => Kind == "interactive";

    public bool IsBusy => Status == "busy";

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
            JsonFields.Int64(root, "updatedAt"));
    }
}

/// <summary>
/// Claude 데스크톱 앱 Code 탭의 세션 메타데이터 파일(local_&lt;uuid&gt;.json) 하나.
/// </summary>
internal sealed record ClaudeMetadataRecord(
    string SessionId,
    string? Title,
    string? OriginCwd,
    string? Cwd,
    bool IsArchived,
    long LastActivityAt)
{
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
            JsonFields.String(root, "title"),
            JsonFields.String(root, "originCwd"),
            JsonFields.String(root, "cwd"),
            JsonFields.Bool(root, "isArchived"),
            JsonFields.Int64(root, "lastActivityAt"));
    }
}
