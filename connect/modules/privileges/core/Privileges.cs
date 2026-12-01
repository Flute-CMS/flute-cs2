using System.Globalization;
using System.Text.Json;
using FluteConnect.Api;
using FluteConnect.Core.Text;
using FluteConnect.Extensions;

namespace FlutePrivileges;

public sealed class PrivilegesConfig
{
    /// Per VIP / admin / shop / ranks plugin: "auto" (use when installed), "on", "off".
    public Dictionary<string, string> Integrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// Override single commands of a built-in integration or add your own plugin.
    public Dictionary<string, IntegrationSpec> CustomIntegrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// group.add/group.remove routing by group-name prefix: "vip:gold" → VIP plugin, group "gold";
    /// "admin:moder" → admin plugin, group "moder"; anything else → the "" entry. Targets: "vip",
    /// "admin", "native" (the framework's own groups, re-applied on every join).
    public Dictionary<string, string> GroupRouting { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vip:"] = "vip",
        ["admin:"] = "admin",
        [""] = "native",
    };

    /// Immunity passed to admin plugins when group.add routes to "admin".
    public int AdminImmunity { get; set; }

    /// economy.* routing by the `currency` arg: "credits" → shop plugin, "exp" → ranks plugin.
    /// The "" entry is used when the site sends no currency.
    public Dictionary<string, string> Currencies { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = "credits",
        ["credits"] = "credits",
        ["exp"] = "exp",
    };

    /// Off: group.add refuses a group that is, or (as far as the server's files show) carries, one of
    /// PrivilegedPermissions or a '*' wildcard. Whoever controls the site must not make themselves root here.
    public bool AllowPrivilegedGroups { get; set; }

    /// Compared without case against the group as routed ("admin:root" → "root") and the flags of a framework group.
    public List<string> PrivilegedPermissions { get; set; } = ["@css/root", "@css/rcon"];

    /// Groups of this server the site offers in its group picker, exactly as group.add takes them
    /// ("vip:gold", "admin:moder", "#css/vip"). What the extension can read from the server is added to it.
    public List<string> Groups { get; set; } = [];
}

/// A group the site granted here. `Group` is spelled as the site sent it: that is what it looks for
/// in players[].groups.
public sealed class Grant
{
    public ulong SteamId { get; set; }
    public string Group { get; set; } = "";
    public DateTimeOffset? Until { get; set; }
}

/// What the extension needs from the framework it runs on. Game thread only.
public interface IPrivilegesHost
{
    void ExecuteServerCommand(string command);
    bool IsPluginPresent(string name);
    /// The framework's own runtime groups / permissions.
    void AddGroup(ulong steamId, string group);
    void RemoveGroup(ulong steamId, string group);
    /// Groups readable from the server's files, already spelled for group.add.
    IEnumerable<string> DiscoverGroups();
    /// The permissions a framework group carries, as far as the server's files tell; empty when unknown.
    IEnumerable<string> GroupPermissions(string group);
    void Log(string message);
}

/// group.add / group.remove / vip.reload / admin.reload / economy.* of the site (PROTOCOL.md §5) through the
/// VIP, admin, shop and ranks plugins the server already uses, plus the framework's own groups; and the two
/// group lists of the sync (§3): what can be granted here, and what each online player was granted.
public sealed class PrivilegesExtension
{
    public const string Name = "FluteCS2Privileges";

    private readonly IFluteConnect _api;
    private readonly IPrivilegesHost _host;
    private readonly PrivilegesConfig _config;
    private readonly string? _statePath;
    private readonly IntegrationRegistry _integrations;
    private readonly List<Grant> _grants;

    /// `statePath` null keeps the grants in memory (tests).
    public PrivilegesExtension(IFluteConnect api, IPrivilegesHost host, PrivilegesConfig config,
        IReadOnlyDictionary<string, IntegrationSpec> builtIn, string? statePath)
    {
        (_api, _host, _config, _statePath) = (api, host, config, statePath);
        _integrations = new IntegrationRegistry(host.ExecuteServerCommand, host.IsPluginPresent, config.Integrations,
            IntegrationRegistry.Merge(builtIn, config.CustomIntegrations));
        _grants = statePath is null ? [] : JsonFile.Load<List<Grant>>(statePath, out _);
    }

