using System.Globalization;
using FluteConnect.Api;

namespace FluteReports;

public sealed class ReportsConfig
{
    /// "ru" or "en": menu and chat texts.
    public string Language { get; set; } = "en";
    /// Chat command without the prefix: !report.
    public string Command { get; set; } = "report";
    /// Reasons offered in the menu: code → label. The code is what the site receives; its four categories
    /// are cheat, abuse, grief and other, any other code is filed under "other" with the code as the text.
    public Dictionary<string, ReasonLabel> Reasons { get; set; } = new()
    {
        ["cheat"] = new() { En = "Cheats", Ru = "Читы" },
        ["abuse"] = new() { En = "Insults, toxic chat or voice", Ru = "Оскорбления, токсичность" },
        ["grief"] = new() { En = "Griefing, team damage", Ru = "Грифинг, урон по своим" },
        ["other"] = new() { En = "Other", Ru = "Другое" },
    };

    /// One report about the same player per this many seconds…
    public int SameTargetSeconds { get; set; } = 300;
    /// …and at most this many reports…
    public int MaxReports { get; set; } = 3;
    /// …per this many seconds, from one player.
    public int WindowSeconds { get; set; } = 600;
    /// Last chat lines of the reported player sent with the report (0 = none, at most 20).
    public int ChatLines { get; set; } = 20;
}

public sealed class ReasonLabel
{
    public string En { get; set; } = "";
    public string Ru { get; set; } = "";
}

/// A player's report on another player (`chat.report`, layer 02 §4.7): !report → who → why. The last chat
/// lines of every player are kept in memory only, and leave the server only as the context of a report
/// about that player. How often a player may report is limited here, before anything reaches the site.
public sealed class ReportsExtension
{
    public const string Name = "FluteCS2Reports";
    private const int MaxLine = 200;
    private const int MaxTracked = 256;

    private static readonly Dictionary<string, (string En, string Ru)> Phrases = new()
    {
        ["who"] = ("Report a player", "Пожаловаться на игрока"),
        ["why"] = ("Reason: {0}", "Причина: {0}"),
        ["nobody"] = ("There is nobody to report.", "Жаловаться не на кого."),
        ["sent"] = ("Report on {green}{0}{default} sent to the moderators.", "Жалоба на {green}{0}{default} отправлена модераторам."),
        ["same"] = ("You have already reported this player. Try again in {0} s.", "Вы уже жаловались на этого игрока. Повторить можно через {0} с."),
        ["many"] = ("Too many reports. Try again in {0} s.", "Слишком много жалоб. Повторить можно через {0} с."),
        ["gone"] = ("The player has left the server.", "Игрок уже вышел с сервера."),
    };

    private readonly IFluteConnect _api;
    private readonly ReportsConfig _config;
    private readonly Func<int?> _tick;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<ulong, Queue<(DateTimeOffset At, string Text, bool Team)>> _chat = [];
    private readonly Dictionary<ulong, List<(ulong Target, DateTimeOffset At)>> _sent = [];

    /// `tick` is the server tick for the demo position, null when the framework does not give one.
    public ReportsExtension(IFluteConnect api, ReportsConfig config, Func<int?> tick, Func<DateTimeOffset>? now = null)
        => (_api, _config, _tick, _now) = (api, config, tick, now ?? (() => DateTimeOffset.UtcNow));

    /// [game thread] Every chat line of every human player.
    public void OnChat(ulong steamId, string text, bool team)
    {
        var keep = Math.Clamp(_config.ChatLines, 0, 20);
        text = text.Trim();
        if (keep == 0 || text.Length == 0) return;

        if (!_chat.TryGetValue(steamId, out var lines))
        {
            // ponytail: drops everything at the cap instead of evicting the oldest player - 256 chatting
            // players between two map starts do not happen on a 64-slot server.
            if (_chat.Count >= MaxTracked) _chat.Clear();
            _chat[steamId] = lines = new();
        }

        // Not in the middle of a surrogate pair: half an emoji is not valid text.
        if (text.Length > MaxLine) text = text[..(char.IsHighSurrogate(text[MaxLine - 1]) ? MaxLine - 1 : MaxLine)];
        lines.Enqueue((_now(), text, team));
        while (lines.Count > keep) lines.Dequeue();
    }

