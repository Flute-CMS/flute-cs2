using FluteConnect.Core;
using FluteConnect.Core.Host;
using FluteConnect.Api;
using FluteConnect.Core.Config;
using FlutePrivileges;
using FlutePrivileges.Swiftly;
using FluteReports;
using FluteReports.Swiftly;
using FluteSanctions;
using FluteSanctions.Swiftly;
using FluteStats;
using FluteStats.Swiftly;
using System.Text.Json;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.GameEvents;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Plugins;

namespace FluteConnect.Swiftly;

/// SwiftlyS2 adapter: forwards framework events and commands to FluteConnector.
///
/// SwiftlyS2 is its own loader (gameinfo.gi), not a Metamod addon. Commands registered here get the
/// `sw_` prefix in the console (sw_flute_setup) and `!name` in chat.
[PluginMetadata(
    Id = FluteConnector.PluginName,
    Name = FluteConnector.PluginName,
    Version = Generated.Version,
    Author = "Flute CMS",
    Description = "Connects the server to a Flute CMS site (GameLink)",
    Website = "https://github.com/Flute-CMS/FluteCS2Connect",
    MinimumAPIVersion = Generated.SwiftlyApi)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "SwiftlyS2 drives the lifecycle through Unload(), not IDisposable.")]
public sealed class FluteCS2ConnectPlugin(ISwiftlyCore core) : BasePlugin(core)
{
    private FluteConnector _flute = null!;
    private SwiftlyHost _host = null!;
    private readonly List<Guid> _commands = [];
    private readonly List<Guid> _hooks = [];
    private List<ISwiftlyModule>? _modules;
    private Guid? _chatHook;
    private EventDelegates.OnMapLoad? _onMapLoad;
    private EventDelegates.OnClientSteamAuthorize? _onAuthorize;

    public override void Load(bool hotReload)
    {
        Init();
        _flute.Start();
        LoadModules();

        RegisterCommands();
        RegisterEvents();

        if (hotReload)
            foreach (var player in _host.GetPlayers()) _flute.OnPlayerJoined(player);
    }

    /// Extension plugins (FluteCS2Sanctions, …) take the bridge from here in their UseSharedInterface.
    public override void ConfigureSharedInterface(IInterfaceManager interfaceManager)
    {
        Init();
        interfaceManager.AddSharedInterface<IFluteConnect, FluteConnect.Core.Extensions.ExtensionHub>(FluteApi.SharedInterface, _flute.Extensions);
    }

