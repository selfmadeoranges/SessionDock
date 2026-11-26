using System.Text;
using System.Text.Json;

// Claude Code hook 기록기. ~/.claude/settings.json의 hook이 비동기로 실행한다.
// stdin으로 받은 hook 입력에서 SessionDock이 쓰는 필드만 골라 이벤트 파일에 한 줄 덧붙인다.
// 프롬프트, 도구 입력과 결과는 남기지 않는다. 무슨 일이 있어도 Claude 작업을 막지 않도록 항상 0으로 끝낸다.

// 비동기 hook은 파일에 쓰이는 순서가 바뀔 수 있어서, 시작한 시각을 먼저 적어 둔다. 플러그인이 이 시각으로 정렬한다.
long startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

try
{
    string input;
    using (var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
    {
        input = reader.ReadToEnd();
    }

    using JsonDocument document = JsonDocument.Parse(input);
    JsonElement root = document.RootElement;

    var record = new Dictionary<string, object?>
    {
        ["time"] = startedAt,
        ["session_id"] = ReadString(root, "session_id"),
        ["hook_event_name"] = ReadString(root, "hook_event_name"),
        ["tool_name"] = ReadString(root, "tool_name"),
    };

    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionDock");
    Directory.CreateDirectory(folder);
    AppendLine(Path.Combine(folder, "claude-hook-events.jsonl"), JsonSerializer.Serialize(record));
}
catch (Exception)
{
    // 기록하지 못해도 Claude 작업은 계속된다.
}

return 0;

static string? ReadString(JsonElement root, string name)
{
    if (root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String)
    {
        return value.GetString();
    }

    return null;
}

// 여러 hook이 동시에 쓰면 줄이 섞이지 않도록, 쓰는 동안은 다른 기록기가 열지 못하게 한다(플러그인의 읽기는 허용).
// 다른 기록기가 쓰고 있으면 잠깐 기다렸다가 다시 시도한다.
static void AppendLine(string path, string line)
{
    byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
    for (int attempt = 0; attempt < 50; attempt++)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            stream.Write(bytes, 0, bytes.Length);
            return;
        }
        catch (IOException)
        {
            Thread.Sleep(10);
        }
    }
}
