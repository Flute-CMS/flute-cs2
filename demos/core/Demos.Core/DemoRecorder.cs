using System.Text.Json.Nodes;

namespace Demos.Core;

/// Recording lifecycle + per-match metadata (docs/demos/reference.md), the managed twin of demos.cpp.
/// Every public method runs on the game thread; the adapters only translate framework events into
/// these calls.
public sealed class DemoRecorder : IDisposable
{
    public const string PluginName = "Demos";
    /// Relative to game/csgo: the path tv_record receives and the directory crash recovery scans.
    public const string DemoRelativeDir = "addons/data/demos";

    // tv_record writes nothing while SourceTV is off, so these two go out with voice capture off too.
    private static readonly string[] RecordCommands = ["tv_enable_dynamic 1", "tv_enable 1"];
    private static readonly string[] SourceTvCommands = [.. RecordCommands, "tv_relayvoice 1", "tv_transmitall 1"];
    private static readonly TimeSpan ParticipantRefresh = TimeSpan.FromSeconds(2);
    private static ulong s_counter;

    private readonly IDemoHost _host;
    private readonly string _demoDir;
    private readonly Dictionary<int, DateTime> _lastSeen = [];
    private JsonObject? _meta;
    private JsonObject _round = [];
    /// Players and score as last seen while the map was alive.
    private JsonArray _players = [];
    private (int Ct, int T) _scores;
    private bool _sourceTvPrepared;
    /// The .dem another recorder told the engine to write (a second Demos build, a match plugin):
    /// GOTV has one recording, so this plugin stays idle until that one stops.
    private string? _foreign;

    public DemoConfig Config { get; }
    public Uploader Uploader { get; }
    public bool IsRecording => _meta is not null;
    public ulong? CurrentUuid => _meta?["demo_uuid"]?.GetValue<ulong>();

    /// csgoDir = the game/csgo directory. The uploader is injectable for tests.
    public DemoRecorder(IDemoHost host, DemoConfig config, string csgoDir, Uploader? uploader = null)
    {
        _host = host;
        Config = config;
        _demoDir = Path.Combine(csgoDir, DemoRelativeDir);
        Uploader = uploader ?? new Uploader(config, _demoDir, host);
    }

    /// Plugin load: demo dir, SourceTV defaults, upload worker, crash recovery (off the game thread).
    public void Load()
    {
        EnsureDemoDir();
        ApplySourceTvConfig(force: false);
        Uploader.Start();
        _ = Task.Run(() =>
        {
            try { Uploader.ScanPending(); }
            catch (Exception ex) { _host.Error($"[Demos] crash-recovery scan failed: {ex.Message}"); }
        });
    }

    /// Unload (also hot reload): the running recording is closed so its metadata is final and the
    /// next load resumes it. Uploads in flight are cancelled; the files stay on disk.
    public void Dispose()
    {
        if (IsRecording)
        {
            _host.ServerCommand("tv_stoprecord");
            Stop();
        }
        Uploader.Dispose();
    }

    public IEnumerable<string> Status() => Uploader.Status(Config.VoiceCapture);

    // ------------------------------------------------------------------ commands

    /// `tv_record` from the console. true = handled (nobody else sees the bare command).
    /// path = the file of a `tv_record <file>`: ours, or another recorder's, which GOTV switches to.
    public bool OnTvRecordCommand(int argCount, string? path = null)
    {
        if (argCount > 1)
        {
            if (IsRecording && path == OwnPath(CurrentUuid!.Value))
            {
                _host.Info("[Demos] tv_record: passing through to engine (extra args).");
                return false;
            }
            _foreign = path ?? "";
            if (IsRecording)
            {
                // The engine already writes the other file: no tv_stoprecord, it would stop theirs.
                _host.Info($"[Demos] another recorder took GOTV ({path}): this recording ends here.");
                Stop();
            }
            else _host.Info($"[Demos] another recorder is writing GOTV ({path}): Demos waits until it stops.");
            return false;
        }
        // Already recording: another recorder may hook the bare command too, so it is not swallowed.
        // If that one takes GOTV, its tv_record <file> above ends ours.
        if (IsRecording)
        {
            _host.Info("[Demos] Demo recording already in progress.");
            return false;
        }
        Start();
        return true;
    }

