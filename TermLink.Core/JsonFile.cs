using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermLink.Core;

/// <summary>JSON 文件读写：统一 camelCase、宽松转义（中文不转 \uXXXX）、缩进输出。</summary>
public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path))
            return null;
        string json = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(json))
            return null;
        return JsonSerializer.Deserialize<T>(json, Options);
    }

    public static void Write<T>(string path, T value)
    {
        string json = JsonSerializer.Serialize(value, Options);
        AtomicFile.WriteAllText(path, json + Environment.NewLine);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
