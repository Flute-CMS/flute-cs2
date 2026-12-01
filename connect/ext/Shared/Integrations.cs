using FluteConnect.Core.Text;

namespace FluteConnect.Extensions;

/// A third-party plugin we drive through its own console commands. Console commands are the one API
/// every popular CS2 plugin exposes identically on every framework and across its versions — no
/// compile-time reference, no version lock, nothing to break when the plugin updates its C# API.
public sealed class IntegrationSpec
{
    /// Directory/assembly names that mean "installed".
    public List<string> Detect { get; set; } = [];

    /// Operation (see Ops) → console template. Several lines = several commands, run in order.
    /// Placeholders: see BuiltInIntegrations.
    public Dictionary<string, string> Commands { get; set; } = [];
}

public static class Ops
{
    public const string Ban = "ban";                 // online player
    public const string BanOffline = "ban_offline";  // by SteamID
    public const string Unban = "unban";
    public const string Gag = "gag";
    public const string GagOffline = "gag_offline";
    public const string Mute = "mute";
    public const string MuteOffline = "mute_offline";
    public const string Ungag = "ungag";
    public const string Unmute = "unmute";
    public const string AdminAdd = "admin_add";
    public const string AdminRemove = "admin_remove";
    public const string AdminReload = "admin_reload";
    public const string VipAdd = "vip_add";
    public const string VipRemove = "vip_remove";
    public const string VipReload = "vip_reload";
    public const string CreditsAdd = "credits_add";
    public const string CreditsTake = "credits_take";
    public const string ExpAdd = "exp_add";
    public const string ExpTake = "exp_take";
}

/// Resolves which integrations are active (config mode + detection) and runs their templates.
/// `execute` runs one server console line, `isPluginPresent` says whether a plugin directory exists,
/// `modes` is the config's per-integration "auto" | "on" | "off".
public sealed class IntegrationRegistry(Action<string> execute, Func<string, bool> isPluginPresent,
    IReadOnlyDictionary<string, string> modes, IReadOnlyDictionary<string, IntegrationSpec> catalog)
{
    private List<KeyValuePair<string, IntegrationSpec>> _active = [];

    public IReadOnlyList<string> Active => _active.Select(a => a.Key).ToList();

    /// Built-in catalogue with the config's `custom_integrations` merged on top: a custom entry with a
    /// known name overrides single operations (a plugin renamed a command), a new name adds a plugin.
    public static Dictionary<string, IntegrationSpec> Merge(IReadOnlyDictionary<string, IntegrationSpec> builtIn,
        IReadOnlyDictionary<string, IntegrationSpec> custom)
    {
        var merged = builtIn.ToDictionary(kv => kv.Key,
            kv => new IntegrationSpec { Detect = [.. kv.Value.Detect], Commands = new(kv.Value.Commands) },
            StringComparer.OrdinalIgnoreCase);
        foreach (var (name, spec) in custom)
        {
            if (!merged.TryGetValue(name, out var target)) merged[name] = target = new IntegrationSpec();
            if (spec.Detect.Count > 0) target.Detect = [.. spec.Detect];
            foreach (var (op, template) in spec.Commands) target.Commands[op] = template;
        }

        return merged;
    }

    /// Re-detects installed plugins. Call on load and on map start (plugins load/unload with the map).
    public void Refresh()
        => _active = catalog
            .Where(kv => (modes.TryGetValue(kv.Key, out var mode) ? mode.ToLowerInvariant() : "auto") switch
            {
                "on" or "true" => true,
                "off" or "false" => false,
                _ => kv.Value.Detect.Any(isPluginPresent),
            })
            .ToList();

    public bool Supports(string op) => _active.Any(a => a.Value.Commands.ContainsKey(op));

    /// [game thread] Runs `op` through the first active integration that has it and whose placeholders
    /// all resolve. Returns the integration's name, or null when nobody handled it.
    public string? RunFirst(string op, IReadOnlyDictionary<string, string> values)
    {
        foreach (var (name, spec) in _active)
        {
            if (!spec.Commands.TryGetValue(op, out var template)) continue;
            var lines = Render(template, values);
            if (lines is null) continue;
            foreach (var line in lines) execute(line);
            return name;
        }

        return null;
    }

    /// [game thread] Runs `op` on every active integration that has it (reloads). Returns their names.
    public List<string> RunAll(string op, IReadOnlyDictionary<string, string> values)
    {
        var used = new List<string>();
        foreach (var (name, spec) in _active)
        {
            if (!spec.Commands.TryGetValue(op, out var template)) continue;
            var lines = Render(template, values);
            if (lines is null) continue;
            foreach (var line in lines) execute(line);
            used.Add(name);
        }

        return used;
    }

    private static List<string>? Render(string template, IReadOnlyDictionary<string, string> values)
    {
        var lines = template.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Any(l => Placeholders.Unresolved(l, values).Count > 0) ? null : lines.Select(l => Placeholders.Apply(l, values)).ToList();
    }
}
