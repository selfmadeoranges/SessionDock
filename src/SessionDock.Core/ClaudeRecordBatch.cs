namespace SessionDock.Core;

/// <summary>
/// 한 번에 핵심 로직에 넘기는 Claude 쪽 원본 묶음.
/// </summary>
public sealed class ClaudeRecordBatch
{
    /// <summary>
    /// 이 묶음을 모은 시각(유닉스 밀리초). 중단을 판단할 때 응답 끝 기록을 얼마나 기다렸는지 재는 데 쓴다.
    /// </summary>
    public long Now { get; init; }

    /// <summary>
    /// 지난번 이후 hook 기록기가 남긴 이벤트 줄. 비동기 hook이라 줄 순서가 실제 순서와 다를 수 있어서,
    /// 핵심 로직이 각 줄의 time 값으로 다시 정렬한다.
    /// </summary>
    public IReadOnlyList<string> HookEvents { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 살아 있는 프로세스의 세션 프로세스 파일 내용 전부. 여기 없는 세션은 프로세스가 끝난 것으로 본다.
    /// </summary>
    public IReadOnlyList<string> LiveProcessFiles { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 지난번 이후 새로 생기거나 바뀐 Code 탭 메타데이터 파일 내용.
    /// </summary>
    public IReadOnlyList<string> ChangedMetadataFiles { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 사라진(삭제된) 메타데이터 파일의 세션 id(local_...).
    /// </summary>
    public IReadOnlyList<string> RemovedMetadataSessionIds { get; init; } = Array.Empty<string>();
}
