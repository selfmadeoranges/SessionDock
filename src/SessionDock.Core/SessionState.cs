namespace SessionDock.Core;

/// <summary>
/// 세션이 지금 누구를 기다리는지 나타내는 값. 용어는 GLOSSARY.md를 따른다.
/// </summary>
public enum SessionState
{
    /// <summary>대기: 아무도 기다리지 않는다.</summary>
    Idle,

    /// <summary>작업중: 세션의 턴이 진행 중이다.</summary>
    Working,

    /// <summary>입력 필요: 에이전트가 권한 승인이나 질문의 답을 기다린다.</summary>
    NeedsInput,

    /// <summary>완료: 턴이 끝났지만 사람이 아직 확인하지 않았다.</summary>
    Done
}