    /// `tv_stoprecord` from anywhere: finalise metadata; the engine then stops GOTV itself.
    public void OnTvStopRecordCommand()
    {
        _foreign = null;
        if (!IsRecording) return;
        _host.Info("[Demos] Stopping demo recording...");
        Stop();
    }

    /// map / changelevel / host_workshop_map / ds_workshop_changelevel: stop before the map unloads
    /// so the upload is queued.
    public void OnMapChanging() => StopForMap(mapGone: false);

    /// Map end, also on shutdown: the game's entities may already be freed, and reading them then
    /// crashes the server, so the recording closes with what was seen last.
    public void OnMapEnd() => StopForMap(mapGone: true);

    private void StopForMap(bool mapGone)
    {
        _foreign = null;
        if (!IsRecording) return;
        _host.ServerCommand("tv_stoprecord");
        Stop(mapGone);
    }

    // ------------------------------------------------------------------ game events

    public void OnRoundStart()
    {
        if (IsRecording)
        {
            CaptureVoiceParticipants();
            Observe();
            FlushCurrentRound();
            // Once per round, not only at start: a crash mid-match still leaves the roster and the
            // rounds played on disk, so the recovered demo is neither empty nor anonymous.
            WriteSnapshot();
        }
        else
        {
            _host.NextFrame(() => { if (!IsRecording) Start(); });
        }
    }

    public void OnRoundEnd(int winnerTeam, bool warmupEnd)
    {
        if (!IsRecording) return;
        var (roundNum, warmup) = _host.GetRoundState();
        _round["winner"] = warmupEnd ? "" : winnerTeam == 2 ? "T" : "CT";
        _round["warmup"] = warmupEnd || warmup;
        _round["round_num"] = roundNum;
        _host.NextFrame(() => { if (IsRecording) Observe(); });
    }

    /// cs_win_panel_match.
    public void OnMatchEnd()
    {
        if (!IsRecording) return;
        _host.ServerCommand("tv_stoprecord");
        Stop();
    }

    public void OnPlayerDeath(DeathInfo d)
    {
        if (!IsRecording) return;
        Array(_round, "events").Add(new JsonObject
        {
            ["time"] = Now(),
            ["event"] = "player_death",
            ["data"] = new JsonObject
            {
                ["victim"] = Ref(d.Victim),
                ["attacker"] = Ref(d.Attacker),
                ["assister"] = d.Assister is { } a ? Ref(a) : null,
                ["weapon"] = MetaJson.Sanitize(d.Weapon),
                ["headshot"] = d.Headshot,
                ["dominated"] = d.Dominated,
                ["revenge"] = d.Revenge,
                ["wipe"] = d.Wipe,
                ["penetrated"] = d.Penetrated,
                ["noscope"] = d.NoScope,
                ["throughsmoke"] = d.ThroughSmoke,
                ["attackerblinded"] = d.AttackerBlinded,
                ["distance"] = d.Distance,
            },
        });
    }

    /// Chat from a real player (the adapter filters bots / SourceTV). Commands (! and /) are skipped.
    public void OnChat(PlayerRef who, string text, bool team)
    {
        if (!IsRecording || string.IsNullOrEmpty(text) || text[0] is '!' or '/') return;
        var msg = Ref(who);
        msg["message"] = MetaJson.Sanitize(text);
        msg["time"] = Now();
        msg["team"] = team;
        Array(_round, "chat").Add(msg);
    }

    /// A voice packet or a join: remember the slot → SteamID mapping for the voice extractor.
    public void OnPlayerSeen(int slot)
    {
        if (!IsRecording || !Config.VoiceCapture) return;
        if (_host.GetPlayers().FirstOrDefault(p => p.Slot == slot) is { } p) Remember(p, force: false);
    }

    // ------------------------------------------------------------------ lifecycle

    internal void Start()
    {
        if (IsRecording)
        {
            _host.Info("[Demos] Demo recording already in progress.");
            return;
        }
        if (_foreign is not null) return;

        _host.Info("[Demos] Starting demo recording...");
        if (!EnsureDemoDir())
        {
            _host.Info("[Demos] demo directory unavailable — recording aborted.");
            return;
        }
        ApplySourceTvConfig(force: true);

        var uuid = GenerateUuid();
        _meta = new JsonObject
        {
            ["demo_uuid"] = uuid,
            ["map"] = MetaJson.Sanitize(_host.MapName),
            ["start_time"] = Now(),
            ["rounds"] = new JsonArray(),
        };
        // Taken once: the upload may finish on the next map, when the bridge already reports a new match.
        if (MetaJson.Sanitize(_host.MatchId) is { Length: > 0 } matchId) _meta["match_id"] = matchId;
        _round = [];
        InitVoiceMetadata();

        _host.ServerCommand($"tv_record \"{OwnPath(uuid)}\"");
        // resumable from this moment on, even if the server never reaches stop
        WriteSnapshot();
    }

