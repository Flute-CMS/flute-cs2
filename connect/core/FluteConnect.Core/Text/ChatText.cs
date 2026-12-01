using System.Text;
using System.Text.RegularExpressions;

namespace FluteConnect.Core.Text;

/// {colour} tokens → CS2 chat control characters. The codes are the engine's, not a framework's,
/// so the same table serves CounterStrikeSharp, SwiftlyS2 and the native port.
public static partial class ChatText
{
    private static readonly Dictionary<string, char> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["default"] = '\x01', ["white"] = '\x01',
        ["darkred"] = '\x02',
        ["team"] = '\x03',
        ["green"] = '\x04',
        ["lightgreen"] = '\x05', ["olive"] = '\x05',
        ["lime"] = '\x06',
        ["red"] = '\x07',
        ["grey"] = '\x08', ["gray"] = '\x08',
        ["yellow"] = '\x09',
        ["silver"] = '\x0A', ["bluegrey"] = '\x0A',
        ["blue"] = '\x0B', ["lightblue"] = '\x0B',
        ["darkblue"] = '\x0C',
        ["purple"] = '\x0E', ["magenta"] = '\x0E',
        ["lightred"] = '\x0F',
        ["gold"] = '\x10', ["orange"] = '\x10',
    };

    [GeneratedRegex(@"\{([a-zA-Z]+)\}")]
    private static partial Regex Token();

    /// Renders colour tokens. The engine swallows a colour code at the very start of a message
    /// (so "{green}[Flute]" comes out white) — hence the leading space whenever the text starts
    /// with a control character. Unknown {tokens} are left as typed.
    public static string Render(string text)
    {
        var rendered = Token().Replace(text, m => Colors.TryGetValue(m.Groups[1].Value, out var c) ? c.ToString() : m.Value);
        return rendered.Length > 0 && rendered[0] < ' ' ? " " + rendered : rendered;
    }

    /// Plain text for consoles, logs and centre text.
    public static string Strip(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in Token().Replace(text, m => Colors.ContainsKey(m.Groups[1].Value) ? "" : m.Value))
            if (ch >= ' ' || ch == '\n') sb.Append(ch);
        return sb.ToString();
    }
}
