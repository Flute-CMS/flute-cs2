using System.Text.Json;
using System.Text.Json.Serialization;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Config;

/// config.json. Adding a setting = a property here with its default. That's it: missing keys fall
/// back to these defaults on load and the file is re-saved with the full set on setup.
public sealed class ConnectConfig
{
    /// Flute site root, e.g. https://example.com (the plugin appends /api/v1/link/...).
    public string Url { get; set; } = "";
    /// Server token from the Flute admin panel (flute_srv_...). Never logged.
    public string Token { get; set; } = "";

    /// http:// shows the whole conversation to anyone on the way: refused unless switched on here.
    public bool AllowInsecureHttp { get; set; }

    /// Used until the site answers with next_sync; the site's value wins afterwards (clamped).
    public int SyncIntervalSeconds { get; set; } = 10;
    public int MinSyncIntervalSeconds { get; set; } = 3;
    public int MaxSyncIntervalSeconds { get; set; } = 120;
    public int HttpTimeoutSeconds { get; set; } = 10;
    public int MaxBackoffSeconds { get; set; } = 120;

    /// "en", "ru" or "uk" ("ua" works too): chat phrases and the menu locale asked from the site.
    public string Language { get; set; } = "en";
    public string ChatPrefix { get; set; } = "{green}[Flute]{default}";

    /// Raw console commands from the site. Off = only structured actions run.
    public bool AllowRawCommands { get; set; }
    /// Case-insensitive prefixes of console commands the site may never run (first token match), on top of
    /// CommandGuard.AlwaysBlocked, which this list cannot lift.
    public List<string> CommandBlacklist { get; set; } =
    [
        "rcon_password", "rcon", "sv_password", "quit", "exit", "_restart", "restart", "killserver",
        "exec", "alias", "sv_cheats", "writeid", "writeip",
        "meta", "css_plugins", "sw", "css_flute_setup", "sw_flute_setup", "mm_flute_setup",
    ];

    /// The bridge's own events forwarded to the site (PROTOCOL.md §6). Also available: "chat.message"
    /// (off by default — chat is personal data and chatty). Events of extension plugins are not listed here.
    public List<string> Events { get; set; } = ["player.join", "player.quit", "map.start"];

    /// "auto" (best available), "native" (framework menu), "chat" (plain chat list).
    public string MenuRenderer { get; set; } = "auto";

    /// Chat/console command names (without the framework prefix).
    public CommandNames Commands { get; set; } = new();

    /// Permission required for flute_setup/flute_status from a player (server console always may).
    public string AdminPermission { get; set; } = "@css/root";

    public bool Debug { get; set; }

    /// Keys this class does not know, the sections of the built-in modules among them (ModuleSections):
    /// kept as they are, so a setup that re-saves the file loses none of them.
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Sections { get; set; } = [];

    public bool IsConfigured => CheckUrl(Url, AllowInsecureHttp) is null && Token.Length > 0;

    /// null when the plugin may talk to this URL, else why not.
    public static string? CheckUrl(string url, bool allowHttp)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
            return "The URL must start with https://";
        if (u.Scheme == Uri.UriSchemeHttp && !allowHttp)
            return "http:// is refused: use https://, or set allow_insecure_http to true in config.json if the site is on this machine";
        return null;
    }
}

public sealed class CommandNames
{
    public string Link { get; set; } = "link";
    public string Balance { get; set; } = "balance";
    public string Login { get; set; } = "login";
    public string Menu { get; set; } = "menu";
    public string Settings { get; set; } = "settings";
}

public static class ConfigStore
{
    public const string FileName = "config.json";

    /// Loads config.json from dir, creating it with defaults when absent. A broken file is NOT
    /// overwritten (that would destroy a human's edits along with their typo): defaults are used
    /// and the parse error is reported through `error`.
    public static ConnectConfig Load(string dir, out string? error)
    {
        error = null;
        var path = Path.Combine(dir, FileName);
        try
        {
            if (!File.Exists(path))
            {
                var fresh = new ConnectConfig();
                Save(dir, fresh);
                return fresh;
            }

            return JsonSerializer.Deserialize<ConnectConfig>(File.ReadAllText(path), Json.File) ?? new ConnectConfig();
        }
        catch (JsonException ex)
        {
            error = $"{path}: line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1}: {ex.Message}";
            return new ConnectConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable/unwritable config dir must not keep the plugin from loading.
            error = $"{path}: {ex.Message}";
            return new ConnectConfig();
        }
    }

    /// Atomic write (tmp + rename) with owner-only permissions: the file holds the server token.
    public static void Save(string dir, ConnectConfig config)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        AtomicFile.Write(path, JsonSerializer.Serialize(config, Json.File));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

internal static class AtomicFile
{
    public static void Write(string path, string contents)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
    }
}