    private static string OwnPath(ulong uuid) => $"{DemoRelativeDir}/{uuid}.dem";

    internal void Stop(bool mapGone = false)
    {
        if (_meta is null) return;
        if (!mapGone)
        {
            CaptureVoiceParticipants();
            Observe();
        }
        FlushCurrentRound();
        _meta["ct_score"] = _scores.Ct;
        _meta["t_score"] = _scores.T;
        _meta["end_time"] = Now();

        var uuid = CurrentUuid!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var jsonPath = Path.Combine(_demoDir, uuid + ".json");
        var demoPath = Path.Combine(_demoDir, uuid + ".dem");

        // An idle server fires round_start in warmup and then records forever. Participants only ever
        // hold real players, so an empty list means nobody played. Only trusted with voice capture on —
        // with it off the list is empty by construction.
        var sawRealPlayers = _meta["voice"]?["participants"] is JsonArray { Count: > 0 };
        var meta = _meta;
        Reset();

        if (Config.VoiceCapture && !sawRealPlayers)
        {
            _host.Info($"[Demos] discarding {uuid} — no players connected during the recording");
            TryDelete(jsonPath);
            Uploader.DiscardWhenClosed(demoPath);
            return;
        }

        var json = MetaJson.Dump(meta);
        if (!WriteAtomic(jsonPath, json)) _host.Error($"[Demos] failed to write {jsonPath}");

        if (!Config.UploadsEnabled)
            _host.Info($"[Demos] upload skipped (URL not configured) — kept {jsonPath}/.dem on disk");
        else
            Uploader.EnqueueWhenClosed(uuid, demoPath, json);
    }

    private void Reset()
    {
        _meta = null;
        _round = [];
        _players = [];
        _scores = default;
        _lastSeen.Clear();
    }

    private void Observe()
    {
        _scores = _host.GetScores();
        _players = PlayersSnapshot();
    }

    /// A round is appended when the next round_start fires, or at stop. A round that neither ended nor
    /// saw a kill or a chat line (the round_start right after tv_record) carries nothing and is skipped.
    private void FlushCurrentRound()
    {
        if (_meta is null || _round.Count == 0) return;
        _round["players"] = _players.DeepClone();
        _round["time"] = Now();
        ((JsonArray)_meta["rounds"]!).Add(_round);
        _round = [];
    }

    private JsonArray PlayersSnapshot()
    {
        var players = new JsonArray();
        foreach (var p in _host.GetPlayers())
        {
            if (p.Stats is not { } s) continue;
            var entry = Ref(new PlayerRef(p.Name, p.SteamId));
            entry["team"] = TeamName(p.Team);
            entry["data"] = new JsonObject
            {
                ["kills"] = s.Kills,
                ["deaths"] = s.Deaths,
                ["assists"] = s.Assists,
                ["damage"] = s.Damage,
                ["equipment_value"] = s.EquipmentValue,
                ["money_saved"] = s.MoneySaved,
                ["kill_reward"] = s.KillReward,
                ["live_time"] = s.LiveTime,
                ["headshot_kills"] = s.HeadshotKills,
                ["objective"] = s.Objective,
                ["cash_earned"] = s.CashEarned,
                ["utility_damage"] = s.UtilityDamage,
                ["enemies_flashed"] = s.EnemiesFlashed,
            };
            players.Add(entry);
            Remember(p, force: false);
        }
        return players;
    }

    private void WriteSnapshot()
    {
        if (CurrentUuid is not { } uuid) return;
        WriteAtomic(Path.Combine(_demoDir, $"{uuid}.json"), MetaJson.Dump(_meta!));
    }

    // ------------------------------------------------------------------ voice

    private void ApplySourceTvConfig(bool force)
    {
        if (_sourceTvPrepared && !force) return;
        foreach (var cmd in Config.VoiceCapture ? SourceTvCommands : RecordCommands) _host.ServerCommand(cmd);
        _sourceTvPrepared = true;
    }

