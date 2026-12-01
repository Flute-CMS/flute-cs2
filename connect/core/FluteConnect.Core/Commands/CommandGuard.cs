namespace FluteConnect.Core.Commands;

/// Blacklist check for console lines coming from the site. Every `;`/newline-separated statement is
/// checked, so `say hi; rcon_password x` cannot slip a forbidden command behind an allowed one.
/// Mirrored in metamod/src/core/text.cpp (FindBlocked); both run connect/tests/command-vectors.json.
public static class CommandGuard
{
    /// Commands that run other commands, load code or open the server: blocked whatever command_blacklist says.
    public static readonly IReadOnlyList<string> AlwaysBlocked =
    [
        "alias", "exec", "execifexists", "bind", "sv_cheats", "rcon_password", "rcon",
        "plugin_load", "plugin_unload", "meta", "css_plugins", "sw",
        "css_flute_setup", "sw_flute_setup", "mm_flute_setup",
    ];

    public static string? FindBlocked(string commandLine, IEnumerable<string> blacklist)
    {
        var rules = blacklist.Concat(AlwaysBlocked).Select(b => Normalize(b.Trim())).Where(b => b.Length > 0).Distinct().ToList();
        foreach (var raw in commandLine.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var statement = Normalize(raw);
            if (statement.Length == 0) continue;
            foreach (var rule in rules)
                if (statement == rule || statement.StartsWith(rule + " ", StringComparison.Ordinal))
                    return rule;
        }

        return null;
    }

    // The engine's tokenizer (CUtlBuffer::ParseToken) ends a token at any byte up to the space, at a quote and at
    // the break set {}()':, and skips a // comment: `exec"x"`, `quit(` and `quit<VT>` all run the first word.
    // ASCII-only lower-casing keeps this byte for byte the same as the native guard.
    private static string Normalize(string statement)
    {
        var comment = statement.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0) statement = statement[..comment];
        var chars = statement
            .Select(c => c <= ' ' || c is '\x7f' or '"' or '{' or '}' or '(' or ')' or '\'' or ':' ? ' ' : c is >= 'A' and <= 'Z' ? (char)(c + 32) : c)
            .ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
