using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using FluteConnect.Core;
using FluteConnect.Core.Host;
using CounterStrikeSharp.API.Core.Capabilities;
using FluteConnect.Api;
using FluteConnect.Core.Config;
using FlutePrivileges;
using FlutePrivileges.CSSharp;
using FluteReports;
using FluteReports.CSSharp;
using FluteSanctions;
using FluteSanctions.CSSharp;
using FluteStats;
using FluteStats.CSSharp;
using System.Text.Json;

namespace FluteConnect.CSSharp;

/// CounterStrikeSharp adapter: forwards framework events and commands to FluteConnector.
/// Everything else lives in the platform-agnostic core.
[MinimumApiVersion(369)]
public sealed class FluteCS2ConnectPlugin : BasePlugin
{
    public override string ModuleName => FluteConnector.PluginName;
    public override string ModuleVersion => VersionInfo.Of(typeof(FluteCS2ConnectPlugin).Assembly);
    public override string ModuleAuthor => "Flute CMS";
    public override string ModuleDescription => "Connects the server to a Flute CMS site (GameLink)";

    private FluteConnector _flute = null!;
    private CssHost _host = null!;
    private readonly List<ICssModule> _modules = [];

    public override void Load(bool hotReload)
    {
        // configs/plugins/FluteCS2Connect/ — survives plugin updates (the plugin folder is replaced).
        var configDir = Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "configs", "plugins", ModuleName));
        _host = new CssHost(this, Path.Combine(configDir, "data"));
        _flute = new FluteConnector(_host, configDir, ModuleVersion);
        _flute.Start();
        _host.MenuRenderer = _flute.Config.MenuRenderer == "chat" ? new CssMenuRenderer() : new CssCenterMenuRenderer(this, () => _flute.Config.Language);
        // Extension plugins (FluteCS2Sanctions, …) find the bridge here whatever the load order.
        Capabilities.RegisterPluginCapability(new PluginCapability<IFluteConnect>(FluteApi.Capability), () => _flute.Extensions);

        RegisterCommands();
        RegisterEvents();
        LoadModules(configDir);

        if (hotReload)
        {
            foreach (var player in _host.GetPlayers()) _flute.OnPlayerJoined(player);
            OnAllPluginsLoaded(hotReload);
        }
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        foreach (var module in _modules) Safe("module", module.AllPluginsLoaded);
    }

    public override void Unload(bool hotReload)
    {
        foreach (var module in _modules) Safe("module unload", module.Unload);
        // Short bounded wait so an in-flight request can finish; never long — unload runs on the game thread.
        _flute.Stop().Wait(TimeSpan.FromSeconds(2));
    }

    /// The modules built into the plugin, each switched by its section of config.json; their state is in data/.
    private void LoadModules(string configDir)
    {
        T? Settings<T>(string section) where T : class, new() => ModuleSections.Load<T>(configDir, section, _host.Log);

        var api = _flute.Extensions;
        if (Settings<Dictionary<string, JsonElement>>("stats") is not null)
            _modules.Add(new StatsModule(this, api));
        if (Settings<SanctionsConfig>("sanctions") is { } sanctions)
            _modules.Add(new SanctionsModule(this, api, sanctions, Path.Combine(configDir, "data", "sanctions.json")));
        if (Settings<ReportsConfig>("reports") is { } reports)
            _modules.Add(new ReportsModule(this, api, reports));
        if (Settings<PrivilegesConfig>("privileges") is { } privileges)
            _modules.Add(new PrivilegesModule(this, api, privileges, Path.Combine(configDir, "data", "grants.json")));
    }

    // ------------------------------------------------------------ commands

    private void RegisterCommands()
    {
        AddCommand("css_flute_setup", "Connect to a Flute site: css_flute_setup <url> <token>", Admin((caller, info) =>
        {
            // Console or RCON only: an in-game admin could point the plugin at a site of their own and collect the token.
            if (caller is not null)
            {
                info.ReplyToCommand("[Flute] css_flute_setup runs only in the server console.");
                return;
            }

            if (info.ArgCount < 3)
            {
                info.ReplyToCommand("Usage: css_flute_setup your-site.com flute_srv_... (the site without https://: the console drops everything after //)");
                return;
            }

            info.ReplyToCommand(_flute.Setup(info.GetArg(1), info.GetArg(2), _host.Info));
        }));

        AddCommand("css_flute_status", "Flute connection status", Admin((_, info) =>
        {
            foreach (var line in _flute.Status()) info.ReplyToCommand(line);
        }));

        AddCommand("css_flute_reload", "Reload Flute config", Admin((_, info) =>
        {
            _flute.Restart();
            info.ReplyToCommand("[Flute] config reloaded");
        }));

        var names = _flute.Config.Commands;
        AddCommand("css_" + names.Link, "Link your Steam account to the site: !link CODE", PlayerOnly((p, info) => _flute.LinkCommand(p, info.ArgString)));
        AddCommand("css_" + names.Balance, "Your site balance", PlayerOnly((p, _) => _flute.BalanceCommand(p)));
        AddCommand("css_" + names.Login, "One-time sign-in link for the site", PlayerOnly((p, _) => _flute.LoginCommand(p)));
        AddCommand("css_" + names.Menu, "Site menu", PlayerOnly((p, _) => _flute.MenuCommand(p.SteamId)));
        AddCommand("css_" + names.Settings, "Your settings", PlayerOnly((p, _) => _flute.SettingsCommand(p.SteamId)));
    }

    /// Server console always; a player needs admin_permission (default @css/root).
    private CommandInfo.CommandCallback Admin(Action<CCSPlayerController?, CommandInfo> body)
        => (caller, info) =>
        {
            if (caller is not null && !AdminManager.PlayerHasPermissions(caller, _flute.Config.AdminPermission))
            {
                info.ReplyToCommand("[Flute] no access");
                return;
            }

            Safe("admin command", () => body(caller, info));
        };

    private CommandInfo.CommandCallback PlayerOnly(Action<OnlinePlayer, CommandInfo> body)
        => (caller, info) =>
        {
            if (CssHost.Snapshot(caller) is { } player) Safe("player command", () => body(player, info));
        };

    // ------------------------------------------------------------ events

    private void RegisterEvents()
    {
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (CssHost.Snapshot(ev.Userid) is { } player) Safe("connect", () => _flute.OnPlayerJoined(player));
            return HookResult.Continue;
        });

        // Steam may authorize after connect_full, when Snapshot above still returned null.
        RegisterListener<Listeners.OnClientAuthorized>((slot, _) =>
        {
            if (Utilities.GetPlayerFromSlot(slot) is { Connected: PlayerConnectedState.Connected } p && CssHost.Snapshot(p) is { } player)
                Safe("authorized", () => _flute.OnPlayerJoined(player));
        });

        RegisterEventHandler<EventPlayerDisconnect>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid } p)
            {
                var (steamId, name, reason) = (sid.SteamId64, p.PlayerName, ev.Reason.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Safe("disconnect", () => _flute.OnPlayerLeft(steamId, name, reason));
            }

            return HookResult.Continue;
        });

        RegisterListener<Listeners.OnMapStart>(map => Safe("map start", () => _flute.OnMapStart(map)));

        AddCommandListener("say", (caller, info) => OnSay(caller, info, team: false), HookMode.Post);
        AddCommandListener("say_team", (caller, info) => OnSay(caller, info, team: true), HookMode.Post);
    }

    private HookResult OnSay(CCSPlayerController? caller, CommandInfo info, bool team)
    {
        if (CssHost.Snapshot(caller) is not { } player) return HookResult.Continue;
        var text = info.GetArg(1);
        Safe("chat", () => _flute.OnChat(player.SteamId, player.Name, text, team));
        return HookResult.Continue;
    }

    /// An exception in our handler must never reach the framework and disturb other plugins.
    private void Safe(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.Error($"Unhandled error in {what}", ex); }
    }
}
