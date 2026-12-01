using System.Text.Json;
using FluteConnect.Api;

namespace FluteExtensions.Tests;

/// The bridge as an extension sees it: records registrations and events, lets a test play the site.
internal sealed class FakeApi : IFluteConnect
{
    public Dictionary<string, Func<ActionCall, ActionResult>> Actions { get; } = [];
    public List<(string Type, ulong? SteamId, string? Name, JsonElement Data)> Events { get; } = [];
    public List<(ulong SteamId, string Text)> Replies { get; } = [];
    public List<PlayerInfo> Online { get; } = [];
    public Func<IEnumerable<string>>? ServerGroups { get; private set; }
    public Func<ulong, IEnumerable<string>>? PlayerGroups { get; private set; }
    public (ulong SteamId, string Title, IReadOnlyList<KeyValuePair<string, string>> Options, Action<string> Select)? Menu { get; private set; }
    public HashSet<string> Taken { get; } = [];

    public int Version => FluteApi.Version;
    public MatchInfo? Match { get; set; } = new("c1f0c1f0c1f0c1f0", "de_mirage", 14, [new("ct", "Counter-Terrorists", 8), new("t", "Terrorists", 5)]);
    public IReadOnlyList<PlayerInfo> Players => Online;

    public bool RegisterAction(string owner, string name, Func<ActionCall, ActionResult> handler)
    {
        if (Taken.Contains(name)) return false;
        Actions[name] = handler;
        return true;
    }

    /// Through JSON on purpose: what a test reads is what the site would get.
    public void SendEvent(string type, ulong? steamId, string? name, IReadOnlyDictionary<string, object?> data)
        => Events.Add((type, steamId, name, JsonSerializer.SerializeToElement(data)));

    public void OnSyncData(string owner, string key, Action<JsonElement> handler) { }
    public void SetMetric(string key, object? value) { }
    public void SetPlayerExtra(string owner, string ns, Func<ulong, IReadOnlyDictionary<string, object?>?> provider) { }
    public Task<JsonElement> GetPlayerAsync(ulong steamId) => Task.FromResult(JsonSerializer.SerializeToElement(new { linked = false }));
    public void SetGroups(string owner, Func<IEnumerable<string>> server, Func<ulong, IEnumerable<string>> player) => (ServerGroups, PlayerGroups) = (server, player);
    public void ShowMenu(ulong steamId, string title, IReadOnlyList<KeyValuePair<string, string>> options, Action<string> onSelect) => Menu = (steamId, title, options, onSelect);
    public void Reply(ulong steamId, string text) => Replies.Add((steamId, text));
    public void Unregister(string owner) => Actions.Clear();

    /// An action as the bridge hands it over.
    public ActionResult Run(string action, ulong? steamId, object? args = null, PlayerInfo? online = null, string? name = "Neo")
        => Actions[action](new ActionCall(action,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args ?? new { }))!, steamId, name, online));

    public static PlayerInfo Player(ulong steamId, string name = "Neo", string team = "ct", int kills = 0, int deaths = 0, int headshots = 0)
        => new(steamId, 2, 15, name, team, kills, deaths, 0, headshots, 0);
}
