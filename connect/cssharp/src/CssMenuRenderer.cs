using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using FluteConnect.Core.Host;
using FluteConnect.Core.Text;

namespace FluteConnect.CSSharp;

/// CounterStrikeSharp's numbered chat menu (menu_renderer = "chat"). It shows no images or per-item
/// descriptions, and there are no toasts, so the site is told exactly that and folds descriptions into
/// info lines itself.
internal sealed class CssMenuRenderer : IMenuRenderer
{
    // A text renderer: the site's label_short is shown, 7 options per page.
    public MenuFeatures Features { get; } = new("css-chat", MaxItemsPerPage: 7);

    public void Show(ulong steamId, MenuView view, Action<string> onSelect, Action onBack)
    {
        if (CssHost.Find(steamId) is not { } player) return;

        var menu = new ChatMenu(ChatText.Render(view.Title)) { ExitButton = true };

        // Info lines as disabled entries: the menu only knows selectable options.
        foreach (var line in view.Lines) menu.AddMenuOption(line, (_, _) => { }, disabled: true);

        foreach (var option in view.Options)
        {
            var label = option.Toggle is { } on ? $"{(on ? "[✔]" : "[  ]")} {option.Label}" : option.Label;
            var key = option.Key;
            menu.AddMenuOption(label, (_, _) => onSelect(key), disabled: !option.Enabled);
        }

        if (view.CanGoBack) menu.AddMenuOption("«", (_, _) => onBack());

        MenuManager.OpenChatMenu(player, menu);
    }

    public void Close(ulong steamId)
    {
        if (CssHost.Find(steamId) is { } player) MenuManager.CloseActiveMenu(player);
    }

    public bool Notify(ulong steamId, string title, string text, string type, float seconds) => false;
}
