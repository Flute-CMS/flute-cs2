using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using Demos.Core;
using Microsoft.Extensions.Logging;

namespace Demos.CSSharp;

/// IDemoHost over CounterStrikeSharp. Controllers are looked up fresh on every call and never kept
/// across frames (the native object may be gone by then).
internal sealed class CssHost(BasePlugin plugin) : IDemoHost
{
    public void Info(string message) => plugin.Logger.LogInformation("{Message}", message);
    public void Warn(string message) => plugin.Logger.LogWarning("{Message}", message);
    public void Error(string message) => plugin.Logger.LogError("{Message}", message);

    public string MapName => Server.MapName;

    /// Asked on every call: the bridge may load, unload or reload at any time.
    public string? MatchId => FluteConnectLookup.MatchId(FluteConnectLookup.Find(type =>
    {
        var capability = Activator.CreateInstance(typeof(PluginCapability<>).MakeGenericType(type), FluteConnectLookup.Capability)!;
        return capability.GetType().GetMethod("Get")!.Invoke(capability, null);
    }));

    private static IEnumerable<CCSPlayerController> Controllers()
        => Utilities.FindAllEntitiesByDesignerName<CCSPlayerController>("cs_player_controller").Where(c => c.IsValid);

    /// Same filter as the Metamod IsRealPlayer: connected, not a bot, and not SourceTV.
    internal static bool IsReal(CCSPlayerController? c)
        => c is { IsValid: true, IsBot: false, IsHLTV: false } && c.Connected == PlayerConnectedState.Connected;

    public IReadOnlyList<LivePlayer> GetPlayers()
        => [.. Controllers().Where(IsReal).Select(c => new LivePlayer(c.Slot, c.SteamID, c.PlayerName, c.TeamNum, Stats(c)))];

    private static PlayerStats? Stats(CCSPlayerController c)
    {
        if (c.ActionTrackingServices?.MatchStats is not { } s) return null;
        return new PlayerStats(s.Kills, s.Deaths, s.Assists, s.Damage, s.EquipmentValue, s.MoneySaved, s.KillReward,
            s.LiveTime, s.HeadShotKills, s.Objective, s.CashEarned, s.UtilityDamage, s.EnemiesFlashed);
    }

    internal static PlayerRef Ref(CCSPlayerController? c)
        => c is { IsValid: true } ? new PlayerRef(c.PlayerName, c.SteamID) : PlayerRef.None;

    public (int Ct, int T) GetScores()
    {
        int ct = 0, t = 0;
        foreach (var team in Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager"))
        {
            if (team.TeamNum == 3) ct = team.Score;
            else if (team.TeamNum == 2) t = team.Score;
        }
        return (ct, t);
    }

    public (int RoundNum, bool Warmup) GetRoundState()
    {
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        return rules is null ? (0, false) : (rules.TotalRoundsPlayed, rules.WarmupPeriod);
    }

    public void ServerCommand(string command) => Server.ExecuteCommand(command);

    public void NextFrame(Action action) => Server.NextFrame(action);

    /// CounterStrikeSharp applies listen overrides in its SetClientListening hook — the same hook the
    /// Metamod build forces for the SourceTV receiver.
    public void MakeSourceTvHear(int slot)
    {
        var sender = Controllers().FirstOrDefault(c => c.Slot == slot);
        if (sender is null) return;
        foreach (var tv in Controllers().Where(c => c.IsHLTV))
            tv.SetListenOverride(sender, ListenOverride.Hear);
    }
}
