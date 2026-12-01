using System.Collections.Concurrent;
using System.Text.Json;
using FluteConnect.Api;
using FluteConnect.Core.Commands;
using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Extensions;

/// IFluteConnect over the connector: what extension plugins registered, and the bridge's side of each call.
public sealed class ExtensionHub : IFluteConnect
{
    private static readonly TimeSpan CardTtl = TimeSpan.FromMinutes(1);

    private readonly IGameHost _host;
    private readonly FluteConnector _flute;
    private readonly Dictionary<string, (string Owner, Func<ActionCall, ActionResult> Handler)> _actions = new(StringComparer.Ordinal);
    private readonly List<(string Owner, string Key, Action<JsonElement> Handler)> _syncData = [];
    private readonly Dictionary<string, string> _lastData = new(StringComparer.Ordinal);
    private readonly List<(string Owner, string Ns, Func<ulong, IReadOnlyDictionary<string, object?>?> Provider)> _extras = [];
    private readonly List<(string Owner, Func<IEnumerable<string>> Server, Func<ulong, IEnumerable<string>> Player)> _groups = [];
    private readonly ConcurrentDictionary<string, object> _metrics = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<ulong, (DateTime At, Task<JsonElement> Card)> _cards = new();

    internal ExtensionHub(IGameHost host, FluteConnector flute) => (_host, _flute) = (host, flute);

    public int Version => FluteApi.Version;

    public bool RegisterAction(string owner, string name, Func<ActionCall, ActionResult> handler)
    {
        if (CommandExecutor.BuiltIn.Contains(name) || name == "raw") return false;
        if (_actions.TryGetValue(name, out var taken) && taken.Owner != owner) return false;
        _actions[name] = (owner, handler);
        _flute.RequestEarlySync();
        return true;
    }

    public void SendEvent(string type, ulong? steamId, string? name, IReadOnlyDictionary<string, object?> data)
        => _flute.Enqueue(type, steamId, name, new Dictionary<string, object?>(data));

    public void OnSyncData(string owner, string key, Action<JsonElement> handler)
    {
        _syncData.Add((owner, key, handler));
        _lastData.Remove(key);
    }

    public void SetMetric(string key, object? value)
    {
        if (value is null) _metrics.TryRemove(key, out _);
        else _metrics[key] = value;
    }

    public void SetPlayerExtra(string owner, string ns, Func<ulong, IReadOnlyDictionary<string, object?>?> provider)
        => _extras.Add((owner, ns, provider));

    public Task<JsonElement> GetPlayerAsync(ulong steamId)
    {
        var now = DateTime.UtcNow;
        if (_cards.TryGetValue(steamId, out var hit) && now - hit.At < CardTtl && !hit.Card.IsFaulted) return hit.Card;
        var card = _flute.PlayerCardAsync(steamId);
        _cards[steamId] = (now, card);
        return card;
    }

    public void SetGroups(string owner, Func<IEnumerable<string>> server, Func<ulong, IEnumerable<string>> player)
    {
        _groups.RemoveAll(g => g.Owner == owner);
        _groups.Add((owner, server, player));
    }

    public MatchInfo? Match => _flute.CurrentMatch();

    public IReadOnlyList<PlayerInfo> Players => _host.GetPlayers().Select(Info).ToList();

    public void ShowMenu(ulong steamId, string title, IReadOnlyList<KeyValuePair<string, string>> options, Action<string> onSelect)
        => _host.MenuRenderer.Show(steamId,
            new MenuView(title, null, null, [], options.Select(o => new MenuOption(o.Key, o.Value, null, null, true, null)).ToList(), false),
            key => { _host.MenuRenderer.Close(steamId); onSelect(key); },
            () => _host.MenuRenderer.Close(steamId));

    public void Reply(ulong steamId, string text) => _flute.Say(steamId, text);

    public void Unregister(string owner)
    {
        foreach (var name in _actions.Where(a => a.Value.Owner == owner).Select(a => a.Key).ToList()) _actions.Remove(name);
        _syncData.RemoveAll(s => s.Owner == owner);
        _extras.RemoveAll(e => e.Owner == owner);
        _groups.RemoveAll(g => g.Owner == owner);
    }

    // ---------------------------------------------------------------- the bridge's side

    internal static PlayerInfo Info(OnlinePlayer p)
        => new(p.SteamId, p.Slot, p.UserId, p.Name, p.TeamKey, p.Kills, p.Deaths, p.Assists, p.Headshots, p.Score);

    internal IEnumerable<string> ActionNames => _actions.Keys;

    internal IEnumerable<string> Owners
        => _actions.Values.Select(a => a.Owner).Concat(_groups.Select(g => g.Owner)).Concat(_syncData.Select(s => s.Owner))
            .Concat(_extras.Select(e => e.Owner)).Distinct();

    /// null = no extension took the name.
    internal Outcome? Run(LinkCommand command, ulong? steamId, OnlinePlayer? online)
    {
        if (command.Action is null || !_actions.TryGetValue(command.Action, out var action)) return null;
        var result = action.Handler(new ActionCall(command.Action, command.Args, steamId,
            online?.Name ?? command.Player?.Name, online is null ? null : Info(online)));
        return new Outcome(result.Status, result.Reason, result.RetryIn);
    }

    internal IReadOnlyDictionary<string, object> Metrics => _metrics;

    /// null = nobody on this server knows its groups (the field is omitted, §3).
    internal List<string>? ServerGroups()
        => _groups.Count == 0 ? null : _groups.SelectMany(g => Guarded(() => g.Server().ToList(), [])).Distinct().Take(200).ToList();

    internal IEnumerable<string> PlayerGroups(ulong steamId)
        => _groups.SelectMany(g => Guarded(() => g.Player(steamId).ToList(), []));

    internal Dictionary<string, object?> Extra(ulong steamId)
    {
        var extra = new Dictionary<string, object?>();
        foreach (var (_, ns, provider) in _extras)
            if (Guarded(() => provider(steamId), null) is { } data) extra[ns] = data;
        return extra;
    }

    /// [game thread] `data` of a sync answer: each handler sees its key when the JSON under it changed.
    internal void Dispatch(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } root) return;
        foreach (var (_, key, handler) in _syncData.ToList())
        {
            if (!root.TryGetProperty(key, out var value)) continue;
            var raw = value.GetRawText();
            if (_lastData.TryGetValue(key, out var last) && last == raw) continue;
            Guarded(() => { handler(value.Clone()); return true; }, false);
        }

        foreach (var key in _syncData.Select(s => s.Key).Distinct())
            if (root.TryGetProperty(key, out var value)) _lastData[key] = value.GetRawText();
    }

    /// An extension's bug must not take the sync loop down with it.
    private T Guarded<T>(Func<T> call, T fallback)
    {
        try { return call(); }
        catch (Exception ex)
        {
            _host.Log.Error("An extension callback threw", ex);
            return fallback;
        }
    }
}
