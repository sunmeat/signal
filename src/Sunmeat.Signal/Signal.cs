using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Sunmeat.Signal;

public enum NotificationPriority { Low, Normal, High, Critical }
public enum DeliveryStatus { DeliveredLocally, Accepted, Suppressed, Preview, Rejected, TransientFailure, Unknown }

public sealed record Attachment(string FileName, string MediaType, byte[] Content)
{
    public override string ToString() => nameof(Attachment);
}

public sealed record Notification(string Body)
{
    public string? Title { get; init; }
    public string Category { get; init; } = "transactional";
    public NotificationPriority Priority { get; init; } = NotificationPriority.Normal;
    public bool Html { get; init; }
    public IReadOnlyList<Attachment> Attachments { get; init; } = [];
    public override string ToString() => nameof(Notification);
}

public sealed record Recipient(string Id)
{
    public string? Address { get; init; }
    public string? Locale { get; init; }
    public bool MarketingAllowed { get; init; }
    public bool Suppressed { get; init; }
    public IReadOnlyList<string> BlockedChannels { get; init; } = [];
    public IReadOnlyList<string> BlockedCategories { get; init; } = [];
    public override string ToString() => nameof(Recipient);
}

public sealed record Destination(string Channel, Recipient Recipient)
{
    public override string ToString() => nameof(Destination);
}

public sealed record DeliveryResult(string Channel, DeliveryStatus Status, int Attempts = 1, TimeSpan? RetryAfter = null)
{
    [JsonIgnore]
    public bool IsSuccess => Status is DeliveryStatus.Accepted or DeliveryStatus.DeliveredLocally;
}

public sealed record AttachmentPreview(string FileName, string MediaType, int Bytes)
{
    public override string ToString() => nameof(AttachmentPreview);
}

public sealed record NotificationPreview(string Channel, DeliveryStatus Status, string? Title, string? Body,
    bool Html, IReadOnlyList<AttachmentPreview> Attachments)
{
    public override string ToString() => nameof(NotificationPreview);
}

public sealed record ChannelCapabilities(bool Html = false, bool Attachments = false, int MaximumBodyCharacters = 32_768);

public interface INotificationChannel
{
    string Name { get; }
    ChannelCapabilities Capabilities => new();
    /// <summary>Checks recipient syntax without transport or other side effects.</summary>
    bool CanDeliverTo(Recipient recipient) => true;
    ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken);
}

public delegate ValueTask<DeliveryResult> NotificationMiddleware(Notification notification, Recipient recipient,
    Func<CancellationToken, ValueTask<DeliveryResult>> next, CancellationToken cancellationToken);

