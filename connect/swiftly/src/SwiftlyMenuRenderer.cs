using FluteConnect.Core.Host;
using FluteConnect.Core.Menu;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;

namespace FluteConnect.Swiftly;

/// The centre-screen menu: our own HTML list, re-sent every tick while open, driven by the player's buttons
/// — W/S move, E picks, A goes back, R closes. Movement is not frozen, so W/S also walk. No images,
/// descriptions or toasts.
internal sealed class SwiftlyMenuRenderer : IMenuRenderer, IDisposable
{
    // Long enough to bridge a skipped tick, short enough that a closed menu disappears at once.
    private const int ShowMs = 150;

    private readonly ISwiftlyCore _core;
    private readonly SwiftlyHost _host;
    private readonly Func<string> _language;
    private readonly Dictionary<ulong, Open> _open = [];

    public SwiftlyMenuRenderer(ISwiftlyCore core, SwiftlyHost host, Func<string> language)
    {
        _core = core;
        _host = host;
        _language = language;
        core.Event.OnTick += Tick;
    }

    public MenuFeatures Features { get; } = new("swiftly", MaxItemsPerPage: 12, SideColumn: true);

    public void Show(ulong steamId, MenuView view, Action<string> onSelect, Action onBack)
    {
        if (_host.Find(steamId) is not { } player) return;
        // Buttons already down when the menu opens count as held: only a fresh press acts.
        var held = _open.TryGetValue(steamId, out var open) ? open.Held : player.PressedButtons;
        _open[steamId] = new Open(new CenterMenu(view, onSelect, onBack, _language()), held);
    }

    public void Close(ulong steamId) => _open.Remove(steamId);

    public bool Notify(ulong steamId, string title, string text, string type, float seconds) => false;

    public void Dispose() => _core.Event.OnTick -= Tick;

    private void Tick()
    {
        if (_open.Count == 0) return;
        foreach (var (steamId, open) in _open.ToList())
        {
            if (_host.Find(steamId) is not { IsValid: true } player)
            {
                _open.Remove(steamId);
                continue;
            }

            var buttons = player.PressedButtons;
            _open[steamId] = open with { Held = buttons };
            if (KeyOf(buttons & ~open.Held) is { } key && !open.Menu.Press(key))
            {
                _open.Remove(steamId);
                continue;
            }

            // Press may have shown another page or closed the menu.
            if (_open.TryGetValue(steamId, out var current)) player.SendCenterHTML(current.Menu.Html(), ShowMs);
        }
    }

    private static MenuKey? KeyOf(GameButtonFlags pressed)
    {
        if (pressed.HasFlag(GameButtonFlags.W)) return MenuKey.Up;
        if (pressed.HasFlag(GameButtonFlags.S)) return MenuKey.Down;
        if (pressed.HasFlag(GameButtonFlags.E)) return MenuKey.Pick;
        if (pressed.HasFlag(GameButtonFlags.A)) return MenuKey.Back;
        if (pressed.HasFlag(GameButtonFlags.R)) return MenuKey.Close;
        return null;
    }

    private sealed record Open(CenterMenu Menu, GameButtonFlags Held);
}
