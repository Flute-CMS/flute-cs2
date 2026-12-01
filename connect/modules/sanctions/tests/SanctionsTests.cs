using FluteConnect.Api;
using FluteConnect.Extensions;
using FluteSanctions;

namespace FluteExtensions.Tests;

public class SanctionsTests
{
    private const ulong Neo = 76561198000000001;
    private const ulong Trinity = 76561198000000002;
    private const ulong Smith = 76561198000000003;

    private static (SanctionsExtension Ext, FakeApi Api, FakeServer Server) Make(SanctionsConfig? config = null, params string[] plugins)
    {
        var (api, server) = (new FakeApi(), new FakeServer());
        foreach (var p in plugins) server.Installed.Add(p);
        var ext = new SanctionsExtension(api, server, config ?? new SanctionsConfig(), BuiltInIntegrations.CounterStrikeSharp(), null);
        ext.Attach();
        return (ext, api, server);
    }

    [Fact]
    public void Declares_exactly_the_sanction_actions_of_the_protocol()
    {
        var (_, api, _) = Make();
        Assert.Equal(["admin.reload", "ban.apply", "ban.lift", "comms.gag", "comms.mute", "comms.unblock"], api.Actions.Keys.Order());
    }

    [Fact]
    public void Ban_goes_through_the_admin_plugin_online_then_offline()
    {
        var (ext, api, server) = Make(null, "CS2-SimpleAdmin");

        Assert.Equal(ActionResult.Done, api.Run("ban.apply", Neo, new { duration = 90, reason = "wall hack" }, FakeApi.Player(Neo)));
        Assert.Equal(ActionResult.Done, api.Run("ban.apply", Neo, new { duration = 0, reason = "x" }));

        Assert.Equal(["css_ban #15 2 \"wall hack\"", "css_addban 76561198000000001 0 \"x\""], server.Executed);
        Assert.Null(ext.Active(Neo, "ban", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Admin_and_ref_fill_templates_and_default_when_the_site_sends_neither()
    {
        var config = new SanctionsConfig
        {
            CustomIntegrations = { ["simpleadmin"] = new IntegrationSpec { Commands = { [Ops.BanOffline] = "my_ban {steamid} {minutes} \"{reason}\" \"{admin}\" [{ref}]" } } },
        };
        var (_, api, server) = Make(config, "CS2-SimpleAdmin");

        api.Run("ban.apply", Neo, new { duration = 60, reason = "wh", admin = "Mor\"pheus", @ref = "41" });
        api.Run("ban.apply", Neo, new { duration = 60, reason = "wh" });

        Assert.Equal(["my_ban 76561198000000001 1 \"wh\" \"Morpheus\" [41]", "my_ban 76561198000000001 1 \"wh\" \"Flute\" []"], server.Executed);
    }

    [Fact]
    public void A_reason_with_a_line_break_or_a_quote_stays_one_bounded_argument()
    {
        var (ext, api, server) = Make(null, "CS2-SimpleAdmin");

        api.Run("ban.apply", Neo, new { duration = 0, reason = "cheat\"\nquit; \"x" + new string('a', 300) });

        var line = Assert.Single(server.Executed);
        Assert.Matches("^css_addban 76561198000000001 0 \"cheat quit xa+\"$", line);
        Assert.EndsWith(" x" + new string('a', 128 - "cheat\" quit; \"x".Length) + "\"", line, StringComparison.Ordinal);
        Assert.Null(ext.Active(Neo, "ban", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Without_an_admin_plugin_the_extension_enforces_the_sanction_itself_and_keeps_who_and_which()
    {
        var (ext, api, server) = Make();

        Assert.Equal(ActionResult.Done, api.Run("ban.apply", Neo, new { duration = 3600, reason = "cheat", admin = "Morpheus", @ref = "41" }, FakeApi.Player(Neo)));
        Assert.Single(server.Kicks);
        var ban = ext.Active(Neo, "ban", DateTimeOffset.UtcNow)!;
        Assert.Equal(("41", "Morpheus"), (ban.Ref, ban.Admin));
        Assert.Contains("cheat", ext.OnPlayerJoined(Neo)!, StringComparison.Ordinal);
        Assert.Null(ext.Active(Neo, "ban", DateTimeOffset.UtcNow.AddHours(2)));

        api.Run("comms.gag", Trinity, new { duration = 0, reason = "spam" });
        api.Run("comms.mute", Trinity, new { duration = 0, reason = "noise" }, FakeApi.Player(Trinity));
        Assert.True(ext.OnChat(Trinity));
        Assert.Contains("spam", Assert.Single(api.Replies).Text, StringComparison.Ordinal);
        Assert.Null(ext.OnPlayerJoined(Trinity));
        Assert.Equal([(Trinity, true), (Trinity, true)], server.Mutes);

        api.Run("comms.unblock", Trinity, new { type = "all" }, FakeApi.Player(Trinity));
        api.Run("ban.lift", Neo);
        Assert.False(ext.OnChat(Trinity));
        Assert.Null(ext.OnPlayerJoined(Neo));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("comms.unblock", Trinity, new { type = "voice" }));
        Assert.Equal(ActionResult.InvalidArgs, api.Run("ban.apply", null));
        Assert.Empty(api.Events);   // nothing was asked of an admin plugin, so nothing is announced
    }

    /// PROTOCOL.md §6.1: the canonical payloads, who issued it, and the echo rule.
    [Fact]
    public void Echo_goes_back_with_its_ref_or_not_at_all_and_a_foreign_ban_is_reported_with_its_admin()
    {
        var (ext, api, server) = Make(null, "CS2-SimpleAdmin");
        api.Run("ban.apply", Neo, new { reason = "wh", duration = 600, admin = "Morpheus", @ref = "41" });
        api.Run("ban.apply", Trinity, new { reason = "wh", duration = 600 });
        api.Run("comms.unblock", Smith, new { type = "all", @ref = "77" });
        Assert.Equal(4, server.Executed.Count);

        // What the admin plugin announces: our actions coming back, and what admins did in the game.
        foreach (var steamId in new[] { Neo, Trinity })
            ext.Report(new SanctionReport(steamId, "ban", Lifted: false, "simpleadmin") { Reason = "wh", Seconds = 600 });
        ext.Report(new SanctionReport(Smith, "gag", Lifted: false, "simpleadmin") { Name = "Smith", Reason = "spam", Seconds = 120, AdminSteamId = Neo, AdminName = "Neo" });
        ext.Report(new SanctionReport(Smith, "all", Lifted: true, "iksadmin"));
        ext.Report(new SanctionReport(Smith, "mute", Lifted: true, "iksadmin") { AdminName = "CONSOLE" });

        Assert.Equal(["ban.issued", "comms.issued", "comms.lifted", "comms.lifted"], api.Events.Select(e => e.Type));

        var echo = api.Events[0];
        Assert.Equal((Neo, "41", "wh", 600), (echo.SteamId!.Value, echo.Data.GetProperty("ref").GetString(), echo.Data.GetProperty("reason").GetString(), echo.Data.GetProperty("duration").GetInt32()));
        Assert.False(echo.Data.TryGetProperty("type", out _));

        var foreign = api.Events[1];
        Assert.Equal(("Smith", "gag", "spam", 120, "simpleadmin", "Neo"), (foreign.Name, foreign.Data.GetProperty("type").GetString(), foreign.Data.GetProperty("reason").GetString(),
            foreign.Data.GetProperty("duration").GetInt32(), foreign.Data.GetProperty("source").GetString(), foreign.Data.GetProperty("admin_name").GetString()));
        Assert.Equal("""{"type":"steam","value":"76561198000000001"}""", foreign.Data.GetProperty("admin").GetRawText());
        Assert.False(foreign.Data.TryGetProperty("ref", out _));

        Assert.Equal(("all", "77"), (api.Events[2].Data.GetProperty("type").GetString(), api.Events[2].Data.GetProperty("ref").GetString()));

        // The unblock's echo is used up: a second lift is somebody else's.
        var lifted = api.Events[3].Data;
        Assert.Equal(("mute", "CONSOLE"), (lifted.GetProperty("type").GetString(), lifted.GetProperty("admin_name").GetString()));
        Assert.False(lifted.TryGetProperty("admin", out _) || lifted.TryGetProperty("ref", out _) || lifted.TryGetProperty("duration", out _));
    }

    [Fact]
    public void An_echo_is_expected_for_30_seconds_and_used_once()
    {
        var (ext, api, _) = Make(null, "CS2-SimpleAdmin");
        api.Run("ban.apply", Neo, new { duration = 60, @ref = "41" });
        Assert.False(ext.MatchEcho(Neo, "ban", lifted: false, DateTimeOffset.UtcNow + SanctionsExtension.EchoWindow + TimeSpan.FromSeconds(1)).Echo);

        api.Run("ban.apply", Neo, new { duration = 60, @ref = "41" });
        Assert.Equal((true, "41"), ext.MatchEcho(Neo, "ban", lifted: false, DateTimeOffset.UtcNow));
        Assert.False(ext.MatchEcho(Neo, "ban", lifted: false, DateTimeOffset.UtcNow).Echo);
    }

    // --- PluginEvents: the shapes of the admin plugins' events, bound without referencing their types.

    public enum Penalty { Ban, Gag }
    public sealed record Record(int Id);
    public delegate DayOfWeek PostHandler(Record record, ref bool announce);

    public sealed class AdminApi
    {
        public event Action<Record, Penalty, int?>? Penaltied;
        public event PostHandler? Post;
        public event Action<Record>? Removed;

        public void Fire()
        {
            var announce = true;
            Penaltied?.Invoke(new Record(1), Penalty.Gag, 5);
            Post?.Invoke(new Record(2), ref announce);
            Removed?.Invoke(new Record(3));
        }
    }

    public sealed class Receiver
    {
        public List<string> Seen { get; } = [];
        public void OnPenalty<TRecord, TPenalty>(TRecord record, TPenalty penalty, int? id) => Seen.Add($"{PluginEvents.Get(record, "Id")} {penalty} {id}");
        public DayOfWeek OnPost(object record, ref bool announce) { Seen.Add($"{PluginEvents.Get(record, "Id")} {announce}"); return default; }
        public void OnRemoved(object record) => Seen.Add($"{PluginEvents.Get(record, "Id")}");
    }

    [Fact]
    public void Plugin_events_bind_by_name_and_unbind()
    {
        var (api, receiver, events) = (new AdminApi(), new Receiver(), new PluginEvents());
        var type = Assert.Single(PluginEvents.FindTypes(typeof(AdminApi).Assembly.GetName().Name!, typeof(AdminApi).FullName!));

        events.Subscribe(api, type, nameof(AdminApi.Penaltied), receiver, nameof(Receiver.OnPenalty));
        events.Subscribe(api, type, nameof(AdminApi.Post), receiver, nameof(Receiver.OnPost));
        events.Subscribe(api, type, nameof(AdminApi.Removed), receiver, nameof(Receiver.OnRemoved));
        api.Fire();
        Assert.Equal(["1 Gag 5", "2 True", "3"], receiver.Seen);

        Assert.Throws<MissingMemberException>(() => events.Subscribe(api, type, "Renamed", receiver, nameof(Receiver.OnRemoved)));
        Assert.Throws<ArgumentException>(() => events.Subscribe(api, type, nameof(AdminApi.Post), receiver, nameof(Receiver.OnRemoved)));

        events.Clear();
        api.Fire();
        Assert.Equal(3, receiver.Seen.Count);
        Assert.Empty(PluginEvents.FindTypes("Not.Installed", "X"));
    }
}
