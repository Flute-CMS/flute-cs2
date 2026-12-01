namespace FluteConnect.Core.Http;

/// Exponential backoff with "equal jitter": half the window fixed, half random, so a fleet of servers
/// restarted together does not hammer the site in lockstep, yet no retry fires immediately.
public sealed class Backoff(TimeSpan initial, TimeSpan max, Random? random = null)
{
    private readonly Random _random = random ?? Random.Shared;

    public int Failures { get; private set; }

    public void Reset() => Failures = 0;

    /// Registers a failure and returns how long to wait. `retryAfter` (from a 429/503) is a floor.
    public TimeSpan Next(TimeSpan? retryAfter = null)
    {
        Failures++;
        var exp = initial.TotalSeconds * Math.Pow(2, Math.Min(Failures - 1, 16));
        var window = Math.Min(exp, max.TotalSeconds);
        var delay = TimeSpan.FromSeconds(window / 2 + _random.NextDouble() * window / 2);
        if (retryAfter is { } ra && ra > delay) delay = ra > max ? max : ra;
        return delay;
    }
}
