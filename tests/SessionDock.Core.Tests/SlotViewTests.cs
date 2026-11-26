namespace SessionDock.Core.Tests;

public class SlotViewTests
{
    [Fact]
    public void Titled_session_shows_its_title()
    {
        var view = new SlotView(1, AgentKind.Claude, "세션 키 디자인", SessionState.Working, "SessionDock");

        Assert.True(view.HasTitle);
        Assert.Equal("세션 키 디자인", view.DisplayTitle);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Untitled_session_shows_new_session(string? title)
    {
        var view = new SlotView(1, AgentKind.Codex, title, SessionState.Idle, "SessionDock");

        Assert.False(view.HasTitle);
        Assert.Equal("새 세션", view.DisplayTitle);
    }
}
