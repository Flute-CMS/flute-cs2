using System.Diagnostics;
using System.Globalization;
using FluteConnect.Core.Access;
using FluteConnect.Core.Commands;
using FluteConnect.Core.Config;
using FluteConnect.Core.Events;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;
using FluteConnect.Api;
using FluteConnect.Core.Extensions;
using FluteConnect.Core.Menu;
using FluteConnect.Core.Protocol;
using FluteConnect.Core.Text;

namespace FluteConnect.Core;

/// The whole plugin minus the framework: sync loop, command queue, events, player commands, menu.
/// A platform adapter constructs one, forwards framework events to the On* methods and chat/console
/// commands to the *Command methods, and implements IGameHost. Nothing else.
///
/// Threading: methods documented [game thread] must be called from the game thread. The sync loop
/// runs on a background task and hops to the game thread (IGameHost.RunOnGameThread) for anything that
/// touches the engine: reading the player list, executing commands, printing.
public sealed class FluteConnector : IPlayerFeedback, IAsyncDisposable
{
    public const string PluginName = "FluteCS2Connect";

    private readonly IGameHost _host;
    private readonly string _configDir;
    private readonly HttpMessageHandler? _httpHandler;
    private readonly EventBuffer _events = new();
    private readonly Dictionary<ulong, DateTime> _cooldown = [];
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    // One instance for the connector's lifetime: a Restart must not leave two objects writing state.json.
    private readonly LocalState _state;
    private readonly Dictionary<ulong, DateTimeOffset> _joined = [];
    private MatchState? _match;
    private CommandExecutor _executor = null!;
    private FluteApiClient? _client;
    private CancellationTokenSource? _loopCts;
    private Task? _loop;
    private long _nextSyncTicks;

    public ConnectConfig Config { get; private set; } = new();
    public MenuService Menu { get; }
    /// The local API for extension plugins; the adapter publishes it the framework's way.
    public ExtensionHub Extensions { get; }
    public WhitelistGate Whitelist { get; }
    public string PluginVersion { get; }

    // Status for flute_status.
    public DateTimeOffset? LastSyncOk { get; private set; }
    public string? LastError { get; private set; }
    public int? ServerId { get; private set; }

    /// `httpHandler` exists for tests (a fake site); plugins pass nothing.
    public FluteConnector(IGameHost host, string configDir, string pluginVersion, HttpMessageHandler? httpHandler = null)
    {
        _httpHandler = httpHandler;
        _host = host;
        _configDir = configDir;
        PluginVersion = pluginVersion;
        _state = new LocalState(Path.Combine(host.DataDirectory, "state.json"));
        Menu = new MenuService(host, this, () => Config.Language);
        Menu.ActionSucceeded += RequestEarlySync;
        Extensions = new ExtensionHub(host, this);
        Whitelist = new WhitelistGate(host, PlayerCardAsync, () => Config.Language, Path.Combine(host.DataDirectory, "whitelist.json"));
    }

    // ---------------------------------------------------------------- lifecycle

    /// [game thread] Loads config.json and starts the sync loop (when configured).
    public void Start()
    {
        (LastSyncOk, LastError, ServerId) = (null, null, null);
        Config = ConfigStore.Load(_configDir, out var error);
        if (error is not null) _host.Log.Error($"config.json is invalid, running on defaults until it is fixed: {error}");

        _executor = new CommandExecutor(_host, Config, Extensions, sid => Menu.Invalidate(sid), Whitelist.Enforce);

        if (!Config.IsConfigured)
        {
            if (Config.Url.Length > 0 && ConnectConfig.CheckUrl(Config.Url, Config.AllowInsecureHttp) is { } problem)
                _host.Log.Warn($"Not connecting to {Config.Url}: {problem}");
            else
                _host.Log.Warn($"Not connected to a site yet. Run in the server console: flute_setup <site url> <server token> (config: {Path.Combine(_configDir, ConfigStore.FileName)})");
            return;
        }

        _client = new FluteApiClient(Config, $"{PluginName}/{PluginVersion} ({_host.Platform.Software})", _httpHandler);
        Menu.Client = _client;
        _loopCts = new CancellationTokenSource();
        Interlocked.Exchange(ref _nextSyncTicks, 0);
        var ct = _loopCts.Token;
        _loop = Task.Run(() => RunLoopAsync(ct), ct);
        _host.Log.Info($"Connecting to {Config.Url}");
    }

