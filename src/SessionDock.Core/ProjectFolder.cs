namespace SessionDock.Core;

/// <summary>
/// 세션이 작업하는 폴더 경로에서 키에 보여줄 프로젝트 이름을 뽑는다.
/// </summary>
internal static class ProjectFolder
{
    // worktree 세션은 저장소 안의 .claude\worktrees\<이름> 폴더에서 돈다. 이때는 저장소 폴더 이름을 쓴다.
    private static readonly string[] WorktreeMarkers = { @"\.claude\worktrees\", "/.claude/worktrees/" };

    public static string NameOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        string folder = path;
        foreach (string marker in WorktreeMarkers)
        {
            int index = folder.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                folder = folder.Substring(0, index);
                break;
            }
        }

        folder = folder.TrimEnd('\\', '/');
        int lastSeparator = folder.LastIndexOfAny(new[] { '\\', '/' });
        if (lastSeparator >= 0)
        {
            return folder.Substring(lastSeparator + 1);
        }

        return folder;
    }
}