    public IReadOnlyList<string> ActiveIntegrations => _integrations.Active;

    /// [game thread] Call on load and on every map start: plugins come and go with the map, and with
    /// them what this server can deliver.
    public void Attach()
    {
        _integrations.Refresh();
        _api.Unregister(Name);
        _api.RegisterAction(Name, "group.add", c => Group(c, add: true));
        _api.RegisterAction(Name, "group.remove", c => Group(c, add: false));
        _api.RegisterAction(Name, "vip.reload", _ => Reload(Ops.VipReload));
        // The sanctions extension offers the same action; whoever registered first keeps it.
        _api.RegisterAction(Name, "admin.reload", _ => Reload(Ops.AdminReload));
        // Only with a shop or ranks plugin to take it: the site must not sell what the server cannot deliver.
        if (_integrations.Supports(Ops.CreditsAdd) || _integrations.Supports(Ops.ExpAdd))
        {
            _api.RegisterAction(Name, "economy.deposit", c => Economy(c, deposit: true));
            _api.RegisterAction(Name, "economy.withdraw", c => Economy(c, deposit: false));
        }

        _api.SetGroups(Name, ServerGroups, PlayerGroups);
    }

    public void Detach() => _api.Unregister(Name);

    /// [game thread] Framework groups live in memory only: every connect gets them again.
    public void OnPlayerJoined(ulong steamId)
    {
        foreach (var grant in Active(steamId))
            if (Route(grant.Group) is ("native", var group) && !IsForbidden(group)) _host.AddGroup(steamId, group);
    }

