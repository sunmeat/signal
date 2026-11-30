using Microsoft.Data.Sqlite;

namespace Sunmeat.Signal.Persistence.Sqlite;

public sealed class SqliteNotificationQueue : INotificationQueue
{
    private readonly string _connection;
    private readonly int _capacity;
    private readonly int _maximumClaims;
    private readonly TimeProvider _clock;

    public SqliteNotificationQueue(string path, int capacity = 128, int maximumClaims = 3, TimeProvider? clock = null)
    {
        if (capacity is < 1 or > 10_000 || maximumClaims is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _maximumClaims = maximumClaims;
        _clock = clock ?? TimeProvider.System;
        _connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS signal_jobs(
                id TEXT PRIMARY KEY, idem TEXT UNIQUE, body TEXT NOT NULL, due INTEGER NOT NULL,
                priority INTEGER NOT NULL, tries INTEGER NOT NULL DEFAULT 0, until INTEGER NOT NULL DEFAULT 0,
                token TEXT, finished INTEGER, dead INTEGER NOT NULL DEFAULT 0, expires INTEGER
            );
            CREATE INDEX IF NOT EXISTS signal_pending ON signal_jobs(finished, priority DESC, due, until);
            """;
        command.ExecuteNonQuery();
    }

    public ValueTask<string> EnqueueAsync(NotificationJob job, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = NotificationJobCodec.Encode(job);
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM signal_jobs WHERE finished <= $threshold";
        command.Parameters.AddWithValue("$threshold", _clock.GetUtcNow().AddDays(-7).ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        if (job.IdempotencyKey is not null)
        {
            command.CommandText = "SELECT id FROM signal_jobs WHERE idem = $key";
            command.Parameters.AddWithValue("$key", job.IdempotencyKey);
            if (command.ExecuteScalar() is string existing)
            {
                transaction.Commit();
                return ValueTask.FromResult(existing);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        command.CommandText = """
            INSERT INTO signal_jobs(id,idem,body,due,priority,expires)
            SELECT $id,$idem,$body,$due,$priority,$expires WHERE
                (SELECT count(*) FROM signal_jobs WHERE finished IS NULL) < $capacity AND
                (SELECT count(*) FROM signal_jobs) < $history;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$idem", (object?)job.IdempotencyKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$body", payload);
        command.Parameters.AddWithValue("$due", job.Due.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$priority", (int)job.Notification.Priority);
        command.Parameters.AddWithValue("$expires", (object?)job.ExpiresAt?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$capacity", _capacity);
        command.Parameters.AddWithValue("$history", _capacity * 4);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The notification queue is full.");
        transaction.Commit();
        return ValueTask.FromResult(id);
    }

    public ValueTask<NotificationLease?> ClaimAsync(TimeSpan lease, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NotificationJobCodec.ValidateLease(lease);
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        var now = _clock.GetUtcNow();
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$maximum", _maximumClaims);
        command.CommandText = """
            UPDATE signal_jobs SET finished=$now, dead=1, token=NULL
            WHERE finished IS NULL AND until <= $now AND (tries >= $maximum OR expires <= $now);
            """;
        command.ExecuteNonQuery();
        command.CommandText = """
            UPDATE signal_jobs SET until=$until, token=$token, tries=tries+1
            WHERE id=(SELECT id FROM signal_jobs WHERE finished IS NULL AND due <= $now
               AND until <= $now AND tries < $maximum ORDER BY priority DESC, due, rowid LIMIT 1)
            RETURNING id, body, tries, due;
            """;
        var token = Guid.NewGuid().ToString("N");
        command.Parameters.AddWithValue("$until", (now + lease).ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$token", token);
        NotificationLease? result;
        using (var row = command.ExecuteReader())
            result = row.Read() ? new(row.GetString(0), token, NotificationJobCodec.Decode(row.GetString(1)) with
            { Due = DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(3)) }, row.GetInt32(2)) : null;
        transaction.Commit();
        return ValueTask.FromResult(result);
    }

    public ValueTask<bool> SettleAsync(NotificationLease lease, bool deadLetter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            UPDATE signal_jobs SET finished=$now, dead=$dead, body=CASE WHEN $dead=1 THEN body ELSE '' END, token=NULL
            WHERE id=$id AND token=$token AND finished IS NULL AND until > $now;
            """;
        command.Parameters.AddWithValue("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$dead", deadLetter ? 1 : 0);
        command.Parameters.AddWithValue("$id", lease.Id);
        command.Parameters.AddWithValue("$token", lease.Token);
        if (!deadLetter)
        {
            var update = command.CommandText;
            command.CommandText = """
                DELETE FROM signal_jobs
                WHERE id=$id AND token=$token AND finished IS NULL AND until > $now AND idem IS NULL;
                """;
            if (command.ExecuteNonQuery() == 1)
                return ValueTask.FromResult(true);
            command.CommandText = update;
        }
        return ValueTask.FromResult(command.ExecuteNonQuery() == 1);
    }

    public ValueTask<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id, tries FROM signal_jobs WHERE dead=1 ORDER BY finished DESC LIMIT 256;";
        using var row = command.ExecuteReader();
        var result = new List<DeadLetter>();
        while (row.Read())
            result.Add(new(row.GetString(0), row.GetInt32(1)));
        return ValueTask.FromResult<IReadOnlyList<DeadLetter>>(result);
    }

    public ValueTask<bool> RequeueDeadLetterAsync(string id, DateTimeOffset due, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            UPDATE signal_jobs SET dead=0, finished=NULL, due=$due, tries=0, until=0, token=NULL
            WHERE id=$id AND dead=1 AND finished > $threshold
                AND (expires IS NULL OR (expires > $due AND expires > $now))
                AND (SELECT count(*) FROM signal_jobs WHERE finished IS NULL) < $capacity;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$due", due.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$threshold", _clock.GetUtcNow().AddDays(-7).ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$capacity", _capacity);
        return ValueTask.FromResult(command.ExecuteNonQuery() == 1);
    }

    public ValueTask<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM signal_jobs WHERE finished <= $threshold";
        command.Parameters.AddWithValue("$threshold", _clock.GetUtcNow().AddDays(-7).ToUnixTimeMilliseconds());
        return ValueTask.FromResult(command.ExecuteNonQuery());
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        try
        {
            db.Open();
            using var settings = db.CreateCommand();
            settings.CommandText = "PRAGMA synchronous=FULL;";
            settings.ExecuteNonQuery();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}
