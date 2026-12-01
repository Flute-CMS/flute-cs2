#include "core/menu.h"

#include "core/text.h"

namespace flute {
namespace {

constexpr int kMaxDepth = 16;

const MenuItem* FindIn(const MenuItem& node, const std::string& id) {
    if (node.id == id) return &node;
    for (const auto& child : node.children)
        if (const MenuItem* hit = FindIn(child, id)) return hit;
    return nullptr;
}

std::string S(const Json& j, const char* key) { return Str(j, key).value_or(""); }

std::optional<MenuItem> ParseItem(const Json& el, int depth) {
    if (!el.is_object() || depth > kMaxDepth) return std::nullopt;
    MenuItem item;
    item.id = S(el, "id");
    if (item.id.empty()) return std::nullopt;

    // `title` is the pre-label_short name of a page; accepted so an older site still renders.
    item.label = S(el, "label");
    if (item.label.empty()) item.label = S(el, "title");
    if (item.label.empty()) item.label = S(el, "text");
    if (item.label.empty()) item.label = item.id;
    item.label_short = S(el, "label_short");
    if (item.label_short.empty()) item.label_short = item.label;
    item.icon = S(el, "icon_game");
    if (item.icon.empty()) item.icon = S(el, "icon");
    item.description = S(el, "description");
    item.image = S(el, "image");
    item.disabled = Bool(el, "disabled").value_or(false);
    item.reason = S(el, "reason");

    const std::string type = S(el, "type");
    if (type == "page") {
        item.type = ItemType::Page;
        if (const Json* items = Field(el, "items"); items != nullptr && items->is_array())
            for (const auto& child : *items)
                if (auto c = ParseItem(child, depth + 1)) item.children.push_back(std::move(*c));
    } else if (type == "button") {
        item.type = ItemType::Button;
        if (const Json* action = Field(el, "action")) item.action_type = S(*action, "type");
        item.price_label = S(el, "price_label");
        if (const Json* price = Field(el, "price"); price != nullptr && price->is_object()) {
            item.has_price = true;
            if (item.price_label.empty()) item.price_label = S(*price, "text");
            if (item.price_label.empty() && Str(*price, "amount"))
                item.price_label = Trim(S(*price, "amount") + " " + S(*price, "currency"));
        }
    } else if (type == "info") {
        item.type = ItemType::Info;
    } else if (type == "toggle") {
        item.type = ItemType::Toggle;
        item.value = Bool(el, "value").value_or(false);
    } else {
        return std::nullopt;  // a type from a newer site: skip rather than render something misleading
    }
    return item;
}

}  // namespace

const MenuItem* MenuDocument::Find(const std::string& id) const { return root ? FindIn(*root, id) : nullptr; }

MenuDocument MenuDocument::Parse(const Json& data) {
    MenuDocument doc;
    if (!data.is_object()) return doc;
    doc.version = Str(data, "version").value_or("");
    doc.enabled = Bool(data, "enabled").value_or(true);
    if (const Json* r = Field(data, "root")) {
        auto root = ParseItem(*r, 0);
        if (root && root->type == ItemType::Page) doc.root = std::move(root);
    }
    return doc;
}

MenuView BuildView(const MenuItem& page, bool can_go_back) {
    MenuView view;
    view.title = page.label;
    view.description = page.description;
    view.can_go_back = can_go_back;
    for (const auto& item : page.children) {
        if (item.type == ItemType::Info) {
            view.lines.push_back(item.label);
            continue;
        }
        MenuOption option;
        option.key = item.id;
        option.label = item.label;
        option.label_short = item.label_short;
        option.icon = item.icon;
        option.enabled = !item.disabled;
        if (item.type == ItemType::Button && !item.price_label.empty()) option.label += " - " + item.price_label;
        if (item.type == ItemType::Toggle) option.toggle = item.value;
        if (item.disabled && !item.reason.empty()) {
            option.label += " (" + item.reason + ")";
            option.label_short += " (" + item.reason + ")";
        }
        view.options.push_back(std::move(option));
    }
    return view;
}

}  // namespace flute
