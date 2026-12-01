using System.Text.Json;

namespace FluteConnect.Core.Menu;

public enum MenuItemType
{
    Page,
    Button,
    Info,
    Toggle,
}

/// One node of the menu tree (PROTOCOL.md §8.2). Pages carry Children; everything else is a leaf.
/// `ShortLabel` is the site's label_short: ≤ max_title_len with the price already appended — what text
/// renderers show.
public sealed record MenuItem(
    string Id,
    MenuItemType Type,
    string Label,
    string ShortLabel,
    string? Description = null,
    string? Image = null,
    string? PriceLabel = null,
    bool Disabled = false,
    string? DisabledReason = null,
    bool Value = false,
    string? ActionType = null,
    string? Icon = null,
    IReadOnlyList<MenuItem>? Children = null);

/// The declarative in-game menu served by GET /link/menu. Parsing is lenient on purpose: an unknown
/// item type or a missing field degrades to something displayable (or is skipped) instead of
/// throwing — the menu is assembled by site modules, and one bad entry must not break !menu.
public sealed class MenuDocument
{
    public const string SettingsPageId = "core.settings";

    public bool Enabled { get; init; } = true;
    public string Version { get; init; } = "";
    public MenuItem? Root { get; init; }

    /// Depth-first search by id (the tree is small; ids are unique per §8.2).
    public MenuItem? Find(string id) => Root is null ? null : Find(Root, id);

    private static MenuItem? Find(MenuItem node, string id)
    {
        if (node.Id == id) return node;
        if (node.Children is null) return null;
        foreach (var child in node.Children)
            if (Find(child, id) is { } hit) return hit;
        return null;
    }

    public static MenuDocument Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return new MenuDocument();
        var root = data.TryGetProperty("root", out var r) ? ParseItem(r, 0) : null;
        return new MenuDocument
        {
            Enabled = Bool(data, "enabled") ?? true,
            Version = Str(data, "version") ?? "",
            Root = root is { Type: MenuItemType.Page } ? root : null,
        };
    }

    private static MenuItem? ParseItem(JsonElement el, int depth)
    {
        if (el.ValueKind != JsonValueKind.Object || depth > 16) return null;
        var id = Str(el, "id");
        if (string.IsNullOrEmpty(id)) return null;

        var label = Str(el, "label") ?? Str(el, "title") ?? Str(el, "text") ?? id;
        var shortLabel = Str(el, "label_short") ?? label;
        var icon = Str(el, "icon_game") ?? Str(el, "icon");

        switch (Str(el, "type"))
        {
            case "page":
                var children = new List<MenuItem>();
                if (el.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var child in items.EnumerateArray())
                        if (ParseItem(child, depth + 1) is { } item) children.Add(item);
                return new MenuItem(id, MenuItemType.Page, label, shortLabel,
                    Description: Str(el, "description"), Image: Str(el, "image"), Icon: icon, Children: children);

            case "button":
                var action = el.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "type") : null;
                return new MenuItem(id, MenuItemType.Button, label, shortLabel,
                    PriceLabel: Str(el, "price_label") ?? PriceLabel(el), Disabled: Bool(el, "disabled") ?? false,
                    DisabledReason: Str(el, "reason"), ActionType: action, Icon: icon);

            case "info":
                return new MenuItem(id, MenuItemType.Info, label, label, Icon: icon);

            case "toggle":
                return new MenuItem(id, MenuItemType.Toggle, label, shortLabel, Value: Bool(el, "value") ?? false,
                    Disabled: Bool(el, "disabled") ?? false, DisabledReason: Str(el, "reason"), Icon: icon);

            default:
                return null; // a type from a newer site: skip rather than render something misleading
        }
    }

    /// Fallback when the site sent `price` without `price_label`.
    private static string? PriceLabel(JsonElement button)
    {
        if (!button.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Object) return null;
        var amount = Str(price, "amount");
        if (amount is null) return null;
        var currency = Str(price, "currency");
        return currency is null ? amount : $"{amount} {currency}";
    }

    private static string? Str(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static bool? Bool(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.GetDecimal() != 0,
            JsonValueKind.String => v.GetString() is "1" or "true",
            _ => null,
        } : null;
}