    private void InitVoiceMetadata()
    {
        _lastSeen.Clear();
        if (!Config.VoiceCapture)
        {
            _meta!["voice"] = new JsonObject { ["enabled"] = false, ["storage"] = "none", ["reason"] = "disabled_by_config" };
            return;
        }

        _meta!["voice"] = new JsonObject
        {
            ["enabled"] = true,
            ["storage"] = "embedded_in_sourcetv_demo",
            ["capture_source"] = "SourceTV/GOTV",
            ["sourcetv_listen_all"] = true,
            ["server_auto_config"] = new JsonArray([.. SourceTvCommands.Select(c => (JsonNode)c)]),
            ["separation"] = new JsonObject
            {
                ["stage"] = "postprocess_demo",
                ["speaker_key"] = "voice packet sender slot mapped through participants[].slot/steamid64",
                ["timing_key"] = "demo tick mapped to match timeline by the demo parser",
                ["recommended_output"] = "voice_segments[] grouped by steamid64 with start_tick/end_tick/start_seconds/end_seconds and audio path",
            },
            ["playback_console"] = new JsonObject
            {
                ["tv_listen_voice_indices"] = "-1",
                ["tv_listen_voice_indices_h"] = "-1",
            },
            ["privacy_notice_required"] = Config.VoicePrivacyNotice,
            ["participants"] = new JsonArray(),
        };
        CaptureVoiceParticipants();
    }

    private void CaptureVoiceParticipants()
    {
        if (!IsRecording || !Config.VoiceCapture) return;
        foreach (var p in _host.GetPlayers()) Remember(p, force: true);
    }

    private void Remember(LivePlayer p, bool force)
    {
        if (!Config.VoiceCapture || _meta?["voice"]?["participants"] is not JsonArray participants || p.SteamId == 0) return;

        var now = DateTime.UtcNow;
        if (!force)
        {
            if (_lastSeen.TryGetValue(p.Slot, out var seen) && now - seen < ParticipantRefresh) return;
            _lastSeen[p.Slot] = now;
        }

        _host.MakeSourceTvHear(p.Slot);

        var steamId = p.SteamId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var name = MetaJson.Sanitize(p.Name);
        var unix = Now();
        foreach (var node in participants)
        {
            if (node is JsonObject existing && existing["steamid64"]?.GetValue<string>() == steamId)
            {
                existing["name"] = name;
                existing["slot"] = p.Slot;
                existing["team"] = TeamName(p.Team);
                existing["last_seen_time"] = unix;
                return;
            }
        }

        participants.Add(new JsonObject
        {
            ["steamid64"] = steamId,
            ["name"] = name,
            ["slot"] = p.Slot,
            ["team"] = TeamName(p.Team),
            ["first_seen_time"] = unix,
            ["last_seen_time"] = unix,
        });
    }

    // ------------------------------------------------------------------ helpers

    private static string TeamName(int team) => team == 2 ? "T" : "CT";

    private static JsonObject Ref(PlayerRef p) => new()
    {
        ["name"] = MetaJson.Sanitize(p.Name),
        ["steamid64"] = p.SteamId.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static JsonArray Array(JsonObject obj, string key)
    {
        if (obj[key] is JsonArray a) return a;
        var created = new JsonArray();
        obj[key] = created;
        return created;
    }

    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// time * 1e6 + counter: monotonic, collision-free across restarts for any realistic rate,
    /// never overflows int63 — the same scheme as demos.cpp.
    internal static ulong GenerateUuid()
    {
        var n = Interlocked.Increment(ref s_counter);
        return (ulong)Now() * 1_000_000UL + (n % 1_000_000UL);
    }

    private bool EnsureDemoDir()
    {
        try
        {
            Directory.CreateDirectory(_demoDir);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Error($"[Demos] cannot create demo dir {_demoDir}: {ex.Message}");
            return false;
        }
    }

    /// .tmp + rename: never a half-written .json on disk.
    internal static bool WriteAtomic(string path, string body)
    {
        var tmp = path + ".tmp";
        try
        {
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                f.Write(bytes);
                f.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (IOException) { }
            return false;
        }
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _host.Warn($"[Demos] cannot delete {path}: {ex.Message}"); }
    }
}
