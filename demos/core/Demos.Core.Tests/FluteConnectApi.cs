// The shape of FluteCS2Connect's contract that FluteConnectLookup reads by name.
namespace FluteConnect.Api;

public interface IFluteConnect
{
    MatchInfo? Match { get; }
}

public sealed record MatchInfo(string Id, string Map);
