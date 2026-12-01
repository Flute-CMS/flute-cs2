using System.Text.Json;
using FluteConnect.Core.Commands;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Api;
using FluteConnect.Core.Menu;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Tests;

public class MenuDocumentTests
{
    // Shape per PROTOCOL.md §8.1/§8.2.
    private const string Sample = """
        {"version":"b19","root":{"id":"root","type":"page","label":"Flute menu","label_short":"Flute","items":[
          {"id":"core.profile","type":"page","label":"Profile","label_short":"Profile","icon":"user","image":"https://x/y.png","description":"Your account","items":[
            {"id":"p.bal","type":"info","label":"Balance: 120 RUB","label_short":"Balance: 120 RUB"}]},
          {"id":"shop.vip30","type":"button","label":"VIP for thirty days","label_short":"VIP 30d — 299 ₽","price":{"amount":299,"currency":"RUB"},"price_label":"299 ₽","action":{"type":"charge_and_deliver"}},
          {"id":"shop.gold","type":"button","label":"Gold","label_short":"Gold — 10 RUB","price":{"amount":10,"currency":"RUB"},"disabled":true,"reason":"Sold out"},
          {"id":"core.settings","type":"page","label":"Settings","label_short":"Settings","items":[{"id":"s.hud","type":"toggle","label":"Show HUD","label_short":"HUD","value":true}]},
          {"id":"future","type":"carousel","label":"from a newer site","label_short":"x"},
          {"type":"button","label":"no id"},
          42
        ]}}
        """;

    private static MenuDocument Doc() => MenuDocument.Parse(JsonDocument.Parse(Sample).RootElement);

    [Fact]
    public void Parses_the_tree_and_skips_what_it_does_not_understand()
    {
        var doc = Doc();
        Assert.Equal("b19", doc.Version);
        Assert.Equal(["core.profile", "shop.vip30", "shop.gold", "core.settings"], doc.Root!.Children!.Select(c => c.Id));

        var vip = doc.Find("shop.vip30")!;
        Assert.Equal(("299 ₽", "charge_and_deliver", "VIP 30d — 299 ₽"), (vip.PriceLabel, vip.ActionType, vip.ShortLabel));
        Assert.Equal("10 RUB", doc.Find("shop.gold")!.PriceLabel); // derived from `price` when price_label is absent
        Assert.Equal("user", doc.Find("core.profile")!.Icon);
        Assert.True(doc.Find("s.hud")!.Value);
        Assert.Equal(MenuItemType.Page, doc.Find(MenuDocument.SettingsPageId)!.Type);
    }

    [Fact]
    public void Text_renderers_show_label_short_and_append_reasons()
    {
        var root = MenuService.BuildView(Doc().Root!, canGoBack: false, new MenuFeatures("text"));
        Assert.Equal("Flute", root.Title);
        Assert.Equal(["Profile", "VIP 30d — 299 ₽", "Gold — 10 RUB (Sold out)", "Settings"], root.Options.Select(o => o.Label));
        Assert.False(root.Options[2].Enabled);
    }

    [Fact]
    public void Rich_renderers_show_label_with_price_and_reasons_as_comments()
    {
        var doc = Doc();
        var features = new MenuFeatures("rich", Rich: true, Descriptions: true, Toggles: true);
        var root = MenuService.BuildView(doc.Root!, canGoBack: false, features);
        Assert.Equal("Flute menu", root.Title);
        Assert.Equal(["Profile", "VIP for thirty days — 299 ₽", "Gold — 10 RUB", "Settings"], root.Options.Select(o => o.Label));
        Assert.Equal("Sold out", root.Options[2].Description);
        Assert.Equal("Your account", root.Options[0].Description);

        var profile = MenuService.BuildView(doc.Find("core.profile")!, canGoBack: true, features);
        Assert.Equal(["Balance: 120 RUB"], profile.Lines);
        Assert.True(profile.CanGoBack);
        Assert.True(MenuService.BuildView(doc.Find("core.settings")!, true, features).Options.Single().Toggle);
    }

