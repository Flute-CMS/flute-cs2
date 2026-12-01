using System.Text.Json;
using FluteConnect.Core.Commands;
using FluteConnect.Core.Config;
using FluteConnect.Core.Host;
using FluteConnect.Core.Protocol;
using FluteConnect.Core.Text;

namespace FluteConnect.Core.Tests;

public class LocalStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);

    private static LinkCommand Cmd(long id, int delay = 0, DateTimeOffset? expires = null)
        => new() { Id = id, ClaimToken = "c" + id, Kind = "raw", Command = "say hi", Delay = delay, ExpiresAt = expires };

    [Fact]
    public void Survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flute-state-{Guid.NewGuid():N}.json");
        try
        {
            var a = new LocalState(path);
            a.Receive(Cmd(1, delay: 60), T0);
            a.Complete(Cmd(2), AckStatus.Done, null, T0);

            var b = new LocalState(path);
            Assert.Equal(1, b.PendingCount);
            Assert.Equal(1, b.AckCount);
            Assert.Equal(LocalState.Receipt.Duplicate, b.Receive(Cmd(2), T0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_corrupt_file_is_set_aside_not_fatal()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flute-state-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var s = new LocalState(path);
            Assert.Equal(0, s.PendingCount);
            Assert.True(File.Exists(path + ".corrupt"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".corrupt");
        }
    }

    [Fact]
    public void Redelivered_done_command_is_acked_done_without_running_again()
    {
        var s = new LocalState(null);
        s.Receive(Cmd(5), T0);
        Assert.Single(s.TakeDue(T0));
        s.Complete(Cmd(5), AckStatus.Done, null, T0);
        s.RemoveAcks(s.PeekAcks(10));

        Assert.Equal(LocalState.Receipt.Duplicate, s.Receive(Cmd(5), T0.AddMinutes(11)));
        Assert.Empty(s.TakeDue(T0.AddMinutes(11)));
        Assert.Equal(AckStatus.Done, Assert.Single(s.PeekAcks(10)).Status);
    }

    [Fact]
    public void Plain_failures_and_deferrals_are_not_deduplicated_but_terminal_failures_are()
    {
        var s = new LocalState(null);
        s.Complete(Cmd(1), AckStatus.Failed, "Unknown command", T0);
        s.Complete(Cmd(2), AckStatus.Deferred, AckReason.PlayerOffline, T0, 60);
        s.Complete(Cmd(3), AckStatus.Failed, AckReason.UnsupportedAction, T0);

        Assert.Equal(LocalState.Receipt.Queued, s.Receive(Cmd(1), T0));
        Assert.Equal(LocalState.Receipt.Queued, s.Receive(Cmd(2), T0));
        Assert.Equal(LocalState.Receipt.Duplicate, s.Receive(Cmd(3), T0));
    }

    [Fact]
    public void Require_online_deferral_carries_no_retry_hint_and_keeps_no_copy()
    {
        var s = new LocalState(null);
        var online = new LinkCommand { Id = 8, ClaimToken = "c8", Kind = "raw", Command = "say hi", RequireOnline = true };
        s.Receive(online, T0);
        s.Complete(Assert.Single(s.TakeDue(T0)), AckStatus.Deferred, AckReason.PlayerOffline, T0, 60);
        s.Complete(Cmd(9), AckStatus.Deferred, AckReason.PlayerOffline, T0, 60);

        var acks = s.PeekAcks(10);
        Assert.Null(acks[0].RetryIn);
        Assert.Equal(60, acks[1].RetryIn);
        Assert.Equal(0, s.PendingCount);
        Assert.Empty(s.TakeDue(T0.AddDays(1)));
    }

    [Fact]
    public void Dedupe_memory_lasts_24_hours()
    {
        var s = new LocalState(null);
        s.Complete(Cmd(1), AckStatus.Done, null, T0);
        s.PruneDone(T0.AddHours(23));
        Assert.Equal(LocalState.Receipt.Duplicate, s.Receive(Cmd(1), T0.AddHours(23)));
        s.PruneDone(T0.AddHours(25));
        Assert.Equal(LocalState.Receipt.Queued, s.Receive(Cmd(1), T0.AddHours(25)));
    }

    [Fact]
    public void Delay_and_expiry_are_honoured()
    {
        var s = new LocalState(null);
        s.Receive(Cmd(1, delay: 30), T0);
        s.Receive(Cmd(2, expires: T0.AddSeconds(10)), T0.AddSeconds(-5));
        s.Receive(Cmd(3, delay: 60, expires: T0.AddSeconds(20)), T0);

        Assert.Equal([2L], s.TakeDue(T0.AddSeconds(5)).Select(c => c.Id));
        Assert.Empty(s.PeekAcks(10));

        // #3 still waits for its delay when it expires: never executed, acked failed/expired.
        Assert.Empty(s.TakeDue(T0.AddSeconds(29)));
        var ack = Assert.Single(s.PeekAcks(10));
        Assert.Equal((3L, AckStatus.Failed, AckReason.Expired), (ack.Id, ack.Status, ack.Reason));

        Assert.Equal([1L], s.TakeDue(T0.AddSeconds(30)).Select(c => c.Id));
    }

    [Fact]
    public void Redelivery_of_a_queued_command_takes_the_new_claim_token()
    {
        var s = new LocalState(null);
        s.Receive(Cmd(1, delay: 60), T0);
        var again = Cmd(1, delay: 60);
        again.ClaimToken = "fresh";
        Assert.Equal(LocalState.Receipt.AlreadyQueued, s.Receive(again, T0));
        Assert.Equal("fresh", Assert.Single(s.TakeDue(T0.AddSeconds(60))).ClaimToken);
    }
}

public class PlaceholderTests
{
    private const ulong Sid = 76561198000000001;

    [Fact]
    public void Fills_live_and_identity_values()
    {
        var values = Placeholders.ForPlayer(Sid, 3, 17, "Neo");
        Assert.Equal("kickid 17; say Neo STEAM_1:1:19867136 [U:1:39734273] 76561198000000001 3",
            Placeholders.Apply("kickid {userid}; say {name} {steam2} {steam32} {steamid} {slot}", values));
    }

    [Fact]
    public void Player_controlled_values_cannot_inject_console_syntax()
    {
        var values = Placeholders.ForPlayer(Sid, 0, 1, "x\"; quit; \"\n//rcon");
        var line = Placeholders.Apply("say \"{name}\"", values);
        Assert.Equal("say \"x quit /rcon\"", line);
    }

    [Fact]
    public void Site_text_loses_control_characters_and_is_cut_to_length()
    {
        Assert.Equal("wall hack \"aim\"", Placeholders.SiteText("wall\r\nhack\v \"aim\"\0", 128));
        Assert.Equal(new string('a', 128), Placeholders.SiteText(new string('a', 300), 128));
        Assert.Equal("ab", Placeholders.SiteText("ab\ud83d\ude00", 3));
        Assert.Equal("", Placeholders.SiteText(null, 64));
        Assert.Equal("steamid", Placeholders.SanitizeArg("{steamid}"));
    }

    [Fact]
    public void Live_values_are_missing_for_offline_players()
    {
        var unresolved = Placeholders.Unresolved("css_ban #{userid} 0 x{online} {steamid}", Placeholders.ForPlayer(Sid));
        Assert.Equal(["userid", "online"], unresolved);
        Assert.True(Placeholders.NeedsOnline(unresolved));
        Assert.False(Placeholders.NeedsOnline(["typo"]));
    }

    [Fact]
    public void Chat_colours_render_and_survive_the_leading_code_quirk()
    {
        Assert.Equal(" \x04[Flute]\x01 hi {nope}", ChatText.Render("{green}[Flute]{default} hi {nope}"));
        Assert.Equal("[Flute] hi", ChatText.Strip("{green}[Flute]{default} hi"));
    }
}

public class PhraseTests
{
    [Theory]
    [InlineData("uk")]
    [InlineData("ua")]
    [InlineData("UK-ua")]
    public void Ukrainian_codes_pick_Ukrainian(string lang)
    {
        Assert.Equal("Вас забанено на цьому сервері: cheat", Phrases.Get(lang, "banned", "cheat"));
        Assert.Equal("Баланс: {green}5 UAH{default}", Phrases.Get(lang, "balance", "5 UAH"));
        Assert.Equal("uk", Phrases.Locale(lang));
    }

    [Fact]
    public void Other_codes_keep_their_language()
    {
        Assert.Equal("Вы забанены на этом сервере: cheat", Phrases.Get("ru", "banned", "cheat"));
        Assert.Equal("Yes", Phrases.Get("de", "confirm_yes"));
        Assert.Equal("ru", Phrases.Locale("ru"));
        Assert.Equal("de", Phrases.Locale("de"));
    }
}

public class CommandGuardTests
{
    private sealed record GuardCase(string Line, bool Blocked);
    private sealed record PlaceholderCase(string Template, Dictionary<string, string> Values, string? Result);
    private sealed record Vectors(List<GuardCase> Guard, List<PlaceholderCase> Placeholders);

    private static readonly Vectors Shared =
        JsonSerializer.Deserialize<Vectors>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "command-vectors.json")), Json.File)!;

    [Fact]
    public void Blocks_what_the_shared_cases_say_with_the_default_blacklist()
    {
        var blacklist = new ConnectConfig().CommandBlacklist;
        Assert.NotEmpty(Shared.Guard);
        Assert.All(Shared.Guard, c => Assert.True(c.Blocked == CommandGuard.FindBlocked(c.Line, blacklist) is not null, JsonSerializer.Serialize(c.Line)));
    }

    [Fact]
    public void Fills_placeholders_as_the_shared_cases_say()
    {
        Assert.NotEmpty(Shared.Placeholders);
        Assert.All(Shared.Placeholders, c => Assert.Equal(c.Result,
            Placeholders.Unresolved(c.Template, c.Values).Count > 0 ? null : Placeholders.Apply(c.Template, c.Values)));
    }

    [Fact]
    public void The_always_blocked_commands_cannot_be_lifted_by_an_empty_blacklist()
        => Assert.Equal("exec", CommandGuard.FindBlocked("say hi; exec evil.cfg", []));
}
