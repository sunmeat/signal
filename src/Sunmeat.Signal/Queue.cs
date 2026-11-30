using System.Text.Json;

namespace Sunmeat.Signal;

public sealed record NotificationJob(Notification Notification, Destination[] Destinations, DateTimeOffset Due,
    string? IdempotencyKey = null, bool Fallback = false, DateTimeOffset? ExpiresAt = null)
{
    public override string ToString() => nameof(NotificationJob);
}

public sealed record NotificationLease(string Id, string Token, NotificationJob Job, int Attempts)
{
    public override string ToString() => nameof(NotificationLease);
}

public sealed record DeadLetter(string Id, int Attempts);

public interface INotificationQueue
{
    ValueTask<string> EnqueueAsync(NotificationJob job, CancellationToken cancellationToken = default);
    ValueTask<NotificationLease?> ClaimAsync(TimeSpan lease, CancellationToken cancellationToken = default);
    ValueTask<bool> SettleAsync(NotificationLease lease, bool deadLetter, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(CancellationToken cancellationToken = default);
    ValueTask<bool> RequeueDeadLetterAsync(string id, DateTimeOffset due, CancellationToken cancellationToken = default);
    ValueTask<int> PruneExpiredAsync(CancellationToken cancellationToken = default);
}

public static class NotificationJobCodec
{
    public static string Encode(NotificationJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        SignalClient.Validate(job.Notification, job.Destinations);
        if (job.IdempotencyKey is { Length: 0 or > 128 })
            throw new ArgumentException("The idempotency key length is invalid.");
        if (job.ExpiresAt is { } expiration && expiration <= job.Due)
            throw new ArgumentException("The expiration must follow the scheduled time.");
        var result = JsonSerializer.Serialize(job);
        if (result.Length > 6 * 1024 * 1024)
            throw new ArgumentException("The serialized notification exceeds the queue limit.");
        return result;
    }

    public static NotificationJob Decode(string json)
    {
        if (json.Length > 6 * 1024 * 1024)
            throw new InvalidDataException("The notification exceeds the queue limit.");
        var job = JsonSerializer.Deserialize<NotificationJob>(json) ?? throw new InvalidDataException("Invalid queue entry.");
        SignalClient.Validate(job.Notification, job.Destinations);
        return job;
    }

    public static void ValidateLease(TimeSpan lease)
    {
        if (lease < TimeSpan.FromSeconds(1) || lease > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(lease));
    }
}

public sealed class InMemoryNotificationQueue : INotificationQueue
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly int _maxClaims;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retention = TimeSpan.FromDays(7);

    public InMemoryNotificationQueue(int capacity = 128, int maximumClaims = 3, TimeProvider? clock = null)
    {
        if (capacity is < 1 or > 10_000 || maximumClaims is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _maxClaims = maximumClaims;
        _clock = clock ?? TimeProvider.System;
    }

    public ValueTask<string> EnqueueAsync(NotificationJob job, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = NotificationJobCodec.Encode(job);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Prune(now);
            if (job.IdempotencyKey is not null && _entries.Values.FirstOrDefault(entry =>
                entry.Key == job.IdempotencyKey) is { } duplicate)
                return ValueTask.FromResult(duplicate.Id);
            if (_entries.Values.Count(entry => entry.FinishedAt is null) >= _capacity ||
                _entries.Count >= _capacity * 4)
                throw new InvalidOperationException("The notification queue is full.");
            var id = Guid.NewGuid().ToString("N");
            _entries.Add(id, new(id, job.IdempotencyKey, payload, job.Due, job.Notification.Priority, job.ExpiresAt));
            return ValueTask.FromResult(id);
        }
    }

    public ValueTask<NotificationLease?> ClaimAsync(TimeSpan lease, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NotificationJobCodec.ValidateLease(lease);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var exhausted in _entries.Values.Where(entry => entry.FinishedAt is null &&
                entry.LeasedUntil <= now && (entry.Attempts >= _maxClaims || entry.ExpiresAt <= now)))
                exhausted.Finish(now, true);

