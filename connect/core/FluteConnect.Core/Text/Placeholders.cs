using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FluteConnect.Core.Text;

/// {placeholder} substitution for console commands.
///
/// The site substitutes what it knows before delivery (PROTOCOL.md §4.1: {steamid}, {steam2},
/// {steam32}, {name}/{player}, …). Only the server knows live values — {slot} and {userid} exist while
/// the player is connected and change on reconnect — so those are filled here, at execution time on
/// the game thread. The site's own names are filled too when still present (older site, or an
/// integration template written in the same vocabulary).
///
/// Every substituted value is sanitised for the console: a player named `x"; quit; "` must not be
/// able to append commands to a line the site wrote. The template itself is trusted.
public static partial class Placeholders
{
    [GeneratedRegex(@"\{([a-z0-9_]+)\}")]
    private static partial Regex Token();

    /// `slot`, `userId` and `name` are null for a player who is not on the server.
    public static Dictionary<string, string> ForPlayer(ulong steamId, int? slot = null, int? userId = null, string? name = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["steamid"] = steamId.ToString(CultureInfo.InvariantCulture),
            ["steam2"] = SteamId.ToSteam2(steamId),
            ["steam32"] = SteamId.ToSteam3(steamId),
        };

        if (slot is { } s && userId is { } u)
        {
            values["slot"] = s.ToString(CultureInfo.InvariantCulture);
            values["userid"] = u.ToString(CultureInfo.InvariantCulture);
            values["name"] = name ?? "";
            values["player"] = name ?? "";
            values["online"] = "";
        }

        return values;
    }

    /// Placeholders that only exist while the player is on the server.
    public static bool NeedsOnline(IEnumerable<string> unresolved)
        => unresolved.Any(p => p is "slot" or "userid" or "online");

    /// Replaces {key} with values[key] (sanitised). Unknown placeholders are left intact so a typo is
    /// visible in the ack message instead of silently running a different command.
    public static string Apply(string template, IReadOnlyDictionary<string, string> values)
        => Token().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var v) ? SanitizeArg(v) : m.Value);

    /// Placeholders of the template that `values` cannot fill — the command needs a value we don't have
    /// (e.g. {userid} of an offline player) and must not run. Read from the template, never from Apply's
    /// output: a player named `{steamid}` must not stop a line from running.
    public static IReadOnlyList<string> Unresolved(string template, IReadOnlyDictionary<string, string>? values = null)
        => Token().Matches(template).Select(m => m.Groups[1].Value).Where(k => values?.ContainsKey(k) != true).Distinct().ToList();

    /// Strips everything the console treats as syntax: quotes, command separators, line breaks,
    /// control chars, `//` comments that would swallow the rest of the line, and braces, so a value
    /// never reads as a placeholder of its own.
    public static string SanitizeArg(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '"' or ';' or '\'' or '\\' or '{' or '}' || char.IsControl(ch)) continue;
            sb.Append(ch);
        }

        var s = sb.ToString();
        while (s.Contains("//", StringComparison.Ordinal)) s = s.Replace("//", "/", StringComparison.Ordinal);
        return s.Trim();
    }

    /// A text from the site (reason, moderator, player name) on its way into a console line or a file:
    /// control characters become spaces, runs of spaces one, cut to `max` chars, never inside a surrogate pair.
    public static string SiteText(string? text, int max)
    {
        var chars = (text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray();
        var s = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > max) s = s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)].TrimEnd();
        return s;
    }
}

public static class SteamId
{
    private const ulong Base = 76561197960265728UL;

    public static uint AccountId(ulong steamId64) => (uint)(steamId64 - Base);

    public static string ToSteam2(ulong steamId64)
    {
        var account = AccountId(steamId64);
        return $"STEAM_1:{account & 1}:{account >> 1}";
    }

    public static string ToSteam3(ulong steamId64) => $"[U:1:{AccountId(steamId64)}]";

    public static bool IsValid64(ulong steamId64) => steamId64 > Base && steamId64 < Base + uint.MaxValue;
}
