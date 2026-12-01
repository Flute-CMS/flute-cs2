using System.Text.Json;

namespace FluteConnect.Api;

/// The bridge's local API for extension plugins: one process talks to the site (one client per server
/// token), everything else on the server goes through it.
///
/// CounterStrikeSharp: `new PluginCapability<IFluteConnect>(FluteApi.Capability).Get()`.
/// SwiftlyS2: `interfaces.GetSharedInterface<IFluteConnect>(FluteApi.SharedInterface)` in UseSharedInterface.
///
/// Every member must be called on the game thread unless it says otherwise, and every callback the
/// bridge is given runs on the game thread. `owner` is the extension's plugin name: Unregister(owner)
/// drops everything it registered (call it on unload).
public interface IFluteConnect
{
    int Version { get; }

    /// Declares an action the site may send (PROTOCOL.md §5: `<module>.<verb>` or a name of the shared
    /// vocabulary nobody else took). The name appears in platform.capabilities.actions and the bridge
    /// acks the handler's result. false = the name is taken.
    bool RegisterAction(string owner, string name, Func<ActionCall, ActionResult> handler);

    /// [any thread] Queues an event for the site (§6). The bridge assigns the id, batches and resends.
    void SendEvent(string type, ulong? steamId, string? name, IReadOnlyDictionary<string, object?> data);

    /// `handler` gets `data.<key>` of a sync answer whenever its JSON changed.
    void OnSyncData(string owner, string key, Action<JsonElement> handler);

    /// A scalar in `metrics` of every sync (null removes it).
    void SetMetric(string key, object? value);

    /// `players[].extra.<ns>` of every sync; return null for "nothing about this player".
    void SetPlayerExtra(string owner, string ns, Func<ulong, IReadOnlyDictionary<string, object?>?> provider);

    /// [any thread] GET /link/players/steam:<id> (§7.3), cached for a minute per player.
    Task<JsonElement> GetPlayerAsync(ulong steamId);

    // ---- beyond the six operations of the spec ----

    /// Groups this extension can grant: `server` → platform.capabilities.groups, `player` → players[].groups.
    void SetGroups(string owner, Func<IEnumerable<string>> server, Func<ulong, IEnumerable<string>> player);

    /// The match the bridge reports in sync.match; null before the first map start.
    MatchInfo? Match { get; }

    /// Humans with an authorized SteamID, as reported in the next sync.
    IReadOnlyList<PlayerInfo> Players { get; }

    /// A menu drawn by the bridge's renderer. `onSelect` gets the option's key.
    void ShowMenu(ulong steamId, string title, IReadOnlyList<KeyValuePair<string, string>> options, Action<string> onSelect);

    /// A chat line with the bridge's prefix; {green}-style colour tags are rendered.
    void Reply(ulong steamId, string text);

    void Unregister(string owner);
}

public static class FluteApi
{
    public const int Version = 1;
    public const string Capability = "flute:connect";
    public const string SharedInterface = "FluteConnect.Api.V1";
}

/// One action from the site. `SteamId` is null for an action without a player; `Online` is null when that
/// player is not on the server right now.
public sealed record ActionCall(
    string Name,
    IReadOnlyDictionary<string, JsonElement> Args,
    ulong? SteamId,
    string? PlayerName,
    PlayerInfo? Online)
{
    public string? Arg(string key) => Args.TryGetValue(key, out var v)
        ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        }
        : null;
}

/// What the bridge acks (§4.2). Reasons `unsupported_action`, `expired`, `invalid_args` are terminal on the site.
public sealed record ActionResult(string Status, string? Reason = null, int? RetryIn = null)
{
    public static readonly ActionResult Done = new("done");
    public static readonly ActionResult InvalidArgs = new("failed", "invalid_args");
    public static readonly ActionResult Unsupported = new("failed", "unsupported_action");
    public static ActionResult Failed(string reason) => new("failed", reason);
    public static ActionResult Offline() => new("deferred", "player_offline", 60);
}

/// `Team` is the key of sync: "ct", "t", "spec" or "none".
public sealed record PlayerInfo(
    ulong SteamId, int Slot, int UserId, string Name, string Team, int Kills, int Deaths, int Assists, int Headshots, int Score);

public sealed record TeamInfo(string Key, string Name, int Score);

/// `Round` is the round being played (1-based). `Warmup` is not part of the site's protocol: extensions
/// use it to keep warmup kills out of statistics.
public sealed record MatchInfo(string Id, string Map, int Round, IReadOnlyList<TeamInfo> Teams, bool Warmup = false);
