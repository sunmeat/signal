using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Sunmeat.Signal;

public sealed class ConsoleChannel : INotificationChannel
{
    public string Name => "console";

    public async ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken)
    {
        // Strip terminal controls from the local display, including escape sequences.
        var value = string.Concat((notification.Title is null ? notification.Body : notification.Title + ": " + notification.Body)
            .Where(character => !char.IsControl(character) || character == '\n'));
        await Console.Out.WriteLineAsync(value.AsMemory(), cancellationToken).ConfigureAwait(false);
        return new(Name, DeliveryStatus.DeliveredLocally);
    }
}

public sealed class JsonLinesChannel : INotificationChannel
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly long _maxFileBytes;

    public JsonLinesChannel(string path, long maxFileBytes = 16 * 1024 * 1024)
    {
        if (maxFileBytes is < 1 or > 1024L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        _path = Path.GetFullPath(path);
        _maxFileBytes = maxFileBytes;
    }

    public string Name => "file";

    public async ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken)
    {
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            notification.Title,
            notification.Body,
            notification.Priority,
            notification.Category,
            At = DateTimeOffset.UtcNow
        }) + "\n");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.Append,
                Access = FileAccess.Write,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(_path, options);
            if (file.Length > _maxFileBytes - line.Length)
                return new(Name, DeliveryStatus.Rejected);
            await file.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            return new(Name, DeliveryStatus.DeliveredLocally);
        }
        finally
        {
            _gate.Release();
        }
    }
}

public sealed class InMemoryChannel : INotificationChannel
{
    private readonly ConcurrentQueue<(Notification Message, Recipient Recipient)> _items = new();
    private readonly int _capacity;
    private int _count;

    public InMemoryChannel(int capacity = 128)
    {
        if (capacity is < 1 or > 10000)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public string Name => "memory";

    public (Notification Message, Recipient Recipient)[] Snapshot() => _items.ToArray();

    public ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _count) > _capacity)
        {
            Interlocked.Decrement(ref _count);
            return ValueTask.FromResult(new DeliveryResult(Name, DeliveryStatus.Rejected));
        }
        _items.Enqueue((notification, recipient));
        return ValueTask.FromResult(new DeliveryResult(Name, DeliveryStatus.DeliveredLocally));
    }
}
