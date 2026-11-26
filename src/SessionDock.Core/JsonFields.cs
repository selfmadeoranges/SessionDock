using System.Text.Json;

namespace SessionDock.Core;

/// <summary>
/// 앱이 남긴 JSON에서 값을 꺼낸다. 필드가 없거나 형식이 다르면 기본값을 돌려준다.
/// </summary>
internal static class JsonFields
{
    public static string? String(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    public static long Int64(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
        {
            return number;
        }

        return 0;
    }

    public static bool Bool(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// JSON 객체로 읽을 수 없으면 null을 돌려준다.
    /// </summary>
    public static JsonDocument? ParseObject(string text)
    {
        try
        {
            JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
