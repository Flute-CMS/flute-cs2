using System.Text.Json;
using FluteConnect.Core.Config;
using FluteConnect.Core.Protocol;

namespace FluteConnect.Core.Commands;

public sealed class QueuedCommand
{
    public required LinkCommand Command { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

/// What must survive a map change, a plugin reload or a crash — one small JSON file (data/state.json):
///  - received commands not executed yet (their `delay` has not elapsed),
///  - acks not yet delivered to the site,
///  - ids executed in the last 24 h (PROTOCOL.md §4.1: delivery is at-least-once, a re-delivered id is
///    answered `done` without running it again).
///
/// ponytail: whole-file atomic rewrite on every change — fine for hundreds of entries; switch to an
/// append-only log if a server ever keeps tens of thousands.
public sealed class LocalState
{
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromHours(24);
    private const int MaxAcks = 5000;

    private readonly object _lock = new();
    private readonly string? _path;
    private Snapshot _s = new();
    private sealed class Snapshot
    {
        public List<QueuedCommand> Pending { get; set; } = [];
        public List<Ack> Acks { get; set; } = [];
        /// command id → when it finished.
        public Dictionary<long, DateTimeOffset> Done { get; set; } = [];
    }

    /// path = null keeps everything in memory (tests).
    public LocalState(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            _s = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), Json.File) ?? new Snapshot();
        }
        catch (JsonException)
        {
            // A corrupt state file must not keep the plugin from starting; keep it aside for a human.
            File.Move(path, path + ".corrupt", overwrite: true);
        }
    }

    public int PendingCount { get { lock (_lock) return _s.Pending.Count; } }
    public int AckCount { get { lock (_lock) return _s.Acks.Count; } }

    public enum Receipt
    {
        Queued,
        /// Already executed within 24 h: acked `done` again, not queued.
        Duplicate,
        /// Already waiting in the queue.
        AlreadyQueued,
    }

    public Receipt Receive(LinkCommand command, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_s.Done.ContainsKey(command.Id))
            {
                _s.Acks.Add(new Ack { Id = command.Id, ClaimToken = command.ClaimToken, Status = AckStatus.Done });
                Save();
                return Receipt.Duplicate;
            }

            var queued = _s.Pending.Find(p => p.Command.Id == command.Id);
            if (queued is not null)
            {
                // Re-delivered after the site's 10-minute claim timeout: keep our copy, take the new claim token.
                queued.Command.ClaimToken = command.ClaimToken;
                Save();
                return Receipt.AlreadyQueued;
            }

            _s.Pending.Add(new QueuedCommand { Command = command, ReceivedAt = now });
            Save();
            return Receipt.Queued;
        }
    }

    /// Removes and returns every command whose delay has elapsed. Expired ones are acked
    /// `failed/expired` here and never returned (§4.1: never execute after expires_at).
    public List<LinkCommand> TakeDue(DateTimeOffset now)
    {
        lock (_lock)
        {
            var due = new List<LinkCommand>();
            var changed = false;
            foreach (var q in _s.Pending.ToList())
            {
                var c = q.Command;
                if (c.ExpiresAt is { } exp && exp <= now)
                {
                    _s.Pending.Remove(q);
                    Finish(c, AckStatus.Failed, AckReason.Expired, null, now);
                    changed = true;
                }
                else if (q.ReceivedAt.AddSeconds(Math.Max(0, c.Delay)) <= now)
                {
                    _s.Pending.Remove(q);
                    due.Add(c);
                    changed = true;
                }
            }

            if (changed) Save();
            return due;
        }
    }

    /// Records the outcome and queues its ack.
    public void Complete(LinkCommand command, string status, string? reason, DateTimeOffset now, int? retryIn = null)
    {
        lock (_lock)
        {
            Finish(command, status, reason, retryIn, now);
            Save();
        }
    }

    public List<Ack> PeekAcks(int max)
    {
        lock (_lock) return _s.Acks.Take(max).ToList();
    }

    /// Drops acks the site has received. Reference equality: exactly the objects PeekAcks handed out.
    public void RemoveAcks(IReadOnlyCollection<Ack> sent)
    {
        lock (_lock)
        {
            if (_s.Acks.RemoveAll(sent.Contains) > 0) Save();
        }
    }

    public void PruneDone(DateTimeOffset now)
    {
        lock (_lock)
        {
            var old = _s.Done.Where(kv => now - kv.Value > DedupeWindow).Select(kv => kv.Key).ToList();
            foreach (var id in old) _s.Done.Remove(id);
            if (old.Count > 0) Save();
        }
    }

    private void Finish(LinkCommand c, string status, string? reason, int? retryIn, DateTimeOffset now)
    {
        // require_online: the site gates it by the player list and must re-deliver it at the sync that follows
        // the join — a retry_in would hold it back. Nothing is kept locally: the site stays the source of truth.
        if (status == AckStatus.Deferred && c.RequireOnline) retryIn = null;
        _s.Acks.Add(new Ack { Id = c.Id, ClaimToken = c.ClaimToken, Status = status, Reason = reason, RetryIn = retryIn });
        if (_s.Acks.Count > MaxAcks) _s.Acks.RemoveRange(0, _s.Acks.Count - MaxAcks);
        // Only outcomes the site treats as final are remembered: a plain `failed` is retried by the site
        // (§4.2) and must run again when it comes back, so it must not be answered `done` from here.
        if (status == AckStatus.Done || (status == AckStatus.Failed && AckReason.IsTerminal(reason)))
            _s.Done[c.Id] = now;
    }

    private void Save()
    {
        if (_path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.Write(_path, JsonSerializer.Serialize(_s, Json.File));
    }
}
