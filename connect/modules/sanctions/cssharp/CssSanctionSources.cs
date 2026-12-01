using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Entities;
using FluteConnect.Extensions;

namespace FluteSanctions.CSSharp;

/// Bans and chat/voice blocks issued through the server's admin plugin, taken from that plugin's own
/// events and passed to SanctionsExtension.Report.
///
/// Both plugins publish their API as a PluginCapability. The capability is keyed by the API interface
/// type, so that type is taken from the assembly the admin plugin has already loaded (shared/…Api).
internal sealed class CssSanctionSources(SanctionsExtension flute, Action<string> log)
{
    private readonly PluginEvents _events = new();

    /// [game thread] Safe to call again: admin plugins reload, and their old API object stops firing.
    public void Attach()
    {
        _events.Clear();

        // daffyyyy/CS2-SimpleAdmin. It has no event for unban/ungag/unmute, so lifts are not reported.
        Use("CS2-SimpleAdmin", "CS2-SimpleAdminApi", "CS2_SimpleAdminApi.ICS2_SimpleAdminApi", "simpleadmin:api", (api, type) =>
        {
            _events.Subscribe(api, type, "OnPlayerPenaltied", this, nameof(OnSimpleAdminPenalty));
            _events.Subscribe(api, type, "OnPlayerPenaltiedAdded", this, nameof(OnSimpleAdminPenalty));
        });

        // Iksix/Iks_Admin.
        Use("IksAdmin", "IksAdminApi", "IksAdminApi.IIksAdminApi", "iksadmin:core", (api, type) =>
        {
            _events.Subscribe(api, type, "OnBanPost", this, nameof(OnIksBan));
            _events.Subscribe(api, type, "OnCommPost", this, nameof(OnIksComm));
            _events.Subscribe(api, type, "SuccessUnban", this, nameof(OnIksUnban));
            _events.Subscribe(api, type, "SuccessUnComm", this, nameof(OnIksUnComm));
        });
    }

    public void Detach() => _events.Clear();

    private void Use(string plugin, string assembly, string apiType, string capability, Action<object, Type> subscribe)
    {
        foreach (var type in PluginEvents.FindTypes(assembly, apiType))
        {
            try
            {
                var handle = Activator.CreateInstance(typeof(PluginCapability<>).MakeGenericType(type), capability)!;
                if (handle.GetType().GetMethod("Get")!.Invoke(handle, null) is not { } api) continue;
                subscribe(api, type);
                log($"Sanctions issued through {plugin} are reported to the site");
                return;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is KeyNotFoundException)
            {
                // The API assembly is loaded but the plugin behind it is not.
            }
            catch (Exception ex)
            {
                log($"{plugin} is installed but its API is not the one this plugin knows; its sanctions are not reported ({ex.Message})");
            }
        }
    }

    // --- CS2-SimpleAdmin: (PlayerInfo | SteamID target, PlayerInfo? admin, PenaltyType, reason, minutes, penaltyId, serverId)

    public void OnSimpleAdminPenalty<TTarget, TAdmin, TPenalty>(TTarget target, TAdmin admin, TPenalty penalty,
        string reason, int minutes, int? penaltyId, int? serverId)
        => Safe(() =>
        {
            if ((target as SteamID ?? PluginEvents.Get(target, "SteamId") as SteamID)?.SteamId64 is not { } steamId) return;
            string[] types = penalty?.ToString() switch
            {
                "Ban" => ["ban"],
                "Gag" => ["gag"],
                "Mute" => ["mute"],
                "Silence" => ["gag", "mute"],
                _ => [],
            };

            foreach (var type in types)
                flute.Report(new SanctionReport(steamId, type, Lifted: false, "simpleadmin")
                {
                    Name = PluginEvents.Get(target, "Name") as string,
                    Reason = reason,
                    Seconds = Math.Max(0, minutes) * 60L,
                    AdminSteamId = (PluginEvents.Get(admin, "SteamId") as SteamID)?.SteamId64,
                    AdminName = PluginEvents.Get(admin, "Name") as string,
                });
        });

    // --- Iks_Admin: PlayerBan / PlayerComm records; these fire off the game thread.

    public HookResult OnIksBan(object ban, ref bool announce)
    {
        Safe(() => Iks(ban, ["ban"], lifted: false, PluginEvents.Get(ban, "Admin")));
        return HookResult.Continue;
    }

    public HookResult OnIksComm(object comm, ref bool announce)
    {
        Safe(() => Iks(comm, CommTypes(comm, lifted: false), lifted: false, PluginEvents.Get(comm, "Admin")));
        return HookResult.Continue;
    }

    public void OnIksUnban(object admin, object ban) => Safe(() => Iks(ban, ["ban"], lifted: true, admin));

    public void OnIksUnComm(object admin, object comm) => Safe(() => Iks(comm, CommTypes(comm, lifted: true), lifted: true, admin));

    private static string[] CommTypes(object comm, bool lifted) => PluginEvents.Get(comm, "MuteType") switch
    {
        0 => ["mute"],
        1 => ["gag"],
        2 => lifted ? ["all"] : ["gag", "mute"],
        _ => [],
    };

    private void Iks(object record, string[] types, bool lifted, object? admin)
    {
        // The Post events also fire when the database refused the record; only a stored one has an id.
        if (PluginEvents.Get(record, "Id") is not (int and > 0)) return;
        if (!ulong.TryParse(PluginEvents.Get(record, "SteamId") as string, out var steamId)) return;

        foreach (var type in types)
            flute.Report(new SanctionReport(steamId, type, lifted, "iksadmin")
            {
                Name = PluginEvents.Get(record, "Name") as string,
                Reason = PluginEvents.Get(record, "Reason") as string ?? "",
                Seconds = PluginEvents.Get(record, "Duration") as int? ?? 0,
                // The console admin's SteamId is the word CONSOLE.
                AdminSteamId = ulong.TryParse(PluginEvents.Get(admin, "SteamId") as string, out var adminId) ? adminId : null,
                AdminName = PluginEvents.Get(admin, "Name") as string,
            });
    }

    /// Our handler runs inside the admin plugin's call: an exception here must not break its ban.
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { log($"Unhandled error in a sanction event: {ex}"); }
    }
}
