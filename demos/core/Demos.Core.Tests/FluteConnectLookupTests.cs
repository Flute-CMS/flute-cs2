namespace Demos.Core.Tests;

public sealed class FluteConnectLookupTests
{
    [Fact]
    public void Match_id_is_read_through_the_interface_even_when_implemented_explicitly()
        => Assert.Equal("c1f0a2", FluteConnectLookup.MatchId(new FakeBridge(new FluteConnect.Api.MatchInfo("c1f0a2", "de_mirage"))));

    [Fact]
    public void No_match_or_an_empty_id_gives_null()
    {
        Assert.Null(FluteConnectLookup.MatchId(new FakeBridge(null)));
        Assert.Null(FluteConnectLookup.MatchId(new FakeBridge(new FluteConnect.Api.MatchInfo("", "de_mirage"))));
    }

    [Fact]
    public void Anything_that_is_not_the_bridge_gives_null()
    {
        Assert.Null(FluteConnectLookup.MatchId(null));
        Assert.Null(FluteConnectLookup.MatchId(new { Match = new { Id = "c1f0a2" } }));
    }

    [Fact]
    public void A_throwing_bridge_gives_null()
        => Assert.Null(FluteConnectLookup.MatchId(new ThrowingBridge()));

    [Fact]
    public void Find_is_null_when_the_bridge_assembly_is_not_loaded()
        => Assert.Null(FluteConnectLookup.Find(_ => new object()));

    private sealed class FakeBridge(FluteConnect.Api.MatchInfo? match) : FluteConnect.Api.IFluteConnect
    {
        FluteConnect.Api.MatchInfo? FluteConnect.Api.IFluteConnect.Match => match;
    }

    private sealed class ThrowingBridge : FluteConnect.Api.IFluteConnect
    {
        public FluteConnect.Api.MatchInfo? Match => throw new InvalidOperationException("bridge is shutting down");
    }
}