public sealed class SignalOptions
{
    internal Dictionary<string, INotificationChannel> Channels { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, Destination[]> Routes { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, Func<Notification, Recipient, Notification>> Renderers { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    internal List<NotificationMiddleware> Middleware { get; } = [];
    public int AdditionalRetries { get; set; }
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
    public int RequestsPerChannelPerMinute { get; set; } = 60;
    public int MaximumConcurrencyPerChannel { get; set; } = 4;
    public Func<Notification, Destination, CancellationToken, ValueTask<bool>>? AuthorizeAsync { get; set; }

    public void AddChannel(INotificationChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        Channels.Add(channel.Name, channel);
    }

    public void UseConsole() => AddChannel(new ConsoleChannel());
    public void UseFile(string path) => AddChannel(new JsonLinesChannel(path));
    public void Route(string name, params Destination[] destinations) => Routes.Add(name, destinations.ToArray());
    public void Use(NotificationMiddleware middleware) => Middleware.Add(middleware);
    public void Render(string channel, Func<Notification, Recipient, Notification> render) => Renderers.Add(channel, render);
}

public static class Signal
{
    private static readonly SignalClient Local = Create(options => options.UseConsole());

    public static SignalClient Create(Action<SignalOptions> configure) => new(configure);
    public static Task<IReadOnlyList<DeliveryResult>> SendAsync(string body, CancellationToken cancellationToken = default) =>
        Local.Message(body).SendAsync(cancellationToken);
    public static MessageBuilder Message(string body) => Local.Message(body);
}

public sealed class SignalClient
{
    private static readonly Meter Meter = new("Sunmeat.Signal", "1.0.0");
    private static readonly Counter<long> Deliveries = Meter.CreateCounter<long>("signal.delivery.results");
    private readonly Dictionary<string, ChannelSlot> _channels;
    private readonly Dictionary<string, Destination[]> _routes;
    private readonly NotificationMiddleware[] _middleware;
    private readonly Dictionary<string, Func<Notification, Recipient, Notification>> _renderers;
    private readonly Func<Notification, Destination, CancellationToken, ValueTask<bool>>? _authorize;
    private readonly int _retries;
    private readonly TimeSpan _timeout;

    public SignalClient(Action<SignalOptions> configure)
    {
        var options = new SignalOptions();
        configure(options);
        if (options.MaximumConcurrencyPerChannel is < 1 or > 64 || options.AdditionalRetries is < 0 or > 5 || options.Timeout <= TimeSpan.Zero ||
            options.Timeout > TimeSpan.FromMinutes(2) || options.RequestsPerChannelPerMinute is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(configure));
        _channels = options.Channels.ToDictionary(item => item.Key,
            item => new ChannelSlot(item.Value, options.RequestsPerChannelPerMinute, options.MaximumConcurrencyPerChannel), StringComparer.OrdinalIgnoreCase);
        _routes = new(options.Routes, StringComparer.OrdinalIgnoreCase);
        _middleware = [.. options.Middleware];
        _renderers = new(options.Renderers, StringComparer.OrdinalIgnoreCase);
        _authorize = options.AuthorizeAsync;
        _retries = options.AdditionalRetries;
        _timeout = options.Timeout;
    }

    internal Destination[] LocalDestinations() => _channels.Values
        .Where(slot => slot.Channel is ConsoleChannel or JsonLinesChannel or InMemoryChannel)
        .Select(slot => new Destination(slot.Channel.Name, new Recipient("local"))).ToArray();

    public MessageBuilder Message(string body) => new(this, new Notification(body));
    internal Destination[] Route(string name) => _routes.TryGetValue(name, out var route)
        ? route : throw new ArgumentException("Unknown notification route.", nameof(name));

    public async Task<IReadOnlyList<DeliveryResult>> SendAsync(Notification message, IReadOnlyList<Destination> destinations,
        bool fallback = false, bool preview = false, CancellationToken cancellationToken = default)
    {
        Validate(message, destinations);
        var results = new List<DeliveryResult>(destinations.Count);
        foreach (var destination in destinations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await DeliverAsync(message, destination, preview, cancellationToken).ConfigureAwait(false);
            results.Add(result);
            Deliveries.Add(1, new KeyValuePair<string, object?>("status", result.Status.ToString()));
            if (fallback && (result.IsSuccess || result.Status is DeliveryStatus.Unknown or DeliveryStatus.Preview))
                break;
        }
        return results;
    }

    public async Task<IReadOnlyList<NotificationPreview>> PreviewDetailsAsync(Notification message,
        IReadOnlyList<Destination> destinations, CancellationToken cancellationToken = default)
    {
        Validate(message, destinations);
        var previews = new List<NotificationPreview>(destinations.Count);
        foreach (var destination in destinations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Notification? rendered = null;
            var result = await DeliverAsync(message, destination, true, cancellationToken, item => rendered = item)
                .ConfigureAwait(false);
            previews.Add(new(result.Channel, result.Status, rendered?.Title, rendered?.Body, rendered?.Html ?? false,
                rendered?.Attachments.Select(item => new AttachmentPreview(item.FileName, item.MediaType, item.Content.Length))
                    .ToArray() ?? []));
        }
        return previews;
    }

    internal static void Validate(Notification message, IReadOnlyList<Destination> destinations)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(destinations);
        if (message.Body is null || message.Body.Length > 32_768 || message.Title?.Length > 256 ||
            message.Category is null || message.Category.Length > 64 || !Enum.IsDefined(message.Priority) ||
            destinations.Count is < 1 or > 64 || message.Attachments.Count > 8 ||
            message.Attachments.Sum(item => (long)item.Content.Length) > 4 * 1024 * 1024)
            throw new ArgumentException("Notification limits were exceeded.");
        foreach (var attachment in message.Attachments)
        {
            if (string.IsNullOrWhiteSpace(attachment.FileName) || attachment.FileName.Length > 128 ||
                attachment.FileName.IndexOfAny(['/', '\\', '\r', '\n', '\0']) >= 0 || attachment.MediaType.Length > 128 ||
                attachment.MediaType.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new ArgumentException("Invalid attachment metadata.");
        }
        if (destinations.Any(item => string.IsNullOrWhiteSpace(item.Channel) || item.Channel.Length > 64 ||
            item.Recipient is null || string.IsNullOrWhiteSpace(item.Recipient.Id) ||
            item.Recipient.Id.Length > 128 || item.Recipient.Address?.Length > 512 ||
            item.Recipient.Locale?.Length > 32 || item.Recipient.BlockedCategories.Count > 64 ||
            item.Recipient.BlockedChannels.Count > 64 || item.Recipient.BlockedCategories.Any(value => value?.Length > 64) ||
            item.Recipient.BlockedChannels.Any(value => value?.Length > 64)))
            throw new ArgumentException("Invalid notification destination.");
    }

    private async ValueTask<DeliveryResult> DeliverAsync(Notification message, Destination destination,
        bool preview, CancellationToken token, Action<Notification>? capturePreview = null)
    {
        var channel = destination.Channel;
        var recipient = destination.Recipient;
        if (recipient.Suppressed ||
            (string.Equals(message.Category, "marketing", StringComparison.OrdinalIgnoreCase) && !recipient.MarketingAllowed) ||
            recipient.BlockedChannels.Contains(channel, StringComparer.OrdinalIgnoreCase) ||
            recipient.BlockedCategories.Contains(message.Category, StringComparer.OrdinalIgnoreCase))
            return new(channel, DeliveryStatus.Suppressed, 0);

        if (!_channels.TryGetValue(channel, out var slot))
            return new(channel, DeliveryStatus.Rejected, 0);
        try
        {
            if (!slot.Channel.CanDeliverTo(recipient))
                return new(channel, DeliveryStatus.Rejected, 0);
            if (!preview && _authorize is not null && !await _authorize(message, destination, token).ConfigureAwait(false))
                return new(channel, DeliveryStatus.Suppressed, 0);
            if (_renderers.TryGetValue(channel, out var renderer))
            {
                var rendered = renderer(message, recipient);
                message = rendered with { Category = message.Category, Priority = message.Priority };
                Validate(message, [destination]);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            return new(channel, DeliveryStatus.Rejected, 0);
        }

        var capabilities = slot.Channel.Capabilities;
        if (message.Body.Length > capabilities.MaximumBodyCharacters || message.Html && !capabilities.Html ||
            message.Attachments.Count > 0 && !capabilities.Attachments)
            return new(channel, DeliveryStatus.Rejected, 0);
        if (preview)
        {
            capturePreview?.Invoke(message);
            return new(channel, DeliveryStatus.Preview, 0);
        }

        for (var attempt = 1; ; attempt++)
        {
            if (!slot.InFlight.Wait(0))
                return new(channel, DeliveryStatus.TransientFailure, attempt - 1);
            DeliveryResult result;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(_timeout);
            try
            {
                if (!slot.TryAcquire())
                    return new(channel, DeliveryStatus.TransientFailure, attempt - 1);
                Func<CancellationToken, ValueTask<DeliveryResult>> next = ct => slot.Channel.SendAsync(message, recipient, ct);
                foreach (var middleware in _middleware.Reverse())
                {
                    var inner = next;
                    next = ct => middleware(message, recipient, inner, ct);
                }
                result = await next(deadline.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
            {
                result = new(channel, DeliveryStatus.Unknown);
            }
            finally
            {
                slot.InFlight.Release();
            }
            token.ThrowIfCancellationRequested();
            if (result.Status != DeliveryStatus.TransientFailure || attempt > _retries)
                return result with { Channel = channel, Attempts = attempt };
            var delay = result.RetryAfter ?? TimeSpan.FromMilliseconds(250 * (1 << (attempt - 1)));
            if (delay > TimeSpan.FromSeconds(30))
                return result with { Channel = channel, Attempts = attempt };
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);
        }
    }

    private sealed class ChannelSlot(INotificationChannel channel, int quota, int concurrency)
    {
        private readonly object _gate = new();
        private long _window = Stopwatch.GetTimestamp();
        private int _used;
        public INotificationChannel Channel { get; } = channel;
        public SemaphoreSlim InFlight { get; } = new(concurrency);

        public bool TryAcquire()
        {
            lock (_gate)
            {
                var now = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(_window, now) >= TimeSpan.FromMinutes(1))
                {
                    _window = now;
                    _used = 0;
                }
                if (_used >= quota)
                    return false;
                _used++;
                return true;
            }
        }
    }
}

public sealed class MessageBuilder
{
    private readonly SignalClient _client;
    private readonly List<Destination> _destinations = [];
    private Notification _message;

    internal MessageBuilder(SignalClient client, Notification message) => (_client, _message) = (client, message);
    public MessageBuilder Title(string value) { _message = _message with { Title = value }; return this; }
    public MessageBuilder Priority(NotificationPriority value) { _message = _message with { Priority = value }; return this; }
    public MessageBuilder Category(string value) { _message = _message with { Category = value }; return this; }
    public MessageBuilder To(string channel, Recipient recipient) { _destinations.Add(new(channel, recipient)); return this; }
    public MessageBuilder Route(string name) { _destinations.AddRange(_client.Route(name)); return this; }
    public MessageBuilder Email(string address) => To("email", new(address) { Address = address });
    public MessageBuilder Telegram(string chatId) => To("telegram", new(chatId) { Address = chatId });

    public Task<IReadOnlyList<DeliveryResult>> SendAsync(CancellationToken cancellationToken = default) =>
        SendAsync(fallback: false, cancellationToken);

    public Task<IReadOnlyList<DeliveryResult>> SendAsync(bool fallback, CancellationToken cancellationToken = default) =>
        _client.SendAsync(_message, Destinations(), fallback, cancellationToken: cancellationToken);

    public Task<IReadOnlyList<DeliveryResult>> PreviewAsync(CancellationToken cancellationToken = default) =>
        _client.SendAsync(_message, Destinations(), preview: true, cancellationToken: cancellationToken);

    public Task<IReadOnlyList<NotificationPreview>> PreviewDetailsAsync(CancellationToken cancellationToken = default) =>
        _client.PreviewDetailsAsync(_message, Destinations(), cancellationToken);

    public ValueTask<string> EnqueueAsync(INotificationQueue queue, DateTimeOffset? due = null,
        string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        queue.EnqueueAsync(new(_message, Destinations(), due ?? DateTimeOffset.UtcNow, idempotencyKey),
            cancellationToken);

    private Destination[] Destinations() => _destinations.Count == 0 ? _client.LocalDestinations() : [.. _destinations];
}

public sealed partial class NotificationTemplate
{
    private readonly string _english;
    private readonly string _ukrainian;
    private readonly bool _html;

    public NotificationTemplate(string english, string ukrainian, bool html = false) =>
        (_english, _ukrainian, _html) = (english, ukrainian, html);

    public Notification Render(IReadOnlyDictionary<string, string> values, string? locale = null)
    {
        var text = locale is not null && (locale.Equals("uk", StringComparison.OrdinalIgnoreCase) ||
            locale.StartsWith("uk-", StringComparison.OrdinalIgnoreCase)) ? _ukrainian : _english;
        if (text.Length > 32_768)
            throw new ArgumentException("The template exceeds the body limit.");
        var length = text.Length;
        var body = Placeholder().Replace(text, match =>
        {
            if (!values.TryGetValue(match.Groups[1].Value, out var value))
                throw new ArgumentException("A required template value is missing.");
            if (value.Length > 32_768)
                throw new ArgumentException("A template value exceeds the body limit.");
            var encoded = _html ? WebUtility.HtmlEncode(value) : value;
            length += encoded.Length - match.Length;
            if (length > 32_768)
                throw new ArgumentException("The rendered template exceeds the body limit.");
            return encoded;
        });
        return new(body) { Html = _html };
    }

    [GeneratedRegex(@"\{\{([A-Za-z0-9_]{1,64})\}\}")]
    private static partial Regex Placeholder();
}
