using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluteConnect.Core.Protocol;

// Wire model of Flute GameLink protocol v1 (/api/v1/link/*). snake_case on the wire (see Json.Wire).
// Source of truth: app/Core/Api/GameLink/PROTOCOL.md in Flute CMS — section numbers below refer to it.

public sealed record Identity(string Type, string Value)
{
    public static Identity Steam(ulong steamId64) => new("steam", steamId64.ToString(CultureInfo.InvariantCulture));

    /// Compact form used in URLs and query strings: "steam:7656...".
    public override string ToString() => $"{Type}:{Value}";

    [JsonIgnore]
    public ulong? SteamId64 => Type == "steam" && ulong.TryParse(Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
}

/// §3 platform block.
public sealed class PlatformInfo
{
    public string Game { get; set; } = "cs2";
    /// "CounterStrikeSharp 1.0.374", "SwiftlyS2 1.4.10", "Metamod:Source 2.0".
    public string Software { get; set; } = "";
    /// "FluteCS2Connect/0.1.0".
    public string Plugin { get; set; } = "";
    public PlatformCapabilities Capabilities { get; set; } = new();
}

/// §3 platform.capabilities.
public sealed class PlatformCapabilities
{
    /// `raw` plus every implemented action name (§5).
    public List<string> Actions { get; set; } = [];
    /// In-game !link exists (§7.1).
    public bool Link { get; set; }
    /// Absent = no menu for this server (§8).
    public MenuCapabilities? Menu { get; set; }
    /// Values usable as group.add's `group` here; absent = nobody on the server knows them.
    public List<string>? Groups { get; set; }
}

/// §8 renderer description; the site strips what the renderer did not declare.
public sealed class MenuCapabilities
{
    public bool Images { get; set; }
    public bool Descriptions { get; set; }
    public bool Html { get; set; }
    public bool Qr { get; set; }
    public bool Colors { get; set; }
    public bool Input { get; set; }
    public int MaxItemsPerPage { get; set; }
    public int MaxTitleLen { get; set; }
}

public sealed class PlayerState
{
    public required Identity Identity { get; set; }
    public string Name { get; set; } = "";
    public int Ping { get; set; }
    /// Absent = unknown (§3): a site module that re-sends a lost group acts only on a reported list, so
    /// the bridge reports one only when an extension that tracks grants is installed.
    public List<string>? Groups { get; set; }
    public PlayerStats Stats { get; set; } = new();
    /// Always under a namespace key: "flutecs2" for the bridge, one key per extension.
    public Dictionary<string, object?> Extra { get; set; } = [];
}

/// §3 players[].stats: this session on this map.
public sealed class PlayerStats
{
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public int Headshots { get; set; }
    public int Score { get; set; }
    /// "ct" | "t" | "spec" | "none" — the same keys as match.teams[].key.
    public string Team { get; set; } = "none";
    /// Absent when the plugin did not see the player join (hot reload).
    public long? ConnectedSeconds { get; set; }
}

/// §3 match.
public sealed class MatchState
{
    public required string Id { get; set; }
    public string Map { get; set; } = "";
    public string StartedAt { get; set; } = "";
    public int Round { get; set; }
    public List<MatchTeam> Teams { get; set; } = [];
}

public sealed record MatchTeam(string Key, string Name, int Score);

/// §4.2
public sealed class Ack
{
    public long Id { get; set; }
    public string? ClaimToken { get; set; }
    public required string Status { get; set; }
    public string? Reason { get; set; }
    public int? RetryIn { get; set; }
}

public static class AckStatus
{
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Deferred = "deferred";
}

/// Terminal failure reasons the site recognises (§4.2). Anything else is a free-text, retried failure.
public static class AckReason
{
    public const string UnsupportedAction = "unsupported_action";
    public const string Expired = "expired";
    public const string InvalidArgs = "invalid_args";
    public const string PlayerOffline = "player_offline";

