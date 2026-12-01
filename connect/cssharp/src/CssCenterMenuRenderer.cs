using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using FluteConnect.Core.Host;
using FluteConnect.Core.Menu;

namespace FluteConnect.CSSharp;

/// The centre-screen menu (menu_renderer = "auto"): our own HTML list, re-sent every tick while open, driven
/// by the player's buttons — W/S move, E picks, A goes back, R closes. Movement is not frozen, so W/S also
/// walk. No images, descriptions or toasts.
internal sealed class CssCenterMenuRenderer : IMenuRenderer
{
    private readonly Dictionary<ulong, Open> _open = [];
    private readonly Func<string> _language;

    public CssCenterMenuRenderer(BasePlugin plugin, Func<string> language)
    {
        _language = language;
        plugin.RegisterListener<Listeners.OnTick>(Tick);
    }

    public MenuFeatures Features { get; } = new("css-centerhtml", MaxItemsPerPage: 12, SideColumn: true);

    public void Show(ulong steamId, MenuView view, Action<string> onSelect, Action onBack)
    {
        if (CssHost.Find(steamId) is not { } player) return;
        // Buttons already down when the menu opens count as held: only a fresh press acts.
        var held = _open.TryGetValue(steamId, out var open) ? open.Held : player.Buttons;
        _open[steamId] = new Open(new CenterMenu(view, onSelect, onBack, _language()), player.Slot, held);
    }

    public void Close(ulong steamId) => _open.Remove(steamId);

    public bool Notify(ulong steamId, string title, string text, string type, float seconds) => false;

    private void Tick()
    {
        if (_open.Count == 0) return;
        foreach (var (steamId, open) in _open.ToList())
        {
            var player = Utilities.GetPlayerFromSlot(open.Slot);
            if (player is not { IsValid: true } || player.AuthorizedSteamID?.SteamId64 != steamId)
            {
                _open.Remove(steamId);
                continue;
            }

            var buttons = player.Buttons;
            _open[steamId] = open with { Held = buttons };
            if (KeyOf(buttons & ~open.Held) is { } key && !open.Menu.Press(key))
            {
                _open.Remove(steamId);
                continue;
            }

            // Press may have shown another page or closed the menu.
            if (_open.TryGetValue(steamId, out var current)) player.PrintToCenterHtml(current.Menu.Html());
        }
    }

    private static MenuKey? KeyOf(PlayerButtons pressed)
    {
        if (pressed.HasFlag(PlayerButtons.Forward)) return MenuKey.Up;
        if (pressed.HasFlag(PlayerButtons.Back)) return MenuKey.Down;
        if (pressed.HasFlag(PlayerButtons.Use)) return MenuKey.Pick;
        if (pressed.HasFlag(PlayerButtons.Moveleft)) return MenuKey.Back;
        if (pressed.HasFlag(PlayerButtons.Reload)) return MenuKey.Close;
        return null;
    }

    private sealed record Open(CenterMenu Menu, int Slot, PlayerButtons Held);
}
