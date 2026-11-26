namespace SessionDock.Core;

/// <summary>
/// 칸 하나에 보여줄 세션의 모습.
/// </summary>
public sealed record SlotView(
    int SlotNumber,
    AgentKind Agent,
    string? Title,
    SessionState State,
    string ProjectName)
{
    public const string UntitledText = "새 세션";

    /// <summary>
    /// 앱이 이 세션의 제목을 만들었는지.
    /// </summary>
    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);

    /// <summary>
    /// 키에 보여줄 제목. 앱이 아직 제목을 만들지 않은 세션은 "새 세션"이다.
    /// </summary>
    public string DisplayTitle
    {
        get
        {
            if (!HasTitle)
            {
                return UntitledText;
            }

            return Title!;
        }
    }
}
