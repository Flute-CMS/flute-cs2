using System.Globalization;
using FluteConnect.Api;
using FluteConnect.Core.Text;
using FluteConnect.Extensions;

namespace FluteSanctions;

/// What an admin system told us about a sanction. Type is "ban", "gag" or "mute"; a silence is issued as
/// two reports (gag and mute) and lifted as one with type "all".
/// AdminSteamId stays null for the console or when the system only knows its own admin id.
public sealed record SanctionReport(ulong SteamId, string Type, bool Lifted, string Source)
{
    public string? Name { get; init; }
    public string Reason { get; init; } = "";
    public long Seconds { get; init; }
    public ulong? AdminSteamId { get; init; }
    public string? AdminName { get; init; }
}

public sealed class LocalSanction
{
    public ulong SteamId { get; set; }
    /// "ban", "gag" or "mute".
    public string Type { get; set; } = "";
    public DateTimeOffset? Until { get; set; }
    public string Reason { get; set; } = "";
    /// The site's handle of the sanction (its punishment number), when it sent one.
    public string? Ref { get; set; }
    /// The site moderator who issued it.
    public string? Admin { get; set; }
}

public sealed class SanctionsConfig
{
    /// "ru" or "en": what a banned or gagged player is told.
    public string Language { get; set; } = "en";
    /// Per admin plugin: "auto" (use when installed), "on", "off".
    public Dictionary<string, string> Integrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// Override single commands of a built-in integration or add your own admin plugin.
    public Dictionary<string, IntegrationSpec> CustomIntegrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// What the extension needs from the framework it runs on. Game thread only.
public interface ISanctionsHost
{
    void ExecuteServerCommand(string command);
    bool IsPluginPresent(string name);
    void Kick(ulong steamId, string reason);
    void SetVoiceMuted(ulong steamId, bool muted);
    void Log(string message);
}

/// Bans and chat/voice blocks, both ways (PROTOCOL.md §5, §6.1):
///  - the site's ban.apply / ban.lift / comms.* run through the server's admin plugin, or - on a server
///    without one - through a local list this extension enforces itself (kick on join, swallowed chat, voice mute);
///  - a sanction an admin issued in the game is reported to the site with who issued it;
///  - the admin plugin's own announcement of what we just asked it for is recognised and sent back with the
///    site's `ref` (or not at all), so the site never counts its own punishment twice.
public sealed class SanctionsExtension
{
    public const string Name = "FluteCS2Sanctions";
    public static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, (string En, string Ru)> Phrases = new()
    {
        ["banned"] = ("You are banned from this server: {0}", "Вы забанены на этом сервере: {0}"),
        ["gagged"] = ("You cannot use chat: {0}", "Чат для вас заблокирован: {0}"),
    };

    private readonly IFluteConnect _api;
    private readonly ISanctionsHost _host;
    private readonly SanctionsConfig _config;
    private readonly string? _statePath;
    private readonly object _lock = new();
    private readonly IntegrationRegistry _integrations;
    private List<LocalSanction> _local;
    // In memory only: 30 seconds are not worth a disk write, and a restart loses the admin plugin's event anyway.
    private readonly Dictionary<(ulong SteamId, string Type, bool Lifted), (DateTimeOffset Until, string? Ref)> _echoes = [];

    /// `statePath` null keeps the local list in memory (tests).
    public SanctionsExtension(IFluteConnect api, ISanctionsHost host, SanctionsConfig config,
        IReadOnlyDictionary<string, IntegrationSpec> builtIn, string? statePath)
    {
        (_api, _host, _config, _statePath) = (api, host, config, statePath);
        _integrations = new IntegrationRegistry(host.ExecuteServerCommand, host.IsPluginPresent, config.Integrations,
            IntegrationRegistry.Merge(builtIn, config.CustomIntegrations));
        _local = statePath is null ? [] : JsonFile.Load<List<LocalSanction>>(statePath, out _);
    }

    public IReadOnlyList<string> ActiveIntegrations => _integrations.Active;

    /// [game thread] Call on load and on every map start: plugins come and go with the map.
    public void Attach()
    {
        _integrations.Refresh();
        _api.RegisterAction(Name, "ban.apply", Ban);
        _api.RegisterAction(Name, "ban.lift", Unban);
        _api.RegisterAction(Name, "comms.gag", c => Block(c, "gag"));
        _api.RegisterAction(Name, "comms.mute", c => Block(c, "mute"));
        _api.RegisterAction(Name, "comms.unblock", Unblock);
        // The privileges extension offers the same action; whoever registered first keeps it.
        _api.RegisterAction(Name, "admin.reload", _ => { _integrations.RunAll(Ops.AdminReload, new Dictionary<string, string>()); return ActionResult.Done; });
    }

