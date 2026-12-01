using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Host;

/// A player as the framework sees them right now. A plain copy — safe to hand to a background thread,
/// unlike a controller/IPlayer object, which must never cross a frame boundary.
public sealed record OnlinePlayer(
    ulong SteamId,
    int Slot,
    int UserId,
    string Name,
    int Ping,
    int Team,
    IReadOnlyList<string> Groups,
    int Kills = 0,
    int Deaths = 0,
    int Assists = 0,
    int Headshots = 0,
    int Score = 0)
{
    /// The team key of sync (PROTOCOL.md §3): engine team numbers 2 and 3 are T and CT.
    public string TeamKey => Team switch { 3 => "ct", 2 => "t", 1 => "spec", _ => "none" };
}

public interface ILog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
    void Debug(string message);
}

/// Everything the core needs from a plugin framework. One implementation per platform
/// (cssharp/, swiftly/) plus a fake in the tests.
///
/// Threading contract: members marked [game thread] must only be called from the game thread;
/// use RunOnGameThread from background code. The core never keeps framework objects around.
public interface IGameHost
{
    PlatformInfo Platform { get; }
    ILog Log { get; }

    /// Writable directory that survives plugin updates (queue, local bans).
    string DataDirectory { get; }

    Task<T> RunOnGameThread<T>(Func<T> action);

    /// [game thread] Humans only, authorized SteamID only.
    IReadOnlyList<OnlinePlayer> GetPlayers();

    /// [game thread]
    string MapName { get; }

    /// [game thread]
    int MaxPlayers { get; }

    /// [game thread] The `hostname` convar.
    string HostName { get; }

    /// [game thread] Rounds won by each side on this map.
    (int Ct, int T) TeamScores { get; }

    /// [game thread] Rounds finished on this map (warmup excluded).
    int RoundsPlayed { get; }

    /// [game thread]
    bool Warmup { get; }

    /// [game thread] One console line, as if typed into the server console.
    void ExecuteServerCommand(string command);

    /// [game thread]
    void Kick(ulong steamId, string reason);

    /// [game thread] Text may contain CS2 chat colour control characters (see ChatText).
    void PrintChat(ulong steamId, string message);

    /// [game thread]
    void PrintChatAll(string message);

    /// [game thread] Centre text; `html` = the panorama HTML hint box.
    void PrintCenter(ulong steamId, string message, int seconds, bool html);

    /// [game thread]
    void PrintConsole(ulong steamId, string message);

    IMenuRenderer MenuRenderer { get; }
}

/// Price, Reason and IsPage are filled for every renderer; only SideColumn renderers draw them apart from the label.
public sealed record MenuOption(string Key, string Label, string? Description, string? Image, bool Enabled, bool? Toggle,
    bool IsPage = false, string? Price = null, string? Reason = null);

/// What a renderer draws: one page, already localised and formatted by MenuService.
public sealed record MenuView(
    string Title,
    string? Description,
    string? Image,
    IReadOnlyList<string> Lines,
    IReadOnlyList<MenuOption> Options,
    bool CanGoBack);

/// What a renderer can draw; reported to the site as platform.capabilities.menu (PROTOCOL.md §8) so the
/// site strips what would not render. `Rich` renderers show label + price_label; text renderers show
/// the site's label_short (≤ MaxTitleLen, price already appended). `SideColumn` renderers draw the price,
/// toggle state and reason on the right themselves, so their label_short loses the price suffix.
public sealed record MenuFeatures(
    string Name,
    bool Rich = false,
    bool Images = false,
    bool Descriptions = false,
    bool Html = false,
    bool Toggles = false,
    bool Notifications = false,
    int MaxItemsPerPage = 5,
    int MaxTitleLen = 32,
    bool SideColumn = false);

public interface IMenuRenderer
{
    MenuFeatures Features { get; }

    /// [game thread] onSelect gets MenuOption.Key; onBack fires on the renderer's "back".
    void Show(ulong steamId, MenuView view, Action<string> onSelect, Action onBack);

    /// [game thread]
    void Close(ulong steamId);

    /// [game thread] A toast/notification. false = not supported here, caller falls back to chat.
    bool Notify(ulong steamId, string title, string text, string type, float seconds);
}