    /// Cancels the loop without waiting for it. Never block the game thread on the loop: it may itself
    /// be waiting for a game-thread hop, which would deadlock until a timeout. The old client is
    /// disposed once the old loop has actually finished.
    public Task Stop()
    {
        var (cts, loop, client) = (_loopCts, _loop ?? Task.CompletedTask, _client);
        (_loopCts, _loop, _client) = (null, null, null);
        Menu.Client = null;
        cts?.Cancel();
        return loop.ContinueWith(_ =>
        {
            client?.Dispose();
            cts?.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// [game thread] flute_reload / after setup: re-read config.json and reconnect.
    public void Restart()
    {
        _ = Stop();
        Start();
    }

    public async ValueTask DisposeAsync() => await Stop().ConfigureAwait(false);

    /// [game thread] flute_setup <url> <token>. Returns a human answer; the connection result arrives
    /// through `report` once the first sync finishes.
    public string Setup(string url, string token, Action<string> report)
    {
        url = url.Trim().TrimEnd('/');
        token = token.Trim();
        if (url.TrimEnd(':').ToLowerInvariant() is "https" or "http") return "The console drops everything after //: type the site without https:// or in quotes";
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        var config = ConfigStore.Load(_configDir, out var error);
        if (error is not null) return $"config.json is broken, fix it first: {error}";
        if (ConnectConfig.CheckUrl(url, config.AllowInsecureHttp) is { } problem) return problem;
        if (!token.StartsWith("flute_srv_", StringComparison.Ordinal))
            return "The token must start with flute_srv_ — copy it from Admin → Servers → server → GameLink";

        config.Url = url;
        config.Token = token;
        ConfigStore.Save(_configDir, config);

        Restart();
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 30 && LastSyncOk is null && LastError is null; i++) await Task.Delay(500).ConfigureAwait(false);
            var message = LastSyncOk is not null ? $"Connected to {url} (server #{ServerId})" : $"Connection failed: {LastError ?? "no answer"}";
            await _host.RunOnGameThread(() => { report(message); return true; }).ConfigureAwait(false);
        });
        return $"Saved. Connecting to {url}…";
    }

    /// Lines for flute_status. The token is never shown, only its public prefix.
    public IEnumerable<string> Status()
    {
        yield return $"{PluginName} {PluginVersion} on {_host.Platform.Software}";
        yield return Config.IsConfigured
            ? $"Site: {Config.Url} (token {Config.Token[..Math.Min(16, Config.Token.Length)]}…)"
            : "Site: not configured — flute_setup <url> <token>";
        yield return $"Last sync: {(LastSyncOk is { } ok ? ok.ToString("u", CultureInfo.InvariantCulture) : "never")}, server #{ServerId?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
        yield return $"Last error: {LastError ?? "none"}";
        yield return $"Queue: {_state.PendingCount} waiting, {_state.AckCount} acks unsent, {_events.Count} events buffered ({_events.Dropped} dropped)";
        var extensions = Extensions.Owners.ToList();
        yield return $"Extensions: {(extensions.Count > 0 ? string.Join(", ", extensions) : "none")}";
        yield return $"Menu renderer: {_host.MenuRenderer.Features.Name}";
        yield return $"Whitelist: {(Whitelist.Active ? "on" : "off")}, revision {Whitelist.Revision}";
    }

