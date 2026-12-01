namespace FluteConnect.Extensions;

/// Console templates for popular plugins, verified against their sources (September 2026).
/// Owners override any line through `custom_integrations` in config.json when a plugin renames a
/// command — several of these plugins let admins rename commands.
///
/// Values available in templates: {steamid} (SteamID64), {steam2}, {steam32}, {userid}, {slot},
/// {name}, {reason}, {minutes}, {seconds}, {group}, {amount}, {immunity}, {admin} (the site moderator's
/// name, "Flute" when the site sent none), {ref} (the site's handle of a sanction, may be empty), and
/// {online} — always empty,
/// but only resolvable while the player is connected, which marks a line as online-only. A line whose
/// placeholder can't be filled (e.g. {userid} of an offline player) makes the registry try the next
/// variant or integration.
public static class BuiltInIntegrations
{
    /// CounterStrikeSharp plugins. Every command below is allowed from the server console.
    /// None of the admin plugins here or in Swiftly() takes the admin's name as a command argument (the
    /// console is always the author), so no built-in template uses {admin}.
    public static Dictionary<string, IntegrationSpec> CounterStrikeSharp() => new(StringComparer.OrdinalIgnoreCase)
    {
        // daffyyyy/CS2-SimpleAdmin — durations in minutes, 0 = permanent.
        ["simpleadmin"] = new()
        {
            Detect = ["CS2-SimpleAdmin"],
            Commands =
            {
                [Ops.Ban] = "css_ban #{userid} {minutes} \"{reason}\"",
                [Ops.BanOffline] = "css_addban {steamid} {minutes} \"{reason}\"",
                [Ops.Unban] = "css_unban {steamid}",
                [Ops.Gag] = "css_gag #{userid} {minutes} \"{reason}\"",
                [Ops.GagOffline] = "css_addgag {steamid} {minutes} \"{reason}\"",
                [Ops.Mute] = "css_mute #{userid} {minutes} \"{reason}\"",
                [Ops.MuteOffline] = "css_addmute {steamid} {minutes} \"{reason}\"",
                [Ops.Ungag] = "css_ungag {steamid}",
                [Ops.Unmute] = "css_unmute {steamid}",
                [Ops.AdminAdd] = "css_addadmin {steamid} \"{name}\" #{group} {immunity} {minutes}",
                [Ops.AdminRemove] = "css_deladmin {steamid}",
                [Ops.AdminReload] = "css_reloadadmins",
            },
        },
        // Iksix/Iks_Admin — minutes; reason is mandatory; offline commands take a bare SteamID64.
        ["iksadmin"] = new()
        {
            Detect = ["IksAdmin"],
            Commands =
            {
                [Ops.Ban] = "css_ban #{userid} {minutes} \"{reason}\"",
                [Ops.BanOffline] = "css_addban {steamid} {minutes} \"{reason}\"",
                [Ops.Unban] = "css_unban {steamid} \"{reason}\"",
                [Ops.Gag] = "css_gag #{userid} {minutes} \"{reason}\"",
                [Ops.GagOffline] = "css_addgag {steamid} {minutes} \"{reason}\"",
                [Ops.Mute] = "css_mute #{userid} {minutes} \"{reason}\"",
                [Ops.MuteOffline] = "css_addmute {steamid} {minutes} \"{reason}\"",
                [Ops.Ungag] = "css_removegag {steamid} \"{reason}\"",
                [Ops.Unmute] = "css_removemute {steamid} \"{reason}\"",
                [Ops.AdminAdd] = "css_am_add {steamid} \"{name}\" {minutes} this {group}",
                // css_am_remove takes the database admin id, not a SteamID — no removal by SteamID.
                [Ops.AdminReload] = "css_am_reload",
            },
        },
        // partiusfabaa/cs2-VIPCore — time unit follows its TimeMode (default 0 = seconds).
        ["vipcore"] = new()
        {
            Detect = ["VIPCore"],
            Commands =
            {
                [Ops.VipAdd] = "css_vip_adduser {steamid} {group} {seconds}",
                [Ops.VipRemove] = "css_vip_deleteuser {steamid}",
                [Ops.VipReload] = "css_vip_reload",
            },
        },
        // Ganter1234/Shop-Core — `#` marks a SteamID64; offline works only for players it has seen.
        ["shopcore"] = new()
        {
            Detect = ["Shop"],
            Commands =
            {
                [Ops.CreditsAdd] = "css_add_credits #{steamid} {amount}",
                [Ops.CreditsTake] = "css_take_credits #{steamid} {amount}",
            },
        },
        // ABKAM2023/CS2-LevelsRanks-Core — console-only commands; negative exp takes.
        ["levelsranks"] = new()
        {
            Detect = ["LevelsRanks", "[LR] Core"],
            Commands =
            {
                [Ops.ExpAdd] = "css_lvl_giveexp {steamid} {amount}",
                [Ops.ExpTake] = "css_lvl_giveexp {steamid} -{amount}",
            },
        },
    };

    /// SwiftlyS2 plugins (SwiftlyS2-Plugins organisation). Admins commands carry the `sw_` prefix;
    /// VIPCore/ShopCore register raw names.
    public static Dictionary<string, IntegrationSpec> Swiftly() => new(StringComparer.OrdinalIgnoreCase)
    {
        // SwiftlyS2-Plugins/Admins — durations are TimeSpan strings, 0 = permanent.
        ["admins"] = new()
        {
            Detect = ["Admins.Core", "Admins"],
            Commands =
            {
                [Ops.Ban] = "sw_ban {steamid} {seconds}s \"{reason}\"",
                [Ops.BanOffline] = "sw_ban {steamid} {seconds}s \"{reason}\"",
                [Ops.Unban] = "sw_unban {steamid}",
                [Ops.Gag] = "sw_gag {steamid} {seconds}s \"{reason}\"",
                [Ops.GagOffline] = "sw_gago {steamid} {seconds}s \"{reason}\"",
                [Ops.Mute] = "sw_mute {steamid} {seconds}s \"{reason}\"",
                [Ops.MuteOffline] = "sw_muteo {steamid} {seconds}s \"{reason}\"",
                [Ops.Ungag] = "sw_ungag {steamid}",
                [Ops.Unmute] = "sw_unmute {steamid}",
                [Ops.AdminRemove] = "sw_admins remove {steamid}",
                [Ops.AdminReload] = "sw_reloadadmins",
            },
        },
        // SwiftlyS2-Plugins/VIPCore — works offline; time unit follows its TimeMode (default seconds).
        ["vipcore"] = new()
        {
            Detect = ["VIPCore"],
            Commands =
            {
                [Ops.VipAdd] = "vip_adduser {steamid} {group} {seconds}",
                [Ops.VipRemove] = "vip_deleteuser {steamid}",
            },
        },
        // SwiftlyS2-Plugins/ShopCore — online players only (the registry defers otherwise).
        ["shopcore"] = new()
        {
            Detect = ["ShopCore"],
            Commands =
            {
                [Ops.CreditsAdd] = "givecredits {steamid} {amount}{online}",
                [Ops.CreditsTake] = "takecredits {steamid} {amount}{online}",
            },
        },
    };
}
