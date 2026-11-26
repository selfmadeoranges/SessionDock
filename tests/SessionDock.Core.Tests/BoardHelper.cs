namespace SessionDock.Core.Tests;

internal static class BoardHelper
{
    public static SessionBoard BoardWithSlots(int slotCount)
    {
        var board = new SessionBoard();
        board.SetSlotCount(slotCount);
        return board;
    }

    public static void Apply(
        SessionBoard board,
        string[]? processes = null,
        string[]? metadata = null,
        string[]? removed = null,
        string[]? hooks = null,
        int nowSecond = 0)
    {
        board.ApplyClaude(new ClaudeRecordBatch
        {
            Now = ClaudeFiles.BaseTime + nowSecond * 1000L,
            LiveProcessFiles = processes ?? Array.Empty<string>(),
            ChangedMetadataFiles = metadata ?? Array.Empty<string>(),
            RemovedMetadataSessionIds = removed ?? Array.Empty<string>(),
            HookEvents = hooks ?? Array.Empty<string>(),
        });
    }

    public static string?[] Titles(SessionBoard board)
    {
        return board.Slots.Select(slot => slot.IsEmpty ? null : slot.DisplayTitle).ToArray();
    }

    public static SessionState[] States(SessionBoard board)
    {
        return board.Slots.Select(slot => slot.State).ToArray();
    }
}
