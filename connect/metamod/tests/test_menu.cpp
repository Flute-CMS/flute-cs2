#include "core/menu.h"

#include <doctest.h>

using namespace flute;

namespace {

const char* kMenu = R"({
  "version": "b1946ac9",
  "root": {"id": "root", "type": "page", "label": "Menu", "label_short": "Menu", "items": [
    {"id": "core.profile", "type": "page", "label": "Profile", "label_short": "Profile", "icon": "user", "items": [
      {"id": "p.info", "type": "info", "label": "Balance: 10 FC", "label_short": "Balance: 10 FC"},
      {"id": "p.deep", "type": "page", "label": "Deeper", "items": [
        {"id": "p.deep.btn", "type": "button", "label": "Deep button", "action": {"type": "custom"}}
      ]}
    ]},
    {"id": "shop.vip", "type": "button", "label": "VIP 30 days", "label_short": "VIP 30d - 49.9 FC",
     "price": {"amount": 49.9, "currency": "FC"}, "price_label": "49.9 FC", "action": {"type": "charge_and_deliver"}},
    {"id": "shop.old", "type": "button", "label": "Old price", "price": {"amount": "5", "currency": "FC", "text": "5 coins"}},
    {"id": "shop.locked", "type": "button", "label": "Locked", "label_short": "Locked", "disabled": true,
     "reason": "Link your account", "action": {"type": "command"}},
    {"id": "core.settings", "type": "page", "label": "Settings", "items": [
      {"id": "s.hud", "type": "toggle", "label": "Show HUD", "value": true},
      {"id": "s.off", "type": "toggle", "label": "Sounds", "value": false, "icon": "gear", "icon_game": "sound"}
    ]},
    {"id": "future", "type": "carousel", "label": "From a newer site"},
    {"type": "button", "label": "No id"},
    "not an object"
  ]}
})";

}  // namespace

TEST_CASE("menu document: nested pages, prices, disabled, toggles, unknown types skipped") {
    const MenuDocument doc = MenuDocument::Parse(Json::parse(kMenu));
    REQUIRE(doc.root);
    CHECK(doc.version == "b1946ac9");
    CHECK(doc.root->children.size() == 5);  // carousel, id-less button and the string are dropped

    const MenuItem* deep = doc.Find("p.deep.btn");
    REQUIRE(deep != nullptr);
    CHECK(deep->type == ItemType::Button);
    CHECK(deep->label_short == "Deep button");  // falls back to label

    const MenuItem* vip = doc.Find("shop.vip");
    REQUIRE(vip != nullptr);
    CHECK(vip->has_price);
    CHECK(vip->price_label == "49.9 FC");
    CHECK(vip->action_type == "charge_and_deliver");
    CHECK(doc.Find("shop.old")->price_label == "5 coins");  // price.text of an older site

    CHECK(doc.Find("s.off")->icon == "sound");  // icon_game wins
    CHECK_FALSE(doc.Find("future"));
}

TEST_CASE("menu view: labels, lines, disabled reason, toggles, back") {
    const MenuDocument doc = MenuDocument::Parse(Json::parse(kMenu));
    const MenuView root = BuildView(*doc.root, false);
    CHECK(root.title == "Menu");
    CHECK_FALSE(root.can_go_back);
    REQUIRE(root.options.size() == 5);
    CHECK(root.options[1].label == "VIP 30 days - 49.9 FC");
    CHECK(root.options[1].label_short == "VIP 30d - 49.9 FC");
    CHECK(root.options[3].enabled == false);
    CHECK(root.options[3].label == "Locked (Link your account)");
    CHECK(root.options[3].label_short == "Locked (Link your account)");

    const MenuView profile = BuildView(*doc.Find("core.profile"), true);
    CHECK(profile.can_go_back);
    CHECK(profile.lines == std::vector<std::string>{"Balance: 10 FC"});
    CHECK(profile.options.size() == 1);

    const MenuView settings = BuildView(*doc.Find(MenuDocument::kSettingsPageId), true);
    REQUIRE(settings.options.size() == 2);
    CHECK(settings.options[0].toggle == std::optional<bool>(true));
    CHECK(settings.options[1].toggle == std::optional<bool>(false));
}

TEST_CASE("menu document: garbage in, empty document out") {
    CHECK_FALSE(MenuDocument::Parse(Json()).root);
    CHECK_FALSE(MenuDocument::Parse(Json::parse(R"({"root": {"id": "x", "type": "button"}})")).root);
}