    public void Detach() => _api.Unregister(Name);

    // ---------------------------------------------------------------- the site's actions

    private ActionResult Ban(ActionCall c)
    {
        if (c.SteamId is not { } sid) return ActionResult.InvalidArgs;
        var seconds = Seconds(c);
        var reason = Placeholders.SiteText(c.Arg("reason"), 128);

        if (_integrations.RunFirst(Ops.Ban, Values(c, seconds, reason)) is null && _integrations.RunFirst(Ops.BanOffline, Values(c, seconds, reason)) is null)
        {
            AddLocal(c, sid, "ban", seconds, reason);
            if (c.Online is not null) _host.Kick(sid, Phrase("banned", reason));
        }
        else
        {
            ExpectEcho(sid, "ban", lifted: false, c.Arg("ref"));
        }

        return ActionResult.Done;
    }

    private ActionResult Unban(ActionCall c)
    {
        if (c.SteamId is not { } sid) return ActionResult.InvalidArgs;
        if (_integrations.RunFirst(Ops.Unban, Values(c, 0, c.Arg("reason") ?? "Flute")) is not null) ExpectEcho(sid, "ban", lifted: true, c.Arg("ref"));
        RemoveLocal(sid, "ban");
        return ActionResult.Done;
    }

    private ActionResult Block(ActionCall c, string type)
    {
        if (c.SteamId is not { } sid) return ActionResult.InvalidArgs;
        var seconds = Seconds(c);
        var reason = Placeholders.SiteText(c.Arg("reason"), 128);
        var (online, offline) = type == "gag" ? (Ops.Gag, Ops.GagOffline) : (Ops.Mute, Ops.MuteOffline);

        if (_integrations.RunFirst(online, Values(c, seconds, reason)) is null && _integrations.RunFirst(offline, Values(c, seconds, reason)) is null)
        {
            AddLocal(c, sid, type, seconds, reason);
            if (type == "mute" && c.Online is not null) _host.SetVoiceMuted(sid, true);
        }
        else
        {
            ExpectEcho(sid, type, lifted: false, c.Arg("ref"));
        }

        return ActionResult.Done;
    }

    private ActionResult Unblock(ActionCall c)
    {
        if (c.SteamId is not { } sid) return ActionResult.InvalidArgs;
        var type = c.Arg("type") ?? "all";
        if (type is not ("gag" or "mute" or "all")) return ActionResult.InvalidArgs;
        var values = Values(c, 0, c.Arg("reason") ?? "Flute");

        if (type is "gag" or "all")
        {
            if (_integrations.RunFirst(Ops.Ungag, values) is not null) ExpectEcho(sid, "gag", lifted: true, c.Arg("ref"));
            RemoveLocal(sid, "gag");
        }

        if (type is "mute" or "all")
        {
            if (_integrations.RunFirst(Ops.Unmute, values) is not null) ExpectEcho(sid, "mute", lifted: true, c.Arg("ref"));
            if (RemoveLocal(sid, "mute") && c.Online is not null) _host.SetVoiceMuted(sid, false);
        }

        return ActionResult.Done;
    }