    public IEnumerable<string> ServerGroups()
        => _config.Groups.Concat(_host.DiscoverGroups()).Concat(_grants.Select(g => g.Group))
            .Where(g => g.Length is > 0 and <= 64).Distinct(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> PlayerGroups(ulong steamId) => Active(steamId).Select(g => g.Group);

    private List<Grant> Active(ulong steamId)
    {
        var now = DateTimeOffset.UtcNow;
        return _grants.Where(g => g.SteamId == steamId && (g.Until is null || g.Until > now)).ToList();
    }

    private ActionResult Group(ActionCall c, bool add)
    {
        if (c.SteamId is not { } sid || c.Arg("group") is not { Length: > 0 } raw) return ActionResult.InvalidArgs;
        var (target, group) = Route(raw);
        // {group} stands unquoted in the templates: a space or a quote would add arguments of its own.
        if (group.Length is 0 or > 64 || group.Any(ch => ch <= ' ' || ch is '\x7f' or '"' or '\'' or ';' or '{' or '}' || char.IsControl(ch)))
            return ActionResult.InvalidArgs;
        if (add && IsForbidden(group))
        {
            _host.Log($"group.add of '{raw}' refused: it grants {string.Join(", ", _config.PrivilegedPermissions)} or a wildcard. Set privileges.allow_privileged_groups to true to allow it.");
            return ActionResult.InvalidArgs;
        }

        DateTimeOffset? until = null;
        if (c.Arg("expires_at") is { Length: > 0 } exp)
        {
            if (!DateTimeOffset.TryParse(exp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                return ActionResult.InvalidArgs;
            until = parsed;
        }

        var seconds = until is null ? 0 : Math.Max(1, (long)(until.Value - DateTimeOffset.UtcNow).TotalSeconds);
        var values = Placeholders.ForPlayer(sid, c.Online?.Slot, c.Online?.UserId, c.Online?.Name);
        values["name"] = Placeholders.SiteText(c.Online?.Name ?? c.PlayerName, 64) is { Length: > 0 } name ? name : sid.ToString(CultureInfo.InvariantCulture);
        values["group"] = group;
        values["seconds"] = seconds.ToString(CultureInfo.InvariantCulture);
        values["minutes"] = (seconds == 0 ? 0 : (seconds + 59) / 60).ToString(CultureInfo.InvariantCulture);
        values["immunity"] = _config.AdminImmunity.ToString(CultureInfo.InvariantCulture);

        switch (target)
        {
            case "vip":
                if (_integrations.RunFirst(add ? Ops.VipAdd : Ops.VipRemove, values) is null) return Undelivered(add ? Ops.VipAdd : Ops.VipRemove);
                _integrations.RunAll(Ops.VipReload, values);
                break;

            case "admin":
                if (_integrations.RunFirst(add ? Ops.AdminAdd : Ops.AdminRemove, values) is null) return Undelivered(add ? Ops.AdminAdd : Ops.AdminRemove);
                _integrations.RunAll(Ops.AdminReload, values);
                break;

            default:
                if (c.Online is not null)
                {
                    if (add) _host.AddGroup(sid, group);
                    else _host.RemoveGroup(sid, group);
                }

                break;
        }

        _grants.RemoveAll(g => g.SteamId == sid && string.Equals(g.Group, raw, StringComparison.OrdinalIgnoreCase));
        if (add) _grants.Add(new Grant { SteamId = sid, Group = raw, Until = until });
        Save();
        return ActionResult.Done;
    }

    private bool IsForbidden(string group)
    {
        if (_config.AllowPrivilegedGroups) return false;
        bool Privileged(string p) => p.Contains('*', StringComparison.Ordinal)
            || _config.PrivilegedPermissions.Contains(p.Trim(), StringComparer.OrdinalIgnoreCase);
        return Privileged(group) || _host.GroupPermissions(group).Any(Privileged);
    }

    /// The plugin is there but its line needs the player online: later. No such plugin or command: the
    /// site is told, the purchase is not "delivered".
    private ActionResult Undelivered(string op) => _integrations.Supports(op) ? ActionResult.Offline() : ActionResult.Unsupported;

    internal (string Target, string Group) Route(string group)
    {
        foreach (var (prefix, target) in _config.GroupRouting.OrderByDescending(r => r.Key.Length))
            if (group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return (target.ToLowerInvariant(), group[prefix.Length..]);
        return ("native", group);
    }

    private ActionResult Economy(ActionCall c, bool deposit)
    {
        if (c.SteamId is not { } sid) return ActionResult.InvalidArgs;
        if (!decimal.TryParse(c.Arg("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return ActionResult.InvalidArgs;

        var currency = c.Arg("currency") ?? "";
        var op = (_config.Currencies.TryGetValue(currency, out var kind) ? kind.ToLowerInvariant() : null) switch
        {
            "credits" => deposit ? Ops.CreditsAdd : Ops.CreditsTake,
            "exp" => deposit ? Ops.ExpAdd : Ops.ExpTake,
            _ => null,
        };
        if (op is null) return ActionResult.Unsupported;

        // Shop credits and exp are whole numbers in every supported plugin.
        if (amount != decimal.Truncate(amount)) return ActionResult.InvalidArgs;

        var values = Placeholders.ForPlayer(sid, c.Online?.Slot, c.Online?.UserId, c.Online?.Name);
        values["amount"] = amount.ToString("0", CultureInfo.InvariantCulture);
        if (_integrations.RunFirst(op, values) is not null) return ActionResult.Done;

        // An integration exists but needs the player online (e.g. SwiftlyS2 ShopCore): try again later.
        return _integrations.Supports(op) ? ActionResult.Offline() : ActionResult.Unsupported;
    }

    private ActionResult Reload(string op)
    {
        _integrations.RunAll(op, new Dictionary<string, string>());
        return ActionResult.Done;
    }

    private void Save()
    {
        _grants.RemoveAll(g => g.Until is { } until && until <= DateTimeOffset.UtcNow);
        if (_statePath is not null) JsonFile.Save(_statePath, _grants);
    }

    /// Property names of the object at `property` (or of the root) of a JSON file; nothing when the file
    /// is missing or is not what was expected. Other plugins' files are read, never trusted.
    public static IEnumerable<string> JsonKeys(string path, string? property = null)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var node = doc.RootElement;
            if (property is not null && (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(property, out node))) return [];
            return node.ValueKind == JsonValueKind.Object ? node.EnumerateObject().Select(p => p.Name).ToList() : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