    [Fact]
    public void Centre_menu_draws_the_price_toggle_and_reason_on_the_right_and_skips_disabled_rows()
    {
        var page = new MenuItem("root", MenuItemType.Page, "Menu", "Menu <b>", Children:
        [
            new MenuItem("about", MenuItemType.Info, "Balance: 120", "Balance: 120"),
            new MenuItem("shop", MenuItemType.Page, "Shop", "Shop"),
            new MenuItem("vip", MenuItemType.Button, "VIP for thirty days", "VIP 30d [299 ₽]", PriceLabel: "299 ₽"),
            new MenuItem("gold", MenuItemType.Button, "Gold", "Gold [10 ₽]", PriceLabel: "10 ₽", Disabled: true, DisabledReason: "Sold out"),
            new MenuItem("hud", MenuItemType.Toggle, "Show HUD", "HUD", Value: true),
        ]);
        var view = MenuService.BuildView(page, canGoBack: true, new MenuFeatures("centre", SideColumn: true));
        Assert.Equal(["Shop", "VIP 30d", "Gold", "HUD"], view.Options.Select(o => o.Label));

        var picked = new List<string>();
        var back = 0;
        var menu = new CenterMenu(view, picked.Add, () => back++, "en");
        var html = menu.Html();
        Assert.StartsWith("<font color='#fb691e' class='fontSize-l stratum-bold'>Menu &lt;b&gt;</font><br>", html);
        Assert.Contains("<font color='#8c9298' class='fontSize-s'>Balance: 120</font><br>", html);
        Assert.Contains("<font color='#fb691e'>➤ </font><b><font color='#ffffff'>Shop</font></b><font color='#8c9298'>&nbsp;&nbsp;›</font><br>", html);
        Assert.Contains("<font color='#c9ced3'>VIP 30d</font><font color='#f2c14e'>&nbsp;&nbsp;299 ₽</font>", html);
        Assert.Contains("<font color='#6f757b'>Gold</font><font color='#6f757b'>&nbsp;&nbsp;Sold out</font>", html);
        Assert.Contains("<font color='#c9ced3'>HUD</font><font color='#5bd27a'>&nbsp;&nbsp;On</font>", html);
        Assert.DoesNotContain("/4", html);

        menu.Press(MenuKey.Down);
        menu.Press(MenuKey.Down);
        Assert.Equal(3, menu.Cursor);
        menu.Press(MenuKey.Down);
        Assert.Equal(0, menu.Cursor);
        menu.Press(MenuKey.Up);
        menu.Press(MenuKey.Pick);
        menu.Press(MenuKey.Back);
        Assert.Equal(["hud"], picked);
        Assert.Equal(1, back);
        Assert.False(menu.Press(MenuKey.Close));
    }

    [Fact]
    public void Centre_menu_scrolls_a_window_of_five_rows_with_the_cursor()
    {
        var options = Enumerable.Range(1, 8).Select(i => new MenuOption($"o{i}", $"Row {i}", null, null, true, null)).ToList();
        var menu = new CenterMenu(new MenuView("Long", null, null, [], options, false), _ => { }, () => { }, "en");
        for (var i = 0; i < 5; i++) menu.Press(MenuKey.Down);

        var html = menu.Html();
        Assert.Contains("6/8", html);
        Assert.Equal(["Row 4", "Row 5", "Row 6", "Row 7", "Row 8"],
            options.Select(o => o.Label).Where(label => html.Contains($">{label}<", StringComparison.Ordinal)));
    }

    [Fact]
    public void Garbage_yields_an_empty_menu_not_an_exception()
    {
        Assert.Null(MenuDocument.Parse(JsonDocument.Parse("[]").RootElement).Root);
        Assert.Null(MenuDocument.Parse(JsonDocument.Parse("""{"root":{"id":"x","type":"button","label":"b"}}""").RootElement).Root);
    }
}

public class CommandExecutorTests
{
    private const ulong Sid = 76561198000000001;

    private static (CommandExecutor Exec, FakeHost Host, IFluteConnect Api) Make(ConnectConfig? config = null)
    {
        var host = new FakeHost();
        var flute = new FluteConnector(host, Path.Combine(host.DataDirectory, "cfg"), "9.9.9");
        return (new CommandExecutor(host, config ?? new ConnectConfig(), flute.Extensions, _ => { }), host, flute.Extensions);
    }

    private static LinkCommand Action(string action, object? args = null, bool player = true, bool requireOnline = false)
        => new()
        {
            Id = 1,
            Kind = "action",
            Action = action,
            Args = args is null ? [] : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!,
            Player = player ? new CommandPlayer { Identity = Identity.Steam(Sid), Name = "Neo" } : null,
            RequireOnline = requireOnline,
        };

