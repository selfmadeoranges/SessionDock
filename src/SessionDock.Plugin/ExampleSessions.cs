using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// 01 티켓용 예시 세션. 실제 세션을 읽는 02 티켓에서 지운다.
/// 키 위치마다 다른 상태가 나오게 해서 네 가지 모습을 기기에서 한 번에 본다.
/// </summary>
internal static class ExampleSessions
{
    private static readonly SlotView[] Samples =
    {
        new(0, AgentKind.Claude, "플러그인 뼈대 확인용 예시 세션인데 제목이 길어서 세 줄을 넘으면 잘려요", SessionState.Working, "SessionDock"),
        new(0, AgentKind.Codex, "카메라 SDK 빌드 오류 확인", SessionState.Done, "sample-project"),
        new(0, AgentKind.Claude, "Stream Dock 세션 키 디자인", SessionState.NeedsInput, "SessionDock"),
        new(0, AgentKind.Claude, null, SessionState.Idle, "sample-project"),
    };

    public static SlotView For(int slotNumber)
    {
        SlotView sample = Samples[(slotNumber - 1) % Samples.Length];
        return sample with { SlotNumber = slotNumber };
    }
}