    /// The sanctions module listens to the admin plugin's shared interfaces, rebuilt whenever a plugin comes or goes.
    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        Init();
        LoadModules();
        foreach (var module in _modules!) Safe("module", () => module.UseSharedInterface(interfaceManager));
    }

    /// The modules built into the plugin, each switched by its section of config.json; their state is in the plugin's data folder.
    private void LoadModules()
    {
        if (_modules is not null) return;
        _modules = [];
        var configDir = Core.Configuration.BasePath;
        T? Settings<T>(string section) where T : class, new() => ModuleSections.Load<T>(configDir, section, _host.Log);

        var api = _flute.Extensions;
        if (Settings<Dictionary<string, JsonElement>>("stats") is not null)
            _modules.Add(new StatsModule(Core, api));
        if (Settings<SanctionsConfig>("sanctions") is { } sanctions)
            _modules.Add(new SanctionsModule(Core, api, sanctions, Path.Combine(Core.PluginDataDirectory, "sanctions.json")));
        if (Settings<ReportsConfig>("reports") is { } reports)
            _modules.Add(new ReportsModule(Core, api, reports));
        if (Settings<PrivilegesConfig>("privileges") is { } privileges)
            _modules.Add(new PrivilegesModule(Core, api, privileges, Path.Combine(Core.PluginDataDirectory, "grants.json")));
    }

    /// SwiftlyS2 may ask for shared interfaces before Load: the connector must exist either way.
    private void Init()
    {
        if (_flute is not null) return;
        _host = new SwiftlyHost(Core);
        // Configuration.BasePath = configs/plugins/FluteCS2Connect (survives updates); state goes to
        // PluginDataDirectory for the same reason.
        _flute = new FluteConnector(_host, Core.Configuration.BasePath, Generated.Version);
        _host.MenuRenderer = new SwiftlyMenuRenderer(Core, _host, () => _flute.Config.Language);
    }

    public override void Unload()
    {
        foreach (var module in _modules ?? []) Safe("module unload", module.Unload);
        foreach (var id in _commands) Core.Command.UnregisterCommand(id);
        foreach (var id in _hooks) Core.GameEvent.Unhook(id);
        if (_chatHook is { } chat) Core.Command.UnhookClientChat(chat);
        if (_onMapLoad is not null) Core.Event.OnMapLoad -= _onMapLoad;
        if (_onAuthorize is not null) Core.Event.OnClientSteamAuthorize -= _onAuthorize;
        (_host.MenuRenderer as IDisposable)?.Dispose();
        _flute.Stop().Wait(TimeSpan.FromSeconds(2));
    }

    // ------------------------------------------------------------ commands

    private void RegisterCommands()
    {
        Admin("flute_setup", "Connect to a Flute site: sw_flute_setup <url> <token>", ctx =>
        {
            // Console or RCON only: an in-game admin could point the plugin at a site of their own and collect the token.
            if (ctx.IsSentByPlayer)
            {
                ctx.Reply("[Flute] sw_flute_setup runs only in the server console.");
                return;
            }

            if (ctx.Args.Length < 2)
            {
                ctx.Reply("Usage: sw_flute_setup your-site.com flute_srv_... (the site without https://: the console drops everything after //)");
                return;
            }

            ctx.Reply(_flute.Setup(ctx.Args[0], ctx.Args[1], _host.Info));
        });
        Admin("flute_status", "Flute connection status", ctx =>
        {
            foreach (var line in _flute.Status()) ctx.Reply(line);
        });
        Admin("flute_reload", "Reload Flute config", ctx =>
        {
            _flute.Restart();
            ctx.Reply("[Flute] config reloaded");
        });

        var names = _flute.Config.Commands;
        Player(names.Link, "Link your Steam account: !link CODE", (p, ctx) => _flute.LinkCommand(p, string.Join(' ', ctx.Args)));
        Player(names.Balance, "Your site balance", (p, _) => _flute.BalanceCommand(p));
        Player(names.Login, "One-time sign-in link", (p, _) => _flute.LoginCommand(p));
        Player(names.Menu, "Site menu", (p, _) => _flute.MenuCommand(p.SteamId));
        Player(names.Settings, "Your settings", (p, _) => _flute.SettingsCommand(p.SteamId));
    }

    private void Admin(string name, string help, Action<ICommandContext> body)
        => _commands.Add(Core.Command.RegisterCommand(name, ctx =>
        {
            // The console always may; SwiftlyS2 skips permission checks for it. A player needs admin_permission.
            if (ctx.IsSentByPlayer && ctx.Sender is { } p && !Core.Permission.PlayerHasPermission(p.SteamID, _flute.Config.AdminPermission))
            {
                ctx.Reply("[Flute] no access");
                return;
            }

            Safe(name, () => body(ctx));
        }, registerRaw: false, permission: "", helpText: help));

    private void Player(string name, string help, Action<OnlinePlayer, ICommandContext> body)
        => _commands.Add(Core.Command.RegisterCommand(name, ctx =>
        {
            if (ctx.IsSentByPlayer && _host.Snapshot(ctx.Sender) is { } player) Safe(name, () => body(player, ctx));
        }, registerRaw: false, permission: "", helpText: help));

    // ------------------------------------------------------------ events

    private void RegisterEvents()
    {
        _hooks.Add(Core.GameEvent.HookPost<EventPlayerConnectFull>(ev =>
        {
            if (_host.Snapshot(ev.UserIdPlayer) is { } player) Safe("connect", () => _flute.OnPlayerJoined(player));
            return HookResult.Continue;
        }));

        // Steam may authorize after connect_full, when Snapshot above still returned null; IsValid in
        // Snapshot keeps a player who is still connecting out.
        _onAuthorize = ev =>
        {
            if (_host.Snapshot(Core.PlayerManager.GetPlayer(ev.PlayerId)) is { } player) Safe("authorized", () => _flute.OnPlayerJoined(player));
        };
        Core.Event.OnClientSteamAuthorize += _onAuthorize;

        _hooks.Add(Core.GameEvent.HookPost<EventPlayerDisconnect>(ev =>
        {
            if (ev.XuID != 0)
            {
                var (steamId, name, reason) = (ev.XuID, ev.Name, ev.Reason.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Safe("disconnect", () => _flute.OnPlayerLeft(steamId, name, reason));
            }

            return HookResult.Continue;
        }));

        _onMapLoad = ev => Safe("map start", () => _flute.OnMapStart(ev.MapName));
        Core.Event.OnMapLoad += _onMapLoad;

        _chatHook = Core.Command.HookClientChat((playerId, text, teamOnly) =>
        {
            if (_host.Snapshot(Core.PlayerManager.GetPlayer(playerId)) is not { } player) return HookResult.Continue;
            Safe("chat", () => _flute.OnChat(player.SteamId, player.Name, text, teamOnly));
            return HookResult.Continue;
        });
    }

    /// An exception in our handler must never reach the framework and disturb other plugins.
    private void Safe(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.Error($"Unhandled error in {what}", ex); }
    }
}
