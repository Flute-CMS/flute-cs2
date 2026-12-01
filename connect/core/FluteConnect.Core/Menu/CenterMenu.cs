using System.Net;
using System.Text;
using FluteConnect.Core.Host;
using FluteConnect.Core.Text;

namespace FluteConnect.Core.Menu;

public enum MenuKey
{
    Up,
    Down,
    Pick,
    Back,
    Close,
}

/// The CS2 centre-screen menu of the CounterStrikeSharp and SwiftlyS2 renderers: one page as panorama HTML,
/// a cursor over the options and a window of Window rows that scrolls with it. The renderer feeds key
/// presses and re-sends Html() while the menu is open.
public sealed class CenterMenu
{
    public const int Window = 5;

    private const string Accent = "#fb691e";
    private const string White = "#ffffff";
    private const string Text = "#c9ced3";
    private const string Dim = "#6f757b";
    private const string Hint = "#8c9298";
    private const string Price = "#f2c14e";
    private const string On = "#5bd27a";
    private const string Off = "#ff6464";

    private readonly MenuView _view;
    private readonly Action<string> _onSelect;
    private readonly Action _onBack;
    private readonly string _lang;
    private string? _html;

    public CenterMenu(MenuView view, Action<string> onSelect, Action onBack, string lang)
    {
        _view = view;
        _onSelect = onSelect;
        _onBack = onBack;
        _lang = lang;
        Cursor = Math.Max(0, Next(-1, 1));
    }

    public int Cursor { get; private set; }

    /// false: the player closed the menu. onSelect/onBack may replace this menu with a new Show before it returns.
    public bool Press(MenuKey key)
    {
        var options = _view.Options;
        switch (key)
        {
            case MenuKey.Up or MenuKey.Down when options.Count > 0:
                var next = Next(Cursor, key == MenuKey.Up ? -1 : 1);
                if (next >= 0 && next != Cursor)
                {
                    Cursor = next;
                    _html = null;
                }
                break;
            case MenuKey.Pick when Cursor < options.Count && options[Cursor].Enabled:
                _onSelect(options[Cursor].Key);
                break;
            case MenuKey.Back when _view.CanGoBack:
                _onBack();
                break;
            case MenuKey.Close:
                return false;
        }

        return true;
    }

    public string Html() => _html ??= Build();

    /// The nearest enabled option from `from` in direction `step`, wrapping; -1 when none is enabled.
    private int Next(int from, int step)
    {
        var options = _view.Options;
        for (var i = 1; i <= options.Count; i++)
        {
            var at = ((from + step * i) % options.Count + options.Count) % options.Count;
            if (options[at].Enabled) return at;
        }

        return -1;
    }

    private string Build()
    {
        var options = _view.Options;
        var html = new StringBuilder();
        Font(html, Accent, _view.Title, "fontSize-l stratum-bold");
        if (options.Count > Window) Font(html, Hint, $"  {Cursor + 1}/{options.Count}", "fontSize-s");
        html.Append("<br>");

        foreach (var line in _view.Lines)
        {
            Font(html, Hint, line, "fontSize-s");
            html.Append("<br>");
        }

        var start = Math.Max(0, Math.Min(Cursor - Window / 2, options.Count - Window));
        for (var at = start; at < Math.Min(start + Window, options.Count); at++)
        {
            var option = options[at];
            if (at == Cursor)
            {
                Font(html, Accent, "➤ ");
                html.Append("<b>");
                Font(html, option.Enabled ? White : Dim, option.Label);
                html.Append("</b>");
            }
            else Font(html, option.Enabled ? Text : Dim, option.Label);

            if (Side(option) is var (text, color)) Font(html, color, "  " + text);
            html.Append("<br>");
        }

        html.Append("<font class='fontSize-s'>");
        Font(html, White, "W/S");
        Font(html, Hint, " ▲▼  ");
        Font(html, White, "E");
        Font(html, Hint, " ✔  ");
        Font(html, White, "A");
        Font(html, Hint, " ←  ");
        Font(html, White, "R");
        Font(html, Hint, " ✖");
        return html.Append("</font>").ToString();
    }

    private (string Text, string Color)? Side(MenuOption option)
    {
        if (!option.Enabled && option.Reason is { Length: > 0 } why) return (why, Dim);
        if (option.IsPage) return ("›", Hint);
        if (option.Toggle is { } on) return on ? (Phrases.Get(_lang, "menu_on"), On) : (Phrases.Get(_lang, "menu_off"), Off);
        return option.Price is { Length: > 0 } price ? (price, Price) : null;
    }

    // Panorama collapses runs of spaces, so the gaps are non-breaking.
    private static void Font(StringBuilder html, string color, string text, string? cls = null)
    {
        html.Append("<font color='").Append(color).Append('\'');
        if (cls is not null) html.Append(" class='").Append(cls).Append('\'');
        html.Append('>').Append(WebUtility.HtmlEncode(text).Replace("  ", "&nbsp;&nbsp;", StringComparison.Ordinal)).Append("</font>");
    }
}