    public static bool IsTerminal(string? reason) => reason is UnsupportedAction or Expired or InvalidArgs;
}

/// §6
public sealed class GameEvent
{
    public required string Type { get; set; }
    /// Set once by EventBuffer; a re-sent batch carries the same ids, so the site counts each event once.
    public string? Id { get; set; }
    public long At { get; set; }
    public Identity? Identity { get; set; }
    public string? Name { get; set; }
    public Dictionary<string, object?> Data { get; set; } = [];
}

/// §3 request.
public sealed class SyncRequest
{
    public PlatformInfo Platform { get; set; } = new();
    public bool Full { get; set; } = true;
    public long Uptime { get; set; }
    public int MaxPlayers { get; set; }
    public Dictionary<string, object?> Metrics { get; set; } = [];
    public List<PlayerState> Players { get; set; } = [];
    public MatchState? Match { get; set; }
    public List<Ack> Acks { get; set; } = [];
    public List<GameEvent> Events { get; set; } = [];
}

public sealed class CommandPlayer
{
    public Identity? Identity { get; set; }
    public string? Name { get; set; }
}

/// §3/§4 command.
public sealed class LinkCommand
{
    public long Id { get; set; }
    public string? ClaimToken { get; set; }
    /// "raw" or "action".
    public string Kind { get; set; } = "raw";
    public string? Command { get; set; }
    public string? Action { get; set; }
    public Dictionary<string, JsonElement> Args { get; set; } = [];
    public CommandPlayer? Player { get; set; }
    public bool RequireOnline { get; set; }
    public int Delay { get; set; }
    [JsonConverter(typeof(FlexibleTimestampConverter))]
    public DateTimeOffset? ExpiresAt { get; set; }
    public int Attempt { get; set; }

    [JsonIgnore]
    public ulong? SteamId => Player?.Identity?.SteamId64;
}

/// §3 response.
public sealed class SyncResponse
{
    public int? ServerId { get; set; }
    public int? NextSync { get; set; }
    public bool Maintenance { get; set; }
    public List<LinkCommand> Commands { get; set; } = [];
    public JsonElement? Data { get; set; }
    public string? MenuVersion { get; set; }
    /// false = the admin switched the in-game menu off for this server: hide !menu (§8.1).
    public bool MenuEnabled { get; set; } = true;
}

public sealed class AckRequest
{
    public List<Ack> Acks { get; set; } = [];
}

public sealed class EventsRequest
{
    public List<GameEvent> Events { get; set; } = [];
}

/// §7.1
public sealed class LinkAccountRequest
{
    public required Identity Identity { get; set; }
    public string Name { get; set; } = "";
    public required string Code { get; set; }
}

public sealed class LinkAccountResponse
{
    public long? UserId { get; set; }
    public string? Name { get; set; }
    public bool Linked { get; set; }
    /// The code is claimed, the account owner still has to confirm on the site.
    public bool Pending { get; set; }
    public string? Message { get; set; }
    public string? ProfileUrl { get; set; }
}

/// §7.2
public sealed class LoginUrlRequest
{
    public required Identity Identity { get; set; }
}

public sealed class LoginUrlResponse
{
    public string Url { get; set; } = "";
    [JsonConverter(typeof(FlexibleTimestampConverter))]
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// §7.3
public sealed class PlayerProfile
{
    public bool Linked { get; set; }
    public long? UserId { get; set; }
    public string? Name { get; set; }
    public decimal? Balance { get; set; }
    public string? Currency { get; set; }
    public string? ProfileUrl { get; set; }
    public bool Banned { get; set; }
}

/// §7.4
public sealed class ChargeRequest
{
    public required Identity Identity { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public string? Reference { get; set; }
}

public sealed class ChargeResponse
{
    public decimal Charged { get; set; }
    public decimal? Balance { get; set; }
    public string? Currency { get; set; }
}

/// §8.3
public sealed class MenuActionRequest
{
    public required Identity Identity { get; set; }
    public required string ItemId { get; set; }
    public Dictionary<string, object?> Payload { get; set; } = [];
}

public sealed class MenuNotify
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Icon { get; set; }
}

public sealed class MenuOpenUrl
{
    public string Url { get; set; } = "";
    /// "qr" or "hint".
    public string Mode { get; set; } = "hint";
}

public sealed class MenuConfirm
{
    public string Text { get; set; } = "";
}

public sealed class MenuActionResponse
{
    /// "ok" | "error" | "confirm".
    public string Result { get; set; } = "ok";
    public string? Message { get; set; }
    public MenuNotify? Notify { get; set; }
    public bool Refresh { get; set; }
    public MenuOpenUrl? OpenUrl { get; set; }
    public MenuConfirm? Confirm { get; set; }
}
