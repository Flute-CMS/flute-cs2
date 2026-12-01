using System.Globalization;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Events;

/// Game events waiting to ride on the next sync (or a /link/events batch). Bounded: while the site is
/// unreachable the oldest events are dropped rather than growing the game process's memory forever.
public sealed class EventBuffer(int capacity = 5000)
{
    public const int BatchSize = 100;

    private readonly LinkedList<GameEvent> _events = new();
    private readonly object _lock = new();
    // Unique per process start, so ids never repeat across restarts within the site's dedupe window.
    private readonly string _run = Guid.NewGuid().ToString("N")[..12];
    private long _sequence;

    public long Dropped { get; private set; }

    public int Count { get { lock (_lock) return _events.Count; } }

    public void Add(GameEvent ev)
    {
        lock (_lock)
        {
            ev.Id ??= string.Create(CultureInfo.InvariantCulture, $"{_run}-{++_sequence}");
            _events.AddLast(ev);
            while (_events.Count > capacity)
            {
                _events.RemoveFirst();
                Dropped++;
            }
        }
    }

    public List<GameEvent> Take(int max = BatchSize)
    {
        lock (_lock)
        {
            var batch = new List<GameEvent>(Math.Min(max, _events.Count));
            while (batch.Count < max && _events.First is { } first)
            {
                batch.Add(first.Value);
                _events.RemoveFirst();
            }

            return batch;
        }
    }

    /// Puts an unsent batch back in front, preserving order (subject to the capacity cap).
    public void Return(List<GameEvent> batch)
    {
        lock (_lock)
        {
            for (var i = batch.Count - 1; i >= 0; i--) _events.AddFirst(batch[i]);
            while (_events.Count > capacity)
            {
                _events.RemoveFirst();
                Dropped++;
            }
        }
    }
}
