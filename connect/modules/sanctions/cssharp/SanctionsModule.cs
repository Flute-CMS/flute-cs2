using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using FluteConnect.Api;
using FluteConnect.Core.Text;
using FluteConnect.CSSharp;
using FluteConnect.Extensions;
using Microsoft.Extensions.Logging;

namespace FluteSanctions.CSSharp;

/// CounterStrikeSharp side of the sanctions module.
internal sealed class SanctionsModule : ICssModule, ISanctionsHost
{
    private readonly BasePlugin _plugin;
    private readonly SanctionsExtension _flute;
    private readonly CssSanctionSources _sources;

    public SanctionsModule(BasePlugin plugin, IFluteConnect api, SanctionsConfig config, string statePath)
    {
        _plugin = plugin;
        _flute = new SanctionsExtension(api, this, config, BuiltInIntegrations.CounterStrikeSharp(), statePath);
        _sources = new CssSanctionSources(_flute, Log);
        plugin.RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid }
                && _flute.OnPlayerJoined(sid.SteamId64) is { } reason) Kick(sid.SteamId64, reason);
            return HookResult.Continue;
        });
        plugin.RegisterListener<Listeners.OnMapStart>(_ => AllPluginsLoaded());
        plugin.AddCommandListener("say", OnSay, HookMode.Pre);
        plugin.AddCommandListener("say_team", OnSay, HookMode.Pre);
    }

    /// Safe to call again: an admin plugin may have been reloaded, and its old API object stops firing.
    public void AllPluginsLoaded()
    {
        _flute.Attach();
        _sources.Attach();
    }

    public void Unload()
    {
        _sources.Detach();
        _flute.Detach();
    }

    private HookResult OnSay(CCSPlayerController? caller, CommandInfo info)
        => caller is { IsValid: true, IsBot: false, AuthorizedSteamID: { } sid } && _flute.OnChat(sid.SteamId64)
            ? HookResult.Handled
            : HookResult.Continue;

    private static CCSPlayerController? Find(ulong steamId)
        => Utilities.GetPlayers().FirstOrDefault(p => p.IsValid && !p.IsBot && p.AuthorizedSteamID?.SteamId64 == steamId);

    public void ExecuteServerCommand(string command) => Server.ExecuteCommand(command);

    public bool IsPluginPresent(string name) => Directory.Exists(Path.Combine(CssModuleHost.PluginsDirectory(_plugin), name));

    public void Kick(ulong steamId, string reason)
    {
        if (Find(steamId)?.UserId is { } userId) Server.ExecuteCommand($"kickid {userId} \"{Placeholders.SanitizeArg(reason)}\"");
    }

    public void SetVoiceMuted(ulong steamId, bool muted)
    {
        if (Find(steamId) is { } p) p.VoiceFlags = muted ? VoiceFlags.Muted : VoiceFlags.Normal;
    }

    public void Log(string message) => _plugin.Logger.LogInformation("{Message}", message);
}
