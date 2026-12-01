using System.Collections.Concurrent;
using System.Text.Json;
using FluteConnect.Core.Host;
using FluteConnect.Core.Http;
using FluteConnect.Core.Text;

namespace FluteConnect.Core.Access;

/// The `whitelist` extension of the protocol: the site decides, the server only asks and obeys.
///
/// State comes in sync as data.whitelist {revision, mode, on_site_down}; the decision about a player is the
/// `whitelist {allowed, message?}` key of their card, asked when they join. Answers are kept 30 s and only for
/// the revision they were given under. While the site cannot be reached, on_site_down says what to do:
/// `cached` lets in whoever the site last let in and nobody unknown, `deny` lets nobody in.
/// The site's `whitelist.enforce` drops every answer and checks everyone online again.
public sealed class WhitelistGate
{
    public const string EnforceAction = "whitelist.enforce";
    private static readonly TimeSpan AnswerTtl = TimeSpan.FromSeconds(30);
    private const int EnforcePaceMs = 250;

    private readonly IGameHost _host;
    private readonly Func<ulong, Task<JsonElement>> _fetch;
    private readonly Func<string> _language;
    private readonly string? _file;
    private readonly ConcurrentDictionary<ulong, Answer> _answers = new();
    private readonly ConcurrentDictionary<ulong, bool> _known = new();
    private readonly object _saveLock = new();
    private Stored _state = new();

    private sealed record Answer(bool Allowed, string? Message, long Revision, DateTime At);

    /// What survives a restart: the last state and who the site last let in, for a site that is down.
    private sealed class Stored
    {
        public long Revision { get; set; }
        public string Mode { get; set; } = "off";
        public string OnSiteDown { get; set; } = "cached";
        public List<ulong> Allowed { get; set; } = [];
    }

    public WhitelistGate(IGameHost host, Func<ulong, Task<JsonElement>> fetch, Func<string> language, string? stateFile)
    {
        _host = host;
        _fetch = fetch;
        _language = language;
        _file = stateFile;
        Load();
    }

    public bool Active => _state.Mode is not "off";
    public long Revision => _state.Revision;

    /// [game thread] data.whitelist of a sync. A new revision makes every kept answer stale.
    public void OnState(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return;
        var revision = data.TryGetProperty("revision", out var r) && r.TryGetInt64(out var n) ? n : 0;
        var mode = data.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "off";
        var down = data.TryGetProperty("on_site_down", out var d) && d.GetString() == "deny" ? "deny" : "cached";
        if (revision != _state.Revision) _answers.Clear();
        if (revision == _state.Revision && mode == _state.Mode && down == _state.OnSiteDown) return;
        _state.Revision = revision;
        _state.Mode = mode;
        _state.OnSiteDown = down;
        Save();
    }

    /// [game thread] A player has an authorized SteamID: let them stay or show them out.
    public void OnJoin(ulong steamId)
    {
        if (!Active) return;
        if (_answers.TryGetValue(steamId, out var kept) && kept.Revision == _state.Revision && DateTime.UtcNow - kept.At < AnswerTtl)
        {
            Apply(steamId, kept.Allowed, kept.Message);
            return;
        }

        _ = Task.Run(async () =>
        {
            var (allowed, message) = await DecideAsync(steamId).ConfigureAwait(false);
            await _host.RunOnGameThread(() => { Apply(steamId, allowed, message); return true; }).ConfigureAwait(false);
        });
    }

    /// [game thread] The site's `whitelist.enforce`: everyone online is asked again, a few a second, so a full
    /// server does not hit the site with one burst.
    public void Enforce()
    {
        _answers.Clear();
        if (!Active) return;
        var players = _host.GetPlayers().Select(p => p.SteamId).ToList();
        for (var i = 0; i < players.Count; i++)
        {
            var steamId = players[i];
            var delay = TimeSpan.FromMilliseconds(i * EnforcePaceMs);
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay).ConfigureAwait(false);
                var (allowed, message) = await DecideAsync(steamId, joining: false).ConfigureAwait(false);
                await _host.RunOnGameThread(() => { Apply(steamId, allowed, message); return true; }).ConfigureAwait(false);
            });
        }
    }

    /// The site's answer about one player, or what on_site_down says when there is none. A player already
    /// playing (`joining` false) is never shown out for want of an answer: only a real refusal does that.
    public async Task<(bool Allowed, string? Message)> DecideAsync(ulong steamId, bool joining = true)
    {
        var revision = _state.Revision;
        try
        {
            var card = await _fetch(steamId).ConfigureAwait(false);
            if (!card.TryGetProperty("whitelist", out var verdict) || verdict.ValueKind != JsonValueKind.Object)
                return Remember(steamId, revision, true, null);
            var allowed = verdict.TryGetProperty("allowed", out var a) && a.ValueKind == JsonValueKind.True;
            var message = verdict.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString() : null;
            return Remember(steamId, revision, allowed, message);
        }
        catch (FluteApiException ex) when (ex.Code == "not_configured")
        {
            // Not connected to any site: there is nobody to ask and nothing to enforce.
            return (true, null);
        }
        catch (Exception ex) when (!joining)
        {
            _host.Log.Warn($"Whitelist: no answer about {steamId} ({ex.Message}), left as is until the next check");
            return (true, null);
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Whitelist: no answer about {steamId} ({ex.Message}), acting by on_site_down={_state.OnSiteDown}");
            var allowed = _state.OnSiteDown == "cached" && _known.TryGetValue(steamId, out var last) && last;
            return (allowed, allowed ? null : Phrases.Get(_language(), "whitelist_site_down"));
        }
    }

    private (bool, string?) Remember(ulong steamId, long revision, bool allowed, string? message)
    {
        _answers[steamId] = new Answer(allowed, message, revision, DateTime.UtcNow);
        if (!_known.TryGetValue(steamId, out var before) || before != allowed)
        {
            _known[steamId] = allowed;
            Save();
        }
        return (allowed, message);
    }

    /// [game thread]
    private void Apply(ulong steamId, bool allowed, string? message)
    {
        if (allowed || !Active || _host.GetPlayers().All(p => p.SteamId != steamId)) return;
        _host.Kick(steamId, string.IsNullOrWhiteSpace(message) ? Phrases.Get(_language(), "whitelist_denied") : message);
    }

    private void Load()
    {
        if (_file is null || !File.Exists(_file)) return;
        try
        {
            _state = JsonSerializer.Deserialize<Stored>(File.ReadAllText(_file)) ?? new Stored();
            foreach (var id in _state.Allowed) _known[id] = true;
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Whitelist: {_file} is unreadable, starting empty ({ex.Message})");
        }
    }

    private void Save()
    {
        if (_file is null) return;
        lock (_saveLock)
        try
        {
            _state.Allowed = _known.Where(k => k.Value).Select(k => k.Key).ToList();
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Whitelist: could not write {_file} ({ex.Message})");
        }
    }
}