            var next = _entries.Values.Where(entry => entry.FinishedAt is null && entry.Due <= now &&
                entry.LeasedUntil <= now && entry.Attempts < _maxClaims)
                .OrderByDescending(entry => entry.Priority).ThenBy(entry => entry.Due).FirstOrDefault();
            if (next is null)
                return ValueTask.FromResult<NotificationLease?>(null);
            var job = NotificationJobCodec.Decode(next.Payload) with { Due = next.Due };
            next.Token = Guid.NewGuid().ToString("N");
            next.LeasedUntil = now + lease;
            next.Attempts++;
            return ValueTask.FromResult<NotificationLease?>(new(next.Id, next.Token, job, next.Attempts));
        }
    }

    public ValueTask<bool> SettleAsync(NotificationLease lease, bool deadLetter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (!_entries.TryGetValue(lease.Id, out var entry) || entry.Token != lease.Token ||
                entry.FinishedAt is not null || entry.LeasedUntil <= now)
                return ValueTask.FromResult(false);
            if (!deadLetter && entry.Key is null)
                _entries.Remove(entry.Id);
            else
                entry.Finish(now, deadLetter);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult<IReadOnlyList<DeadLetter>>(_entries.Values
                .Where(entry => entry.Dead).Select(entry => new DeadLetter(entry.Id, entry.Attempts)).Take(256).ToArray());
    }

    public ValueTask<bool> RequeueDeadLetterAsync(string id, DateTimeOffset due, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            Prune(_clock.GetUtcNow());
            if (!_entries.TryGetValue(id, out var entry) || !entry.Dead || entry.ExpiresAt <= due ||
                entry.ExpiresAt <= _clock.GetUtcNow() ||
                _entries.Values.Count(item => item.FinishedAt is null) >= _capacity)
                return ValueTask.FromResult(false);
            entry.Requeue(due);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(Prune(_clock.GetUtcNow()));
    }

    private int Prune(DateTimeOffset now)
    {
        var expired = _entries.Values.Where(entry => entry.FinishedAt <= now - _retention).ToArray();
        foreach (var entry in expired)
            _entries.Remove(entry.Id);
        return expired.Length;
    }

    private sealed class Entry(string id, string? key, string payload, DateTimeOffset due, NotificationPriority priority,
        DateTimeOffset? expiresAt)
    {
        public string Id { get; } = id;
        public string? Key { get; } = key;
        public string Payload { get; private set; } = payload;
        public DateTimeOffset Due { get; private set; } = due;
        public NotificationPriority Priority { get; } = priority;
        public DateTimeOffset? ExpiresAt { get; } = expiresAt;
        public DateTimeOffset LeasedUntil { get; set; } = DateTimeOffset.MinValue;
        public string? Token { get; set; }
        public DateTimeOffset? FinishedAt { get; private set; }
        public int Attempts { get; set; }
        public bool Dead { get; private set; }

        public void Finish(DateTimeOffset now, bool dead)
        {
            FinishedAt = now;
            Dead = dead;
            if (!dead)
                Payload = "";
        }

        public void Requeue(DateTimeOffset due)
        {
            Due = due;
            Dead = false;
            FinishedAt = null;
            LeasedUntil = DateTimeOffset.MinValue;
            Token = null;
            Attempts = 0;
        }
    }
}

public sealed class NotificationWorker(SignalClient client, INotificationQueue queue)
{
    public async Task<bool> RunOnceAsync(TimeSpan lease, CancellationToken cancellationToken = default)
    {
        if (await queue.ClaimAsync(lease, cancellationToken).ConfigureAwait(false) is not { } claimed)
            return false;
        var job = claimed.Job;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(lease - TimeSpan.FromMilliseconds(250));
        IReadOnlyList<DeliveryResult> results;
        try
        {
            results = await client.SendAsync(job.Notification, job.Destinations, job.Fallback,
                cancellationToken: budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            results = [new("worker", DeliveryStatus.Unknown)];
        }
        var allSucceeded = job.Fallback ? results.Any(result => result.IsSuccess) ||
            results.All(result => result.Status == DeliveryStatus.Suppressed) :
            results.All(result => result.IsSuccess || result.Status == DeliveryStatus.Suppressed);
        if (!await queue.SettleAsync(claimed, !allSucceeded, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("The notification lease expired before settlement.");
        return true;
    }
}
