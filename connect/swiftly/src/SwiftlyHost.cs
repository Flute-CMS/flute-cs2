using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;
using FluteConnect.Core.Text;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace FluteConnect.Swiftly;

/// IGameHost over SwiftlyS2. Players are looked up by SteamID each time (never cached across frames).
/// A player's "groups" are their SwiftlyS2 permissions.
internal sealed class SwiftlyHost(ISwiftlyCore core) : IGameHost, ILog
{
    public PlatformInfo Platform { get; } = new() { Software = $"SwiftlyS2 {Generated.SwiftlyApi}+" };
    public ILog Log => this;
    public string DataDirectory => core.PluginDataDirectory;
    public IMenuRenderer MenuRenderer { get; set; } = null!;

    public Task<T> RunOnGameThread<T>(Func<T> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.Scheduler.NextTick(() =>
        {
            try { tcs.SetResult(action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public IReadOnlyList<OnlinePlayer> GetPlayers()
        => core.PlayerManager.GetAllPlayers().Select(Snapshot).OfType<OnlinePlayer>().ToList();

    internal OnlinePlayer? Snapshot(IPlayer? p)
    {
        if (p is null || !p.IsValid || p.IsFakeClient || !p.IsAuthorized || p.SteamID == 0) return null;
        var controller = p.Controller;
        var stats = controller.ActionTrackingServices?.MatchStats;
        return new OnlinePlayer(p.SteamID, p.Slot, p.UserID, p.Name, (int)controller.Ping, controller.TeamNum,
            core.Permission.GetPlayerPermissions(p.SteamID).ToList(),
            stats?.Kills ?? 0, stats?.Deaths ?? 0, stats?.Assists ?? 0, stats?.HeadShotKills ?? 0, controller.Score);
    }

    internal IPlayer? Find(ulong steamId) => core.PlayerManager.GetPlayerFromSteamId(steamId, allowUnauthorized: false);

    public string MapName => core.Engine.GlobalVars.MapName.Value ?? "";
    public int MaxPlayers => core.PlayerManager.MaxPlayers;
    public string HostName => core.ConVar.Find<string>("hostname")?.Value ?? "";

    public (int Ct, int T) TeamScores
    {
        get
        {
            var teams = core.EntitySystem.GetAllEntitiesByDesignerName<CCSTeam>("cs_team_manager").ToList();
            return (teams.FirstOrDefault(t => t.TeamNum == 3)?.Score ?? 0, teams.FirstOrDefault(t => t.TeamNum == 2)?.Score ?? 0);
        }
    }

    public int RoundsPlayed => core.EntitySystem.GetGameRules()?.TotalRoundsPlayed ?? 0;
    public bool Warmup => core.EntitySystem.GetGameRules()?.WarmupPeriod ?? false;

    public void ExecuteServerCommand(string command) => core.Engine.ExecuteCommand(command);

    public void Kick(ulong steamId, string reason)
    {
        if (Find(steamId) is { } p) core.Engine.ExecuteCommand($"kickid {p.UserID} \"{Placeholders.SanitizeArg(reason)}\"");
    }

    public void PrintChat(ulong steamId, string message) => Find(steamId)?.SendChat(message);
    public void PrintChatAll(string message) => core.PlayerManager.SendChat(message);
    public void PrintConsole(ulong steamId, string message) => Find(steamId)?.SendConsole(message);

    public void PrintCenter(ulong steamId, string message, int seconds, bool html)
    {
        var p = Find(steamId);
        if (p is null) return;
        if (html) p.SendCenterHTML(message, seconds * 1000);
        else p.SendCenter(message);
    }

    public void Info(string message) => core.Logger.LogInformation("{Message}", message);
    public void Warn(string message) => core.Logger.LogWarning("{Message}", message);
    public void Error(string message, Exception? ex = null) => core.Logger.LogError(ex, "{Message}", message);
    public void Debug(string message) => core.Logger.LogDebug("{Message}", message);
}