    /// [game thread] A new map: yesterday's chat is nobody's context.
    public void OnMapStart() => _chat.Clear();

    /// [game thread] !report - the list of players, then the list of reasons.
    public void Command(ulong reporter)
    {
        var targets = _api.Players.Where(p => p.SteamId != reporter).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => KeyValuePair.Create(p.SteamId.ToString(CultureInfo.InvariantCulture), p.Name)).ToList();
        if (targets.Count == 0)
        {
            Say(reporter, "nobody");
            return;
        }

        _api.ShowMenu(reporter, Phrase("who"), targets, key =>
        {
            if (!ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var target)) return;
            var name = targets.First(t => t.Key == key).Value;
            var ru = _config.Language.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            var reasons = _config.Reasons.Select(r => KeyValuePair.Create(r.Key, ru && r.Value.Ru.Length > 0 ? r.Value.Ru : r.Value.En.Length > 0 ? r.Value.En : r.Key)).ToList();
            _api.ShowMenu(reporter, Phrase("why", name), reasons, reason => Submit(reporter, target, reason));
        });
    }

    /// [game thread] true = the report went to the site.
    public bool Submit(ulong reporter, ulong target, string reason, string? message = null)
    {
        if (reporter == target || !_config.Reasons.ContainsKey(reason)) return false;
        var players = _api.Players;
        if (players.FirstOrDefault(p => p.SteamId == target) is not { } suspect)
        {
            Say(reporter, "gone");
            return false;
        }

        var now = _now();
        if (!_sent.TryGetValue(reporter, out var sent)) _sent[reporter] = sent = [];
        sent.RemoveAll(s => (now - s.At).TotalSeconds >= Math.Max(_config.SameTargetSeconds, _config.WindowSeconds));

        if (sent.Where(s => s.Target == target).Select(s => (DateTimeOffset?)s.At).Max() is { } last
            && (now - last).TotalSeconds < _config.SameTargetSeconds)
        {
            Say(reporter, "same", Left(last, _config.SameTargetSeconds, now));
            return false;
        }

        var recent = sent.Where(s => (now - s.At).TotalSeconds < _config.WindowSeconds).ToList();
        if (recent.Count >= Math.Max(1, _config.MaxReports))
        {
            Say(reporter, "many", Left(recent.Min(s => s.At), _config.WindowSeconds, now));
            return false;
        }

        sent.Add((target, now));

        var match = _api.Match;
        var data = new Dictionary<string, object?>
        {
            ["target"] = new Dictionary<string, object?> { ["type"] = "steam", ["value"] = target.ToString(CultureInfo.InvariantCulture) },
            ["target_name"] = suspect.Name,
            ["reason"] = reason,
            ["target_stats"] = new Dictionary<string, object?> { ["kills"] = suspect.Kills, ["deaths"] = suspect.Deaths, ["headshots"] = suspect.Headshots },
            ["recent_chat"] = (_chat.TryGetValue(target, out var lines) ? lines.ToArray() : [])
                .Select(l => new Dictionary<string, object?> { ["at"] = l.At.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), ["text"] = l.Text, ["team"] = l.Team })
                .ToList(),
        };
        if (!string.IsNullOrWhiteSpace(message)) data["message"] = message.Length > 500 ? message[..500] : message;
        if (match is not null) (data["map"], data["match_id"], data["round"]) = (match.Map, match.Id, match.Round);
        if (_tick() is { } tick) data["tick"] = tick;

        _api.SendEvent("chat.report", reporter, players.FirstOrDefault(p => p.SteamId == reporter)?.Name, data);
        Say(reporter, "sent", suspect.Name);
        return true;
    }

    private static long Left(DateTimeOffset since, int seconds, DateTimeOffset now) => Math.Max(1, (long)Math.Ceiling(seconds - (now - since).TotalSeconds));

    private void Say(ulong steamId, string key, object? arg = null) => _api.Reply(steamId, Phrase(key, arg));

    private string Phrase(string key, object? arg = null)
    {
        var (en, ru) = Phrases[key];
        return (_config.Language.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? ru : en)
            .Replace("{0}", Convert.ToString(arg, CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
