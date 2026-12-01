// The declarative in-game menu served by GET /link/menu (PROTOCOL.md 8). Parsing is lenient on
// purpose: an unknown item type or a missing field degrades to something displayable (or is
// skipped) instead of failing - the menu is assembled by site modules, and one bad entry must not
// break !menu. Mirrors Menu/MenuDocument.cs.
#pragma once

#include "core/host.h"
#include "core/util.h"

#include <optional>
#include <string>
#include <vector>

namespace flute {

enum class ItemType { Page, Button, Info, Toggle };

struct MenuItem {
    std::string id;
    ItemType type = ItemType::Info;
    std::string label;
    std::string label_short;  // price already appended by the site
    std::string icon;         // icon_game when set, else icon
    std::string description;
    std::string image;
    std::string price_label;
    bool has_price = false;
    bool disabled = false;
    std::string reason;
    bool value = false;  // toggle state
    std::string action_type;
    std::vector<MenuItem> children;
};

struct MenuDocument {
    static constexpr const char* kSettingsPageId = "core.settings";

    std::string version;
    bool enabled = true;  // false: the admin switched the menu off (8.1)
    std::optional<MenuItem> root;

    const MenuItem* Find(const std::string& id) const;
    static MenuDocument Parse(const Json& data);
};

MenuView BuildView(const MenuItem& page, bool can_go_back);

}  // namespace flute