    // ---------------------------------------------------------------- sync loop

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(Math.Max(10, Config.MaxBackoffSeconds)));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTime.UtcNow.Ticks >= Interlocked.Read(ref _nextSyncTicks))
                {
                    try
                    {
                        var next = await SyncOnceAsync(ct).ConfigureAwait(false);
                        backoff.Reset();
                        ScheduleSync(next);
                    }
                    catch (FluteApiException ex)
                    {
                        var delay = backoff.Next(ex.RetryAfter);
                        ScheduleSync(delay);
                        ReportSyncFailure(ex, delay, backoff.Failures);
                    }
                }

                await ProcessDueAsync(ct).ConfigureAwait(false);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Never let the loop die: a dead loop is a server silently cut off from the site.
                _host.Log.Error("Sync loop error", ex);
                await Task.Delay(5000, ct).ConfigureAwait(false);
            }
        }
    }

    private void ReportSyncFailure(FluteApiException ex, TimeSpan delay, int failures)
    {
        LastError = ex.Code switch
        {
            "unauthorized" => "the site does not know this server's key — reset the token in the admin panel and run flute_setup again",
            "invalid_signature" => "signature rejected — check the server clock (±60 s)",
            _ => $"{ex.Code}: {ex.Message}",
        };

        // First failure and then every 10th: an unreachable site must not flood the console.
        if (failures == 1 || failures % 10 == 0)
            _host.Log.Warn($"Sync failed ({LastError}); retrying in {delay.TotalSeconds:0}s");
    }

    private void ScheduleSync(TimeSpan delay) => Interlocked.Exchange(ref _nextSyncTicks, DateTime.UtcNow.Add(delay).Ticks);

    /// A purchase or a new player: pull commands now instead of waiting up to next_sync.
    public void RequestEarlySync()
    {
        var soon = DateTime.UtcNow.AddSeconds(1).Ticks;
        long current;
        do
        {
            current = Interlocked.Read(ref _nextSyncTicks);
            if (current <= soon) return;
        }
        while (Interlocked.CompareExchange(ref _nextSyncTicks, soon, current) != current);
    }

    private async Task<TimeSpan> SyncOnceAsync(CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException("not configured");
        var request = await _host.RunOnGameThread(BuildSyncRequest).ConfigureAwait(false);
        request.Acks = _state.PeekAcks(100);
        var events = _events.Take();
        request.Events = events;

        SyncResponse response;
        try
        {
            response = await client.SyncAsync(request, ct).ConfigureAwait(false);
        }
        catch
        {
            _events.Return(events);
            throw;
        }

        _state.RemoveAcks(request.Acks);
        LastSyncOk = DateTimeOffset.UtcNow;
        LastError = null;
        ServerId = response.ServerId;

        var now = DateTimeOffset.UtcNow;
        foreach (var command in response.Commands) _state.Receive(command, now);
        _state.PruneDone(now);

        var (menuVersion, menuEnabled, data) = (response.MenuVersion, response.MenuEnabled, response.Data);
        await _host.RunOnGameThread(() =>
        {
            Extensions.Dispatch(data);
            if (data is { ValueKind: System.Text.Json.JsonValueKind.Object } d && d.TryGetProperty("whitelist", out var whitelist)) Whitelist.OnState(whitelist);
            Menu.OnMenuVersion(menuVersion);
            Menu.Enabled = menuEnabled;
            return true;
        }).ConfigureAwait(false);

        // More events than one sync carries: drain a few extra batches right away.
        for (var i = 0; i < 5 && _events.Count > 0; i++)
        {
            var batch = _events.Take();
            try { await client.SendEventsAsync(batch, ct).ConfigureAwait(false); }
            catch (FluteApiException) { _events.Return(batch); break; }
        }

        var seconds = response.NextSync ?? Config.SyncIntervalSeconds;
        return TimeSpan.FromSeconds(Math.Clamp(seconds, Config.MinSyncIntervalSeconds, Config.MaxSyncIntervalSeconds));
    }

    private SyncRequest BuildSyncRequest()
    {
        var features = _host.MenuRenderer.Features;
        var capabilities = new PlatformCapabilities
        {
            Actions = _executor.Capabilities().ToList(),
            Link = true,
            Menu = new MenuCapabilities
            {
                Images = features.Images,
                Descriptions = features.Descriptions,
                Html = features.Html,
                MaxItemsPerPage = features.MaxItemsPerPage,
                MaxTitleLen = features.MaxTitleLen,
            },
        };

        var groups = Extensions.ServerGroups();
        capabilities.Groups = groups;

        var now = DateTimeOffset.UtcNow;
        var players = _host.GetPlayers();
        var metrics = new Dictionary<string, object?>
        {
            ["map"] = _host.MapName,
            ["hostname"] = _host.HostName,
            ["queued_commands"] = _state.PendingCount,
            ["extensions"] = string.Join(',', Extensions.Owners),
            ["menu_renderer"] = features.Name,
        };
        foreach (var (key, value) in Extensions.Metrics) metrics[key] = value;

        return new SyncRequest
        {
            Platform = new PlatformInfo
            {
                Game = "cs2",
                Software = _host.Platform.Software,
                Plugin = $"{PluginName}/{PluginVersion}",
                Capabilities = capabilities,
            },
            Full = true,
            Uptime = (long)(now - ProcessStart()).TotalSeconds,
            MaxPlayers = _host.MaxPlayers,
            Metrics = metrics,
            Match = Match(now),
            Players = players.Select(p =>
            {
                var extra = Extensions.Extra(p.SteamId);
                extra["flutecs2"] = new Dictionary<string, object?> { ["slot"] = p.Slot, ["userid"] = p.UserId };
                return new PlayerState
                {
                    Identity = Identity.Steam(p.SteamId),
                    Name = p.Name,
                    Ping = p.Ping,
                    Groups = groups is null ? null : p.Groups.Concat(Extensions.PlayerGroups(p.SteamId)).Distinct().Take(50).ToList(),
                    Stats = new PlayerStats
                    {
                        Kills = Math.Max(0, p.Kills), Deaths = Math.Max(0, p.Deaths), Assists = Math.Max(0, p.Assists),
                        Headshots = Math.Max(0, p.Headshots), Score = p.Score, Team = p.TeamKey,
                        ConnectedSeconds = _joined.TryGetValue(p.SteamId, out var since) ? Math.Max(0, (long)(now - since).TotalSeconds) : null,
                    },
                    Extra = extra,
                };
            }).ToList(),
        };
    }

    /// [game thread] One match per map start: the id every event of this map carries as match_id.
    private MatchState Match(DateTimeOffset now)
    {
        _match ??= NewMatch(_host.MapName, now);

        var (ct, t) = _host.TeamScores;
        _match.Round = _host.RoundsPlayed + 1;
        _match.Teams = [new MatchTeam("ct", "Counter-Terrorists", ct), new MatchTeam("t", "Terrorists", t)];
        return _match;
    }

    private static MatchState NewMatch(string map, DateTimeOffset now)
        => new() { Id = Guid.NewGuid().ToString("N")[..16], Map = map, StartedAt = now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) };

    /// [game thread]
    internal MatchInfo? CurrentMatch()
    {
        if (_host.MapName.Length == 0) return null;
        var m = Match(DateTimeOffset.UtcNow);
        return new MatchInfo(m.Id, m.Map, m.Round, m.Teams.Select(t => new TeamInfo(t.Key, t.Name, t.Score)).ToList(), _host.Warmup);
    }

    internal async Task<System.Text.Json.JsonElement> PlayerCardAsync(ulong steamId)
    {
        var client = _client ?? throw new FluteApiException(null, "not_configured", "the bridge is not connected to a site");
        return await client.GetPlayerRawAsync(Identity.Steam(steamId), CancellationToken.None).ConfigureAwait(false);
    }

    private DateTimeOffset ProcessStart()
    {
        try { return Process.GetCurrentProcess().StartTime.ToUniversalTime(); }
        catch (Exception) { return _startedAt; }
    }

    /// Executes due commands on the game thread and reports the outcomes right away (ack batching:
    /// one request for everything that finished in this tick; on failure they ride on the next sync).
    private async Task ProcessDueAsync(CancellationToken ct)
    {
        var due = _state.TakeDue(DateTimeOffset.UtcNow);
        if (due.Count > 0)
        {
            await _host.RunOnGameThread(() =>
            {
                var players = _host.GetPlayers();
                foreach (var command in due)
                {
                    Outcome outcome;
                    try
                    {
                        outcome = _executor.Execute(command, players);
                    }
                    catch (Exception ex)
                    {
                        _host.Log.Error($"Command #{command.Id} ({command.Action ?? "raw"}) threw", ex);
                        outcome = Outcome.Failed(ex.Message);
                    }

                    _state.Complete(command, outcome.Status, outcome.Reason, DateTimeOffset.UtcNow, outcome.RetryIn);
                }

                return true;
            }).ConfigureAwait(false);
        }

        if (_client is { } client && _state.AckCount > 0 && due.Count > 0)
        {
            var acks = _state.PeekAcks(100);
            try
            {
                await client.AckAsync(acks, ct).ConfigureAwait(false);
                _state.RemoveAcks(acks);
            }
            catch (FluteApiException ex)
            {
                if (Config.Debug) _host.Log.Info($"Ack delivery postponed to the next sync: {ex.Code}");
            }
        }
    }

    // ---------------------------------------------------------------- game events [game thread]

    /// [game thread] Adapters call this on both connect_full and Steam authorization. The whitelist checks
    /// every call (a missed disconnect must never skip it); the join event goes out once per connection.
    public void OnPlayerJoined(OnlinePlayer player)
    {
        Whitelist.OnJoin(player.SteamId);
        if (!_joined.TryAdd(player.SteamId, DateTimeOffset.UtcNow)) return;
        AddEvent("player.join", player.SteamId, player.Name, []);
        // require_online commands are only sent for players in the last reported list: report them now.
        RequestEarlySync();
    }

    /// [game thread]
    public void OnPlayerLeft(ulong steamId, string name, string reason)
    {
        _cooldown.Remove(steamId);
        Menu.Forget(steamId);
        var data = new Dictionary<string, object?> { ["reason"] = reason };
        if (_joined.Remove(steamId, out var since)) data["seconds"] = Math.Max(0, (long)(DateTimeOffset.UtcNow - since).TotalSeconds);
        AddEvent("player.quit", steamId, name, data);
    }

    /// [game thread]
    public void OnChat(ulong steamId, string name, string text, bool team)
        => AddEvent("chat.message", steamId, name, new() { ["text"] = text, ["team"] = team });

    /// [game thread] A new map is a new match (PROTOCOL.md §3: the id is new on every map start).
    public void OnMapStart(string map)
    {
        _match = NewMatch(map, DateTimeOffset.UtcNow);
        AddEvent("map.start", null, null, new() { ["map"] = map, ["match_id"] = _match.Id });
    }

    private void AddEvent(string type, ulong? steamId, string? name, Dictionary<string, object?> data)
    {
        if (Config.Events.Contains(type)) Enqueue(type, steamId, name, data);
    }

    internal void Enqueue(string type, ulong? steamId, string? name, Dictionary<string, object?> data)
    {
        _events.Add(new GameEvent
        {
            Type = type,
            At = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Identity = steamId is { } sid ? Identity.Steam(sid) : null,
            Name = name,
            Data = data,
        });
    }

    // ---------------------------------------------------------------- player commands [game thread]

    /// [game thread] !link CODE
    public void LinkCommand(OnlinePlayer player, string code)
    {
        code = code.Trim();
        if (code.Length == 0) { Chat(player.SteamId, "link_usage"); return; }
        if (!Ready(player.SteamId, out var client)) return;

        var request = new LinkAccountRequest { Identity = Identity.Steam(player.SteamId), Name = player.Name, Code = code };
        Background(player.SteamId, async () =>
        {
            var reply = await client.LinkAccountAsync(request, CancellationToken.None).ConfigureAwait(false);
            // Not linked until the owner confirms on the site; the outcome arrives later as a message.player command.
            if (!reply.Linked)
                return () => Say(player.SteamId, reply.Message is { Length: > 0 } message ? message : Phrases.Get(Config.Language, "link_pending"));
            return () => Chat(player.SteamId, "link_ok_named", reply.Name ?? "");
        });
    }

    /// [game thread] !balance
    public void BalanceCommand(OnlinePlayer player)
    {
        if (!Ready(player.SteamId, out var client)) return;
        Background(player.SteamId, async () =>
        {
            var profile = await client.GetPlayerAsync(Identity.Steam(player.SteamId), CancellationToken.None).ConfigureAwait(false);
            if (!profile.Linked) return () => Chat(player.SteamId, "not_linked");
            var amount = profile.Balance?.ToString("0.##", CultureInfo.InvariantCulture) ?? "0";
            return () => Chat(player.SteamId, "balance", $"{amount} {profile.Currency}".Trim());
        });
    }

    /// [game thread] !login — one-time sign-in URL (§7.2).
    public void LoginCommand(OnlinePlayer player)
    {
        if (!Ready(player.SteamId, out var client)) return;
        Background(player.SteamId, async () =>
        {
            var reply = await client.LoginUrlAsync(Identity.Steam(player.SteamId), CancellationToken.None).ConfigureAwait(false);
            var seconds = reply.ExpiresAt is { } exp ? Math.Max(0, (int)(exp - DateTimeOffset.UtcNow).TotalSeconds) : 600;
            return () =>
            {
                Url(player.SteamId, reply.Url);
                Chat(player.SteamId, "login_hint", seconds);
            };
        });
    }

    /// [game thread] !menu
    public void MenuCommand(ulong steamId) => Menu.Open(steamId);

    /// [game thread] !settings — the site's core.settings page.
    public void SettingsCommand(ulong steamId) => Menu.Open(steamId, MenuDocument.SettingsPageId);

    private bool Ready(ulong steamId, out FluteApiClient client)
    {
        client = _client!;
        if (_client is null)
        {
            Chat(steamId, "not_configured");
            return false;
        }

        // The site limits link attempts to 5/min per player; a local 3-second cooldown keeps spam off it.
        var now = DateTime.UtcNow;
        if (_cooldown.TryGetValue(steamId, out var last) && now - last < TimeSpan.FromSeconds(3))
        {
            Chat(steamId, "cooldown");
            return false;
        }

        _cooldown[steamId] = now;
        return true;
    }

    /// Runs `work` off the game thread, then its continuation back on it; API errors become chat.
    private void Background(ulong steamId, Func<Task<Action>> work)
        => _ = Task.Run(async () =>
        {
            try
            {
                var then = await work().ConfigureAwait(false);
                await _host.RunOnGameThread(() => { then(); return true; }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await ReportAsync(steamId, ex).ConfigureAwait(false);
            }
        });

    // ---------------------------------------------------------------- IPlayerFeedback

    public void Chat(ulong steamId, string phraseKey, params object?[] args)
        => Say(steamId, Phrases.Get(Config.Language, phraseKey, args));

    public void Say(ulong steamId, string text)
        => _host.PrintChat(steamId, ChatText.Render($"{Config.ChatPrefix} {text}"));

    public void Notify(ulong steamId, string title, string text, string? icon) => _executor.ShowNotify(steamId, title, text, icon);

    public void Url(ulong steamId, string url)
    {
        _host.PrintConsole(steamId, url);
        Chat(steamId, "url", url);
    }

    public Task ReportAsync(ulong steamId, Exception ex)
    {
        var key = ex switch
        {
            FluteApiException { Code: "not_linked" } => "not_linked",
            FluteApiException { Code: "link_code_invalid" } => "link_invalid",
            FluteApiException { Code: "already_linked" } => "already_linked",
            FluteApiException { Code: "too_many_requests" } => "cooldown",
            FluteApiException { Code: "feature_disabled" } => "menu_disabled",
            FluteApiException { Transient: true } => "site_unreachable",
            FluteApiException => null,
            _ => "site_unreachable",
        };

        if (key is null || key == "site_unreachable") _host.Log.Warn($"Request for {steamId} failed: {ex.Message}");
        var message = key is null && ex is FluteApiException api ? api.Message : null;
        return _host.RunOnGameThread(() =>
        {
            if (message is not null) Say(steamId, "{red}" + message);
            else Chat(steamId, key!);
            return true;
        });
    }
}
