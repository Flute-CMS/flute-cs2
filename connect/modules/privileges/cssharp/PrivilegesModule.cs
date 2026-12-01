using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Entities;
using FluteConnect.Api;
using FluteConnect.CSSharp;
using FluteConnect.Extensions;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace FlutePrivileges.CSSharp;

/// CounterStrikeSharp side of the privileges module.
internal sealed class PrivilegesModule : ICssModule, IPrivilegesHost
{
    private readonly BasePlugin _plugin;
    private readonly PrivilegesExtension _flute;
    private readonly string _cssDir;

    public PrivilegesModule(BasePlugin plugin, IFluteConnect api, PrivilegesConfig config, string statePath)
    {
        _plugin = plugin;
        _cssDir = Path.GetFullPath(Path.Combine(plugin.ModuleDirectory, "..", ".."));
        _flute = new PrivilegesExtension(api, this, config, BuiltInIntegrations.CounterStrikeSharp(), statePath);
        plugin.RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid }) _flute.OnPlayerJoined(sid.SteamId64);
            return HookResult.Continue;
        });
        plugin.RegisterListener<Listeners.OnMapStart>(_ => _flute.Attach());
    }

    public void AllPluginsLoaded() => _flute.Attach();

    public void Unload() => _flute.Detach();

    public void ExecuteServerCommand(string command) => Server.ExecuteCommand(command);

    public bool IsPluginPresent(string name) => Directory.Exists(Path.Combine(_cssDir, "plugins", name));

    /// "@domain/flag" is a permission flag; anything else is a CounterStrikeSharp group ("#" added).
    public void AddGroup(ulong steamId, string group)
    {
        var sid = new SteamID(steamId);
        if (group.StartsWith('@')) AdminManager.AddPlayerPermissions(sid, group);
        else AdminManager.AddPlayerToGroup(sid, group.StartsWith('#') ? group : "#" + group);
    }

    public void RemoveGroup(ulong steamId, string group)
    {
        var sid = new SteamID(steamId);
        if (group.StartsWith('@')) AdminManager.RemovePlayerPermissions(sid, group);
        else AdminManager.RemovePlayerFromGroup(sid, true, group.StartsWith('#') ? group : "#" + group);
    }

    /// The flags of a group in admin_groups.json ("#css/admin": {"flags": ["@css/root"]}).
    public IEnumerable<string> GroupPermissions(string group)
    {
        var path = Path.Combine(_cssDir, "configs", "admin_groups.json");
        var name = group.StartsWith('#') ? group : "#" + group;
        try
        {
            if (!File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            });
            foreach (var entry in doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.EnumerateObject() : default)
                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase) && entry.Value.ValueKind == JsonValueKind.Object
                    && entry.Value.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Array)
                    return flags.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).ToList();
            return [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable: treat the group as privileged rather than guess it is not.
            return ["*"];
        }
    }

    public void Log(string message) => _plugin.Logger.LogInformation("{Message}", message);

    /// The framework's own admin_groups.json, and the group table of cs2-VIPCore when it is installed.
    public IEnumerable<string> DiscoverGroups()
        => PrivilegesExtension.JsonKeys(Path.Combine(_cssDir, "configs", "admin_groups.json"))
            .Concat(PrivilegesExtension.JsonKeys(Path.Combine(_cssDir, "configs", "plugins", "VIPCore", "vip.json"), "Groups").Select(g => "vip:" + g));
}
