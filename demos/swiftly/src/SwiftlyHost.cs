using Demos.Core;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Demos.Swiftly;

/// IDemoHost over SwiftlyS2. Players are looked up fresh on every call, never cached across frames.
internal sealed class SwiftlyHost(ISwiftlyCore core, Func<object?> flute) : IDemoHost
{
    public void Info(string message) => core.Logger.LogInformation("{Message}", message);
    public void Warn(string message) => core.Logger.LogWarning("{Message}", message);
    public void Error(string message) => core.Logger.LogError("{Message}", message);

    public string MapName => core.Engine.GlobalVars.MapName.Value ?? "";

    public string? MatchId => FluteConnectLookup.MatchId(flute());

    private static bool IsSourceTv(IPlayer p) => p.Controller is { IsValid: true, IsHLTV: true };

    /// Same filter as the Metamod IsRealPlayer: connected, not a bot, and not SourceTV.
    internal static bool IsReal(IPlayer? p)
        => p is { IsValid: true, IsFakeClient: false } && p.Controller is { IsValid: true, IsHLTV: false } c
           && c.Connected == PlayerConnectedState.Connected;

    /// SteamID is 0 until Steam authorises the player; the controller's m_steamID is what the Metamod
    /// build reads, so fall back to it.
    internal static PlayerRef Ref(IPlayer? p)
    {
        if (p is not { IsValid: true } || p.Controller is not { IsValid: true } c) return PlayerRef.None;
        return new PlayerRef(c.PlayerName, p.SteamID != 0 ? p.SteamID : c.SteamID);
    }

    public IReadOnlyList<LivePlayer> GetPlayers()
        => [.. core.PlayerManager.GetAllPlayers().Where(IsReal).Select(p =>
        {
            var r = Ref(p);
            return new LivePlayer(p.Slot, r.SteamId, r.Name, p.Controller.TeamNum, Stats(p.Controller));
        })];

    private static PlayerStats? Stats(CCSPlayerController c)
    {
        if (c.ActionTrackingServices is not { IsValid: true } ats) return null;
        var s = ats.MatchStats;
        return new PlayerStats(s.Kills, s.Deaths, s.Assists, s.Damage, s.EquipmentValue, s.MoneySaved, s.KillReward,
            s.LiveTime, s.HeadShotKills, s.Objective, s.CashEarned, s.UtilityDamage, s.EnemiesFlashed);
    }

    public (int Ct, int T) GetScores()
    {
        int ct = 0, t = 0;
        foreach (var team in core.EntitySystem.GetAllEntitiesByDesignerName<CCSTeam>("cs_team_manager"))
        {
            if (team.TeamNum == 3) ct = team.Score;
            else if (team.TeamNum == 2) t = team.Score;
        }
        return (ct, t);
    }

    public (int RoundNum, bool Warmup) GetRoundState()
    {
        var rules = core.EntitySystem.GetGameRules();
        return rules is null ? (0, false) : (rules.TotalRoundsPlayed, rules.WarmupPeriod);
    }

    public void ServerCommand(string command) => core.Engine.ExecuteCommand(command);

    public void NextFrame(Action action) => core.Scheduler.NextTick(action);

    /// SwiftlyS2 applies listen overrides in its SetClientListening hook — the same hook the Metamod
    /// build forces for the SourceTV receiver.
    public void MakeSourceTvHear(int slot)
    {
        foreach (var tv in core.PlayerManager.GetAllPlayers().Where(p => p.IsValid && IsSourceTv(p)))
            tv.SetListenOverride(slot, ListenOverride.Hear);
    }
}
