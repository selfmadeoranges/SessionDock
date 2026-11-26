using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// 기기 없이 키 모습을 확인할 때 그리는 예시(--render-samples). 실제 세션과는 관계없다.
/// </summary>
internal static class ExampleSessions
{
    public static IEnumerable<(string Name, SlotView View, bool Lit)> All()
    {
        var working = new SlotView(1, AgentKind.Claude, "플러그인 뼈대 확인용 예시 세션인데 제목이 길어서 세 줄을 넘으면 잘려요", SessionState.Working, "SessionDock");

        yield return ("1-working-lit", working, true);
        yield return ("2-working-dim", working, false);
        yield return ("3-done", new SlotView(3, AgentKind.Codex, "카메라 SDK 빌드 오류 확인", SessionState.Done, "sample-project"), true);
        yield return ("4-needs-input", new SlotView(4, AgentKind.Claude, "Stream Dock 세션 키 디자인", SessionState.NeedsInput, "SessionDock"), true);
        yield return ("5-idle-untitled", new SlotView(5, AgentKind.Claude, null, SessionState.Idle, "sample-project"), true);
        yield return ("6-empty", SlotView.Empty(6), true);
    }
}
