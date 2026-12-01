using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using FluteConnect.Api;
using FluteConnect.CSSharp;

namespace FluteReports.CSSharp;

/// CounterStrikeSharp side of the reports module.
internal sealed class ReportsModule : ICssModule
{
    private readonly ReportsExtension _flute;

    public ReportsModule(BasePlugin plugin, IFluteConnect api, ReportsConfig config)
    {
        _flute = new ReportsExtension(api, config, () => Server.TickCount);
        plugin.AddCommand("css_" + config.Command, "Report a player to the moderators", (caller, _) =>
        {
            if (caller is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid }) _flute.Command(sid.SteamId64);
        });
        plugin.AddCommandListener("say", (caller, info) => OnSay(caller, info, team: false), HookMode.Post);
        plugin.AddCommandListener("say_team", (caller, info) => OnSay(caller, info, team: true), HookMode.Post);
        plugin.RegisterListener<Listeners.OnMapStart>(_ => _flute.OnMapStart());
    }

    public void AllPluginsLoaded() { }

    public void Unload() { }

    private HookResult OnSay(CCSPlayerController? caller, CommandInfo info, bool team)
    {
        if (caller is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid }) _flute.OnChat(sid.SteamId64, info.GetArg(1), team);
        return HookResult.Continue;
    }
}