    private static OnlinePlayer Online => new(Sid, 2, 15, "Neo", 30, 3, []);

    [Fact]
    public void Unknown_actions_are_terminal_unsupported()
    {
        var (exec, _, _) = Make();
        Assert.Equal(Outcome.Unsupported, exec.Execute(Action("teleport.spawn"), []));
    }

    [Fact]
    public void Require_online_for_an_absent_player_is_deferred_with_retry()
    {
        var (exec, _, _) = Make();
        var outcome = exec.Execute(Action("message.player", new { text = "hi" }, requireOnline: true), []);
        Assert.Equal(new Outcome(AckStatus.Deferred, AckReason.PlayerOffline, 60), outcome);
    }

    [Fact]
    public void Raw_commands_get_live_placeholders_and_pass_the_blacklist()
    {
        var (exec, host, _) = Make(new ConnectConfig { AllowRawCommands = true });
        var cmd = new LinkCommand { Id = 1, Kind = "raw", Command = "css_slay #{userid}", Player = new CommandPlayer { Identity = Identity.Steam(Sid) } };

        Assert.Equal(Outcome.Offline(), exec.Execute(cmd, []));
        Assert.Equal(Outcome.Done, exec.Execute(cmd, [Online]));
        Assert.Equal(["css_slay #15"], host.Executed);

        cmd.Command = "say ok; rcon_password pwned";
        Assert.Equal(Outcome.InvalidArgs, exec.Execute(cmd, [Online]));
        Assert.Single(host.Executed);
    }

    [Fact]
    public void A_player_named_like_a_placeholder_still_gets_the_command()
    {
        var (exec, host, _) = Make(new ConnectConfig { AllowRawCommands = true });
        var cmd = new LinkCommand { Id = 1, Kind = "raw", Command = "css_give {steamid} \"{name}\"", Player = new CommandPlayer { Identity = Identity.Steam(Sid), Name = "{steamid}" } };

        Assert.Equal(Outcome.Done, exec.Execute(cmd, []));
        Assert.Equal(["css_give 76561198000000001 \"steamid\""], host.Executed);
    }

    [Fact]
    public void Raw_commands_are_off_by_default()
    {
        var (exec, host, _) = Make();
        Assert.Equal(Outcome.Unsupported, exec.Execute(new LinkCommand { Id = 1, Kind = "raw", Command = "say hi" }, []));
        Assert.Empty(host.Executed);
        Assert.DoesNotContain("raw", exec.Capabilities());
    }

    [Fact]
    public void An_extension_action_is_a_capability_while_registered_and_its_result_is_the_ack()
    {
        var (exec, _, api) = Make();
        Assert.DoesNotContain("ban.apply", exec.Capabilities());

        ActionCall? seen = null;
        Assert.True(api.RegisterAction("FluteCS2Sanctions", "ban.apply", call => { seen = call; return ActionResult.Offline(); }));
        Assert.False(api.RegisterAction("Other", "ban.apply", _ => ActionResult.Done));
        Assert.False(api.RegisterAction("Other", "player.kick", _ => ActionResult.Done));
        Assert.Contains("ban.apply", exec.Capabilities());

        Assert.Equal(new Outcome(AckStatus.Deferred, AckReason.PlayerOffline, 60), exec.Execute(Action("ban.apply", new { duration = 60, @ref = "41" }), [Online]));
        Assert.Equal((Sid, "Neo", "41", "60", "ct"), (seen!.SteamId, seen.PlayerName, seen.Arg("ref"), seen.Arg("duration"), seen.Online!.Team));

        api.Unregister("FluteCS2Sanctions");
        Assert.DoesNotContain("ban.apply", exec.Capabilities());
        Assert.Equal(Outcome.Unsupported, exec.Execute(Action("ban.apply"), []));
    }

    [Fact]
    public void Notify_falls_back_to_chat_when_the_renderer_has_no_toasts()
    {
        var (exec, host, _) = Make();
        exec.Execute(Action("notify.player", new { title = "VIP", text = "Thanks!" }), [Online]);
        Assert.Contains("Thanks!", Assert.Single(host.Chats).Text, StringComparison.Ordinal);
    }
}
