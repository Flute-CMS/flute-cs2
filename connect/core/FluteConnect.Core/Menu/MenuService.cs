using FluteConnect.Core.Host;
using FluteConnect.Core.Http;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Menu;

/// Drives the site-defined menu (PROTOCOL.md §8): fetch per player, navigate pages, post actions.
/// The renderer only draws one MenuView at a time; navigation, confirmation and the round-trips to
/// the site live here, so every renderer (cs2-menus, the framework's own menu, plain chat) behaves
/// the same.
public sealed class MenuService(IGameHost host, IPlayerFeedback feedback, Func<string> locale)
{
    private readonly Dictionary<ulong, MenuDocument> _cache = [];
    private readonly Dictionary<ulong, List<string>> _path = [];
    private string? _version;

    /// Set by the connector; null while the plugin is not configured.
    public FluteApiClient? Client { get; set; }

    /// Raised after a successful purchase-like action: the delivery commands arrive in the next sync.
    public event Action? ActionSucceeded;

    /// [game thread] menu_version from sync: a new version drops every cached menu.
    public void OnMenuVersion(string? version)
    {
        if (version is null || version == _version) return;
        _version = version;
        _cache.Clear();
    }

    /// [game thread] menu.refresh — for one player or everyone.
    public void Invalidate(ulong? steamId)
    {
        if (steamId is { } sid) _cache.Remove(sid);
        else _cache.Clear();
    }

    /// [game thread]
    public void Forget(ulong steamId)
    {
        _cache.Remove(steamId);
        _path.Remove(steamId);
    }

    /// [game thread] !menu (pageId null → root) and !settings (core.settings).
    public void Open(ulong steamId, string? pageId = null)
    {
        if (!Enabled)
        {
            feedback.Chat(steamId, "menu_disabled");
            return;
        }

        _path[steamId] = pageId is null ? [] : [pageId];
        if (_cache.TryGetValue(steamId, out var doc))
        {
            ShowCurrent(steamId, doc);
            return;
        }

        Fetch(steamId);
    }

