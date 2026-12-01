using System.Net;
using FluteConnect.Core.Config;
using FluteConnect.Core.Extensions;
using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;
using FluteConnect.Core.Text;

namespace FluteConnect.Core.Commands;

public sealed record Outcome(string Status, string? Reason = null, int? RetryIn = null)
{
    public static readonly Outcome Done = new(AckStatus.Done);
    public static Outcome Failed(string reason) => new(AckStatus.Failed, reason);
    public static Outcome Offline() => new(AckStatus.Deferred, AckReason.PlayerOffline, 60);
    public static readonly Outcome Unsupported = Failed(AckReason.UnsupportedAction);
    public static readonly Outcome InvalidArgs = Failed(AckReason.InvalidArgs);
}

/// Runs one command from the site: raw console lines (our own "RCON" channel — no CS2 RCON needed),
/// the few actions that are the bridge's own (kick, messages, menu), and whatever extension plugins
/// registered (bans, groups, …). Game thread only.
public sealed class CommandExecutor
{
    public static readonly IReadOnlySet<string> BuiltIn = new HashSet<string>(StringComparer.Ordinal)
    {
        "player.kick", "message.player", "message.broadcast", "message.title", "notify.player", "menu.refresh",
        Access.WhitelistGate.EnforceAction,
    };

    private readonly IGameHost _host;
    private readonly ConnectConfig _config;
    private readonly ExtensionHub _extensions;
    private readonly Action<ulong?> _onMenuRefresh;
    private readonly Action _onEnforce;

    private sealed record Ctx(LinkCommand Command, ulong? SteamId, OnlinePlayer? Online)
    {
        public string? Arg(string key) => Command.Args.GetString(key);
    }

    public CommandExecutor(IGameHost host, ConnectConfig config, ExtensionHub extensions, Action<ulong?> onMenuRefresh, Action? onEnforce = null)
    {
        _onEnforce = onEnforce ?? (() => { });
        _host = host;
        _config = config;
        _extensions = extensions;
        _onMenuRefresh = onMenuRefresh;
    }

    /// Action names reported in platform.capabilities (PROTOCOL.md §3): only what can run right now, so
    /// an action of an extension that is not installed is never offered by the site.
    public IEnumerable<string> Capabilities()
        => BuiltIn.Concat(_extensions.ActionNames).Concat(_config.AllowRawCommands ? ["raw"] : []);

    public Outcome Execute(LinkCommand command, IReadOnlyList<OnlinePlayer> players)
    {
        var steamId = command.SteamId;
        var online = steamId is { } sid ? players.FirstOrDefault(p => p.SteamId == sid) : null;
        if (command.RequireOnline && online is null) return Outcome.Offline();

        if (command.Kind == "raw") return Raw(command, steamId, online);
        var c = new Ctx(command, steamId, online);
        return command.Action switch
        {
            "player.kick" => Kick(c),
            "message.player" => MessagePlayer(c),
            "message.broadcast" => Broadcast(c),
            "message.title" => Title(c),
            "notify.player" => Notify(c),
            "menu.refresh" => MenuRefresh(c),
            Access.WhitelistGate.EnforceAction => Enforce(),
            _ => _extensions.Run(command, steamId, online) ?? Outcome.Unsupported,
        };
    }

    private Outcome Raw(LinkCommand command, ulong? steamId, OnlinePlayer? online)
    {
        if (!_config.AllowRawCommands || string.IsNullOrWhiteSpace(command.Command)) return Outcome.Unsupported;

        var values = steamId is { } id ? Placeholders.ForPlayer(id, online?.Slot, online?.UserId, online?.Name) : [];
        if (online is null && command.Player?.Name is { Length: > 0 } offlineName) values["name"] = Placeholders.SiteText(offlineName, 64);

        var unresolved = Placeholders.Unresolved(command.Command, values);
        if (unresolved.Count > 0)
            return Placeholders.NeedsOnline(unresolved) ? Outcome.Offline() : Outcome.InvalidArgs;
        var line = Placeholders.Apply(command.Command, values);

        if (CommandGuard.FindBlocked(line, _config.CommandBlacklist) is { } rule)
        {
            _host.Log.Warn($"Command #{command.Id} refused by command_blacklist ('{rule}'): {line}");
            return Outcome.InvalidArgs;
        }

        if (_config.Debug) _host.Log.Info($"Command #{command.Id}: {line}");
        _host.ExecuteServerCommand(line);
        return Outcome.Done;
    }

    /// Drop the whitelist answers and check everyone online now.
    private Outcome Enforce()
    {
        _onEnforce();
        return Outcome.Done;
    }

    private Outcome Kick(Ctx c)
    {
        if (c.Online is null) return Outcome.Offline();
        _host.Kick(c.Online.SteamId, Placeholders.SiteText(c.Arg("reason"), 128));
        return Outcome.Done;
    }

    private Outcome MessagePlayer(Ctx c)
    {
        if (c.Online is null) return Outcome.Offline();
        if (c.Arg("text") is not { Length: > 0 } text) return Outcome.InvalidArgs;
        _host.PrintChat(c.Online.SteamId, Chat(text));
        return Outcome.Done;
    }

    private Outcome Broadcast(Ctx c)
    {
        if (c.Arg("text") is not { Length: > 0 } text) return Outcome.InvalidArgs;
        _host.PrintChatAll(Chat(text));
        return Outcome.Done;
    }

    private Outcome Title(Ctx c)
    {
        var title = c.Arg("title") ?? "";
        var subtitle = c.Arg("subtitle") ?? "";
        if (title.Length == 0 && subtitle.Length == 0) return Outcome.InvalidArgs;

        var seconds = (int)Math.Clamp(c.Command.Args.GetLong("stay") ?? 5, 1, 30);
        var html = $"<font class='fontSize-l'>{WebUtility.HtmlEncode(title)}</font>"
                   + (subtitle.Length > 0 ? $"<br>{WebUtility.HtmlEncode(subtitle)}" : "");

        if (c.SteamId is not null)
        {
            if (c.Online is null) return Outcome.Offline();
            _host.PrintCenter(c.Online.SteamId, html, seconds, html: true);
        }
        else
        {
            foreach (var p in _host.GetPlayers()) _host.PrintCenter(p.SteamId, html, seconds, html: true);
        }

        return Outcome.Done;
    }

    private Outcome Notify(Ctx c)
    {
        if (c.Online is null) return Outcome.Offline();
        var title = c.Arg("title") ?? "";
        var text = c.Arg("text") ?? "";
        if (title.Length == 0 && text.Length == 0) return Outcome.InvalidArgs;
        ShowNotify(c.Online.SteamId, title, text, c.Arg("icon"));
        return Outcome.Done;
    }

    /// [game thread] Toast through the menu renderer (cs2-menus/Panorama) when it has one, chat otherwise.
    public void ShowNotify(ulong steamId, string title, string text, string? icon)
    {
        var type = icon is "error" or "warning" ? icon : "success";
        if (_host.MenuRenderer.Notify(steamId, title, text, type, 5f)) return;
        _host.PrintChat(steamId, Chat(title.Length > 0 ? $"{{green}}{title}{{default}} {text}" : text));
    }

    private Outcome MenuRefresh(Ctx c)
    {
        _onMenuRefresh(c.SteamId);
        return Outcome.Done;
    }

    private string Chat(string text) => ChatText.Render($"{_config.ChatPrefix} {text}");
}
