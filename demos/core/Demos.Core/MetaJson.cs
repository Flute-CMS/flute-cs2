using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Demos.Core;

/// Metadata JSON as the Metamod build writes it (nlohmann::json::dump(4)): keys sorted, 4-space
/// indent, raw UTF-8. Backends parse JSON, so this only keeps diffs between frameworks readable.
public static class MetaJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 4,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Dump(JsonNode node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            Write(writer, node);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                // nlohmann::json keeps objects in a std::map: byte order of the (ASCII) keys.
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key);
                    Write(writer, value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                // The BCL encoders escape every non-BMP character (emoji → 👾); nlohmann
                // writes raw UTF-8 and escapes only '"', '\' and control characters.
                writer.WriteRawValue(Quote(s), skipInputValidation: true);
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    private static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case < ' ': sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)); break;
                default: sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// The managed frameworks hand us UTF-16 strings; invalid UTF-8 from the engine already arrives as
    /// U+FFFD, and a broken surrogate pair cannot be encoded at all. Drop both — the Metamod build
    /// strips invalid byte sequences the same way.
    public static string Sanitize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        StringBuilder? sb = null;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var keep = c != '�' && c != '\0';
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb?.Append(c).Append(s[i + 1]);
                    i++;
                    continue;
                }
                keep = false;
            }
            else if (char.IsLowSurrogate(c))
            {
                keep = false;
            }

            if (!keep)
            {
                sb ??= new StringBuilder(s, 0, i, s.Length);
                continue;
            }
            sb?.Append(c);
        }
        return sb?.ToString() ?? s;
    }
}