    private static long Seconds(ActionCall c)
        => long.TryParse(c.Arg("duration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Max(0, n) : 0;

    private static Dictionary<string, string> Values(ActionCall c, long seconds, string reason)
    {
        var values = Placeholders.ForPlayer(c.SteamId!.Value, c.Online?.Slot, c.Online?.UserId, c.Online?.Name);
        if (c.Online is null && c.PlayerName is { Length: > 0 } name) values["name"] = Placeholders.SiteText(name, 64);
        values["seconds"] = seconds.ToString(CultureInfo.InvariantCulture);
        // Admin plugins count in minutes with 0 = permanent: round up so a 30-second ban is not permanent.
        values["minutes"] = (seconds == 0 ? 0 : (seconds + 59) / 60).ToString(CultureInfo.InvariantCulture);
        // Site texts reach a console line here and the local list on disk: no control characters, bounded length.
        reason = Placeholders.SiteText(reason, 128);
        values["reason"] = reason.Length > 0 ? reason : "Flute";
        // A site that sends neither must not leave a template with these placeholders unresolved.
        values["admin"] = Placeholders.SiteText(c.Arg("admin"), 64) is { Length: > 0 } admin ? admin : "Flute";
        values["ref"] = Placeholders.SiteText(c.Arg("ref"), 64);
        return values;
    }

    // ---------------------------------------------------------------- what happens on the server

    /// [any thread] A ban or chat/voice block an admin system issued or lifted on this server. Call it
    /// only from that system's own event: it is what proves the sanction happened.
    public void Report(SanctionReport report)
    {
        var now = DateTimeOffset.UtcNow;
        var (echo, reference) = MatchEcho(report.SteamId, report.Type == "all" ? "gag" : report.Type, report.Lifted, now);
        if (report.Type == "all")
        {
            // One "silence lifted" answers both halves of our unblock.
            var mute = MatchEcho(report.SteamId, "mute", report.Lifted, now);
            (echo, reference) = (echo || mute.Echo, reference ?? mute.Ref);
        }

        // Our own action without a ref: the site has nothing to match it with and would count a second sanction.
        if (echo && reference is null) return;

        var data = new Dictionary<string, object?>();
        if (report.Type != "ban") data["type"] = report.Type;
        if (!report.Lifted)
        {
            data["reason"] = report.Reason;
            data["duration"] = Math.Max(0, report.Seconds);
        }

        if (report.AdminSteamId is { } admin && SteamId.IsValid64(admin))
            data["admin"] = new Dictionary<string, object?> { ["type"] = "steam", ["value"] = admin.ToString(CultureInfo.InvariantCulture) };
        if (report.AdminName is { Length: > 0 } adminName) data["admin_name"] = adminName;
        data["source"] = report.Source;
        if (reference is not null) data["ref"] = reference;

        _api.SendEvent((report.Type == "ban" ? "ban" : "comms") + (report.Lifted ? ".lifted" : ".issued"), report.SteamId,
            string.IsNullOrEmpty(report.Name) ? null : report.Name, data);
    }

    /// [game thread] Returns a kick reason when a local ban applies; re-applies a local voice mute.
    public string? OnPlayerJoined(ulong steamId)
    {
        var now = DateTimeOffset.UtcNow;
        if (Active(steamId, "ban", now) is { } ban) return Phrase("banned", ban.Reason);
        if (Active(steamId, "mute", now) is not null) _host.SetVoiceMuted(steamId, true);
        return null;
    }

    /// [game thread] true = swallow the message (local gag); the player is told why.
    public bool OnChat(ulong steamId)
    {
        if (Active(steamId, "gag", DateTimeOffset.UtcNow) is not { } gag) return false;
        _api.Reply(steamId, Phrase("gagged", gag.Reason));
        return true;
    }

    public LocalSanction? Active(ulong steamId, string type, DateTimeOffset now)
    {
        lock (_lock) return _local.Find(s => s.SteamId == steamId && s.Type == type && (s.Until is null || s.Until > now));
    }

    // ---------------------------------------------------------------- local list and echoes

    private void AddLocal(ActionCall c, ulong sid, string type, long seconds, string reason)
    {
        lock (_lock)
        {
            _local.RemoveAll(s => s.SteamId == sid && s.Type == type);
            _local.Add(new LocalSanction
            {
                SteamId = sid, Type = type, Reason = reason, Ref = c.Arg("ref"), Admin = Placeholders.SiteText(c.Arg("admin"), 64) is { Length: > 0 } a ? a : null,
                Until = seconds == 0 ? null : DateTimeOffset.UtcNow.AddSeconds(seconds),
            });
            Save();
        }
    }

    private bool RemoveLocal(ulong sid, string type)
    {
        lock (_lock)
        {
            var removed = _local.RemoveAll(s => s.SteamId == sid && s.Type == type) > 0;
            if (removed) Save();
            return removed;
        }
    }

    private void Save()
    {
        _local.RemoveAll(s => s.Until is { } until && until <= DateTimeOffset.UtcNow);
        if (_statePath is not null) JsonFile.Save(_statePath, _local);
    }

    private void ExpectEcho(ulong steamId, string type, bool lifted, string? reference)
    {
        lock (_lock) _echoes[(steamId, type, lifted)] = (DateTimeOffset.UtcNow + EchoWindow, string.IsNullOrEmpty(reference) ? null : reference);
    }

    /// One action causes one event: a match uses the entry up.
    internal (bool Echo, string? Ref) MatchEcho(ulong steamId, string type, bool lifted, DateTimeOffset now)
    {
        lock (_lock)
        {
            foreach (var key in _echoes.Where(e => e.Value.Until <= now).Select(e => e.Key).ToList()) _echoes.Remove(key);
            return _echoes.Remove((steamId, type, lifted), out var echo) ? (true, echo.Ref) : (false, null);
        }
    }

    private string Phrase(string key, string arg)
    {
        var (en, ru) = Phrases[key];
        return (_config.Language.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? ru : en).Replace("{0}", arg, StringComparison.Ordinal);
    }
}
