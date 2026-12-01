namespace Demos.Core;

/// Everything the core needs from a plugin framework. One implementation per platform
/// (cssharp/, swiftly/) plus a fake in the tests.
///
/// Threading: every member except the log methods is called on the game thread only. The log methods
/// are also called from the upload worker, so implementations must be thread-safe there (both
/// frameworks' ILogger are).
public interface IDemoHost
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);

    /// Map name at this moment (gpGlobals->mapname).
    string MapName { get; }

    /// Id of the current match as FluteCS2Connect reports it in sync.match; null when the bridge is not loaded.
    string? MatchId { get; }

    /// Connected humans: no bots, no SourceTV, no disconnected slots. Stats may be null when the
    /// controller has no action tracking services (the player is then left out of round snapshots).
    IReadOnlyList<LivePlayer> GetPlayers();

    /// Round wins from the cs_team_manager entities (TeamNum 3 = CT, 2 = T).
    (int Ct, int T) GetScores();

    /// CCSGameRules m_totalRoundsPlayed / m_bWarmupPeriod; (0, false) when the rules are unavailable.
    (int RoundNum, bool Warmup) GetRoundState();

    /// One console line, queued to the engine like ServerCommand.
    void ServerCommand(string command);

    void NextFrame(Action action);

    /// Make SourceTV hear this player's voice (Metamod: forced SetClientListening; managed
    /// frameworks: a listen override on the SourceTV client). No-op when SourceTV is not in the game yet.
    void MakeSourceTvHear(int slot);
}

/// A player reference as the metadata stores it. SteamId 0 = world / bot / invalid slot.
public sealed record PlayerRef(string Name, ulong SteamId)
{
    public static readonly PlayerRef None = new("", 0);
}

/// m_pActionTrackingServices->m_matchStats(), cumulative for the match.
public sealed record PlayerStats(
    int Kills, int Deaths, int Assists, int Damage, int EquipmentValue, int MoneySaved, int KillReward,
    int LiveTime, int HeadshotKills, int Objective, int CashEarned, int UtilityDamage, int EnemiesFlashed);

/// Team uses the engine numbering (2 = T, 3 = CT, 1 = spectator).
public sealed record LivePlayer(int Slot, ulong SteamId, string Name, int Team, PlayerStats? Stats);

public sealed record DeathInfo(
    PlayerRef Victim, PlayerRef Attacker, PlayerRef? Assister, string Weapon, bool Headshot,
    int Dominated, int Revenge, int Wipe, int Penetrated, bool NoScope, bool ThroughSmoke,
    bool AttackerBlinded, double Distance);
