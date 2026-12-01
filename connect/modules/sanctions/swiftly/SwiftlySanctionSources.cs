using FluteConnect.Extensions;
using SwiftlyS2.Shared;

namespace FluteSanctions.Swiftly;

/// Bans and chat/voice blocks issued through SwiftlyS2-Plugins/Admins, taken from the events of its
/// shared interfaces (Admins.Bans.V1, Admins.Comms.V1) and passed to SanctionsExtension.Report.
///
/// A shared interface is resolved by its contract type, so that type is taken from the export assembly
/// SwiftlyS2 has already loaded for Admins.
internal sealed class SwiftlySanctionSources(SanctionsExtension flute, Action<string> log)
{
    private readonly PluginEvents _events = new();

    /// SwiftlyS2 rebuilds the shared interfaces whenever a plugin loads or unloads, and calls this again.
    public void Attach(IInterfaceManager interfaces)
    {
        _events.Clear();
        Use(interfaces, "Admins.Bans.Contract", "Admins.Bans.Contract.IBansManager", "Admins.Bans.V1", "OnAdminBanAdded", "OnAdminBanRemoved");
        Use(interfaces, "Admins.Comms.Contract", "Admins.Comms.Contract.ICommsManager", "Admins.Comms.V1", "OnAdminSanctionAdded", "OnAdminSanctionRemoved");
    }

    public void Detach() => _events.Clear();

    private void Use(IInterfaceManager interfaces, string assembly, string contract, string key, string added, string removed)
    {
        if (!interfaces.HasSharedInterface(key)) return;
        foreach (var type in PluginEvents.FindTypes(assembly, contract))
        {
            try
            {
                var manager = typeof(IInterfaceManager).GetMethod(nameof(IInterfaceManager.GetSharedInterface))!
                    .MakeGenericMethod(type).Invoke(interfaces, [key])!;
                _events.Subscribe(manager, type, added, this, nameof(OnAdded));
                _events.Subscribe(manager, type, removed, this, nameof(OnRemoved));
                log($"Sanctions issued through Admins ({key}) are reported to the site");
                return;
            }
            catch (Exception ex)
            {
                log($"Admins is installed but {key} is not the API this plugin knows; its sanctions are not reported ({ex.Message})");
            }
        }
    }

    // IBan / ISanction; both fire off the game thread.

    public void OnAdded(object record) => Safe(() =>
    {
        if (Target(record) is not { } target) return;
        var (steamId, type) = target;
        flute.Report(new SanctionReport(steamId, type, Lifted: false, "admins")
        {
            Name = PluginEvents.Get(record, "PlayerName") as string,
            Reason = PluginEvents.Get(record, "Reason") as string ?? "",
            Seconds = ((PluginEvents.Get(record, "Length") as long? ?? 0) + 999) / 1000,
            AdminSteamId = PluginEvents.Get(record, "AdminSteamId64") is long and > 0 and var admin ? (ulong)admin : null,
            AdminName = PluginEvents.Get(record, "AdminName") as string,
        });
    });

    public void OnRemoved(object record) => Safe(() =>
    {
        if (Target(record) is not { } target) return;
        var (steamId, type) = target;

        // sw_unban removes every record the player ever had; one that had already run out was not lifted.
        // ExpiresAt is overwritten by the removal, so the term is rebuilt from when it was issued.
        var (created, length) = (PluginEvents.Get(record, "CreatedAt") as long? ?? 0, PluginEvents.Get(record, "Length") as long? ?? 0);
        if (length > 0 && created + length <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return;

        // The record names who issued the sanction, not who lifted it: no admin in the report.
        flute.Report(new SanctionReport(steamId, type, Lifted: true, "admins")
        {
            Name = PluginEvents.Get(record, "PlayerName") as string,
        });
    });

    /// null for a sanction on an IP address alone.
    private static (ulong SteamId, string Type)? Target(object record)
    {
        if (PluginEvents.Get(record, "SteamId64") is not (long and > 0 and var steamId)) return null;
        // IBan has no SanctionKind; ISanction's is Gag or Mute.
        var type = PluginEvents.Get(record, "SanctionKind")?.ToString() switch
        {
            null => "ban",
            "Gag" => "gag",
            "Mute" => "mute",
            _ => null,
        };
        return type is null ? null : ((ulong)steamId, type);
    }

    /// Our handler runs inside the admin plugin's call: an exception here must not break its ban.
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { log($"Unhandled error in a sanction event: {ex}"); }
    }
}
