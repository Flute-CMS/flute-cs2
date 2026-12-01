using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Cvars;
using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;
using FluteConnect.Core.Text;
using Microsoft.Extensions.Logging;

namespace FluteConnect.CSSharp;

/// IGameHost over CounterStrikeSharp.
///
/// Players are only ever looked up through Utilities.GetPlayers() and matched by SteamID — never
/// GetPlayerFromSlot (it wraps whatever entity sits at that index without a type check) and never a
/// controller kept across frames (the object may be freed by then).
internal sealed class CssHost(BasePlugin plugin, string dataDirectory) : IGameHost, ILog
{
    public PlatformInfo Platform { get; } = new() { Software = $"CounterStrikeSharp {CounterStrikeSharp.API.Api.GetVersion()}" };
    public ILog Log => this;
    public string DataDirectory => dataDirectory;
    public IMenuRenderer MenuRenderer { get; set; } = null!;

    public Task<T> RunOnGameThread<T>(Func<T> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Server.NextFrame is safe to call from any thread; the callback runs on the game thread.
        Server.NextFrame(() =>
        {
            try { tcs.SetResult(action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public IReadOnlyList<OnlinePlayer> GetPlayers()
        => Utilities.GetPlayers().Select(Snapshot).OfType<OnlinePlayer>().ToList();

    internal static OnlinePlayer? Snapshot(CCSPlayerController? p)
    {
        if (p is null || !p.IsValid || p.IsBot || p.IsHLTV || p.AuthorizedSteamID is not { } sid) return null;
        var groups = AdminManager.GetPlayerAdminData(sid)?.Groups.ToList() ?? [];
        var stats = p.ActionTrackingServices?.MatchStats;
        return new OnlinePlayer(sid.SteamId64, p.Slot, p.UserId ?? -1, p.PlayerName, (int)p.Ping, p.TeamNum, groups,
            stats?.Kills ?? 0, stats?.Deaths ?? 0, stats?.Assists ?? 0, stats?.HeadShotKills ?? 0, p.Score);
    }

    internal static CCSPlayerController? Find(ulong steamId)
        => Utilities.GetPlayers().FirstOrDefault(p => p.IsValid && !p.IsBot && p.AuthorizedSteamID?.SteamId64 == steamId);

    public string MapName => Server.MapName;
    public int MaxPlayers => Server.MaxPlayers;
    public string HostName => ConVar.Find("hostname")?.StringValue ?? "";

    public (int Ct, int T) TeamScores
    {
        get
        {
            var teams = Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager").ToList();
            return (teams.FirstOrDefault(t => t.TeamNum == 3)?.Score ?? 0, teams.FirstOrDefault(t => t.TeamNum == 2)?.Score ?? 0);
        }
    }

    private static CCSGameRules? Rules
        => Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;

    public int RoundsPlayed => Rules?.TotalRoundsPlayed ?? 0;
    public bool Warmup => Rules?.WarmupPeriod ?? false;

    public void ExecuteServerCommand(string command) => Server.ExecuteCommand(command);

    public void Kick(ulong steamId, string reason)
    {
        // kickid shows the reason to the player; Disconnect() can't carry text.
        if (Find(steamId)?.UserId is { } userId)
            Server.ExecuteCommand($"kickid {userId} \"{Placeholders.SanitizeArg(reason)}\"");
    }

    public void PrintChat(ulong steamId, string message) => Find(steamId)?.PrintToChat(message);
    public void PrintChatAll(string message) => Server.PrintToChatAll(message);
    public void PrintConsole(ulong steamId, string message) => Find(steamId)?.PrintToConsole(message);

    public void PrintCenter(ulong steamId, string message, int seconds, bool html)
    {
        var p = Find(steamId);
        if (p is null) return;
        if (html) p.PrintToCenterHtml(message, seconds);
        else p.PrintToCenter(message);
    }

    public void Info(string message) => plugin.Logger.LogInformation("{Message}", message);
    public void Warn(string message) => plugin.Logger.LogWarning("{Message}", message);
    public void Error(string message, Exception? ex = null) => plugin.Logger.LogError(ex, "{Message}", message);
    public void Debug(string message) => plugin.Logger.LogDebug("{Message}", message);
}