    private void Fetch(ulong steamId)
    {
        if (Client is not { } client)
        {
            feedback.Chat(steamId, "not_configured");
            return;
        }

        var lang = locale();
        var name = host.GetPlayers().FirstOrDefault(p => p.SteamId == steamId)?.Name;
        _ = Task.Run(async () =>
        {
            try
            {
                var doc = await client.GetMenuAsync(Identity.Steam(steamId), lang, name, CancellationToken.None).ConfigureAwait(false);
                await host.RunOnGameThread(() =>
                {
                    _cache[steamId] = doc;
                    ShowCurrent(steamId, doc);
                    return true;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await feedback.ReportAsync(steamId, ex).ConfigureAwait(false);
            }
        });
    }

    /// From every sync (menu_enabled): when off, !menu/!settings answer "disabled" without a request.
    public bool Enabled { get; set; } = true;

    private void ShowCurrent(ulong steamId, MenuDocument doc)
    {
        if (!doc.Enabled)
        {
            feedback.Chat(steamId, "menu_disabled");
            return;
        }

        if (doc.Root is null)
        {
            feedback.Chat(steamId, "menu_empty");
            return;
        }

        var path = _path.GetValueOrDefault(steamId) ?? [];
        // Walk the stack back to the deepest page that still exists (the menu may have changed).
        while (path.Count > 0 && doc.Find(path[^1]) is not { Type: MenuItemType.Page }) path.RemoveAt(path.Count - 1);
        var page = path.Count > 0 ? doc.Find(path[^1])! : doc.Root;
        _path[steamId] = path;

        host.MenuRenderer.Show(steamId, BuildView(page, path.Count > 0, host.MenuRenderer.Features),
            key => Select(steamId, key),
            () => Back(steamId));
    }

    /// §8.2: rich renderers get label + price_label, text renderers the site's label_short. A disabled
    /// item shows its reason — as a comment where the renderer has one, appended otherwise.
    internal static MenuView BuildView(MenuItem page, bool canGoBack, MenuFeatures features)
    {
        var lines = new List<string>();
        var options = new List<MenuOption>();
        foreach (var item in page.Children ?? [])
        {
            if (item.Type == MenuItemType.Info)
            {
                lines.Add(item.Label);
                continue;
            }

            var label = !features.Rich ? item.ShortLabel
                : item.PriceLabel is { Length: > 0 } price ? $"{item.Label} — {price}" : item.Label;
            // The site appends " [price]" to label_short (PROTOCOL.md §8.2).
            if (features.SideColumn && item.PriceLabel is { Length: > 0 } suffix && label.EndsWith($" [{suffix}]", StringComparison.Ordinal))
                label = label[..^(suffix.Length + 3)];
            var comment = item.Type == MenuItemType.Page ? item.Description : null;
            if (item.Disabled && item.DisabledReason is { Length: > 0 } why)
            {
                if (features.Descriptions) comment = why;
                else if (!features.SideColumn) label += $" ({why})";
            }

            options.Add(new MenuOption(item.Id, label, comment, item.Image, !item.Disabled,
                item.Type == MenuItemType.Toggle ? item.Value : null,
                IsPage: item.Type == MenuItemType.Page, Price: item.PriceLabel, Reason: item.Disabled ? item.DisabledReason : null));
        }

        return new MenuView(features.Rich ? page.Label : page.ShortLabel, page.Description, page.Image, lines, options, canGoBack);
    }

    private void Back(ulong steamId)
    {
        if (!_path.TryGetValue(steamId, out var path) || path.Count == 0 || !_cache.TryGetValue(steamId, out var doc))
        {
            host.MenuRenderer.Close(steamId);
            return;
        }

        path.RemoveAt(path.Count - 1);
        ShowCurrent(steamId, doc);
    }

    private void Select(ulong steamId, string key)
    {
        if (!_cache.TryGetValue(steamId, out var doc) || doc.Find(key) is not { } item) return;

        switch (item.Type)
        {
            case MenuItemType.Page:
                _path.TryAdd(steamId, []);
                _path[steamId].Add(item.Id);
                ShowCurrent(steamId, doc);
                break;
            case MenuItemType.Button when !item.Disabled:
                PostAction(steamId, item.Id, []);
                break;
            case MenuItemType.Toggle when !item.Disabled:
                PostAction(steamId, item.Id, new() { ["value"] = !item.Value });
                break;
        }
    }

    private void PostAction(ulong steamId, string itemId, Dictionary<string, object?> payload)
    {
        if (Client is not { } client) return;
        // A fresh request_id per click (§8.3): a network retry of the same click can never charge twice.
        var request = new MenuActionRequest
        {
            Identity = Identity.Steam(steamId),
            ItemId = itemId,
            Payload = new(payload) { ["request_id"] = Guid.NewGuid().ToString("N") },
        };

        _ = Task.Run(async () =>
        {
            try
            {
                var reply = await client.MenuActionAsync(request, CancellationToken.None).ConfigureAwait(false);
                await host.RunOnGameThread(() =>
                {
                    HandleReply(steamId, itemId, payload, reply);
                    return true;
                }).ConfigureAwait(false);
            }
            catch (FluteApiException ex) when (ex.Code == "unknown_menu_item")
            {
                // The menu changed under the player: refetch and show it again.
                await host.RunOnGameThread(() =>
                {
                    _cache.Remove(steamId);
                    Fetch(steamId);
                    return true;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await feedback.ReportAsync(steamId, ex).ConfigureAwait(false);
            }
        });
    }

    private void HandleReply(ulong steamId, string itemId, Dictionary<string, object?> payload, MenuActionResponse reply)
    {
        if (reply.Result == "confirm")
        {
            var yes = Phrase("confirm_yes");
            var no = Phrase("confirm_no");
            var view = new MenuView(reply.Confirm?.Text ?? reply.Message ?? "?", null, null, [],
                [new MenuOption("yes", yes, null, null, true, null), new MenuOption("no", no, null, null, true, null)], CanGoBack: true);
            host.MenuRenderer.Show(steamId, view,
                key =>
                {
                    if (key == "yes") PostAction(steamId, itemId, new(payload) { ["confirmed"] = true });
                    else ReShow(steamId);
                },
                () => ReShow(steamId));
            return;
        }

        if (reply.Message is { Length: > 0 } message)
            feedback.Say(steamId, reply.Result == "error" ? "{red}" + message : message);
        if (reply.Notify is { } n) feedback.Notify(steamId, n.Title, n.Text, n.Icon);
        if (reply.OpenUrl is { Url.Length: > 0 } url) feedback.Url(steamId, url.Url);

        if (reply.Result == "ok") ActionSucceeded?.Invoke();

        if (reply.Refresh)
        {
            _cache.Remove(steamId);
            Fetch(steamId);
        }
    }

    private void ReShow(ulong steamId)
    {
        if (_cache.TryGetValue(steamId, out var doc)) ShowCurrent(steamId, doc);
    }

    private string Phrase(string key) => Text.Phrases.Get(locale(), key);
}

/// How the menu (and the player commands) talk back to a player. Implemented by the connector.
public interface IPlayerFeedback
{
    /// [game thread] Localised phrase by key.
    void Chat(ulong steamId, string phraseKey, params object?[] args);

    /// [game thread] Text from the site, as is (colour tokens allowed).
    void Say(ulong steamId, string text);

    /// [game thread]
    void Notify(ulong steamId, string title, string text, string? icon);

    /// [game thread] A URL: chat can't make links clickable, so it also goes to the player's console.
    void Url(ulong steamId, string url);

    /// Any thread. Turns an API failure into a message for the player.
    Task ReportAsync(ulong steamId, Exception ex);
}
