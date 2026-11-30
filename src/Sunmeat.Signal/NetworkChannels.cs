using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Sunmeat.Signal;

public sealed class SmtpChannel : INotificationChannel
{
    private readonly string _host;
    private readonly MailAddress _from;
    private readonly NetworkCredential _credential;
    private readonly int _port;

    public SmtpChannel(string host, string from, NetworkCredential credential, int port = 587)
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || port is < 1 or > 65535)
            throw new ArgumentException("Invalid SMTP endpoint.");
        _host = host;
        _from = new(from);
        _credential = new(credential.UserName, credential.Password, credential.Domain);
        _port = port;
    }

    public string Name => "email";
    public ChannelCapabilities Capabilities => new(Html: true, Attachments: true);
    public bool CanDeliverTo(Recipient recipient) => MailAddress.TryCreate(recipient.Address, out _);

    public async ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken)
    {
        if (!MailAddress.TryCreate(recipient.Address, out var address))
            return new(Name, DeliveryStatus.Rejected);
        using var message = new MailMessage(_from, address)
        {
            Subject = notification.Title ?? "",
            Body = notification.Body,
            IsBodyHtml = notification.Html,
            Priority = notification.Priority >= NotificationPriority.High ? MailPriority.High : MailPriority.Normal
        };
        foreach (var attachment in notification.Attachments)
        {
            var content = new MemoryStream(attachment.Content, writable: false);
            try
            {
                message.Attachments.Add(new System.Net.Mail.Attachment(content, attachment.FileName, attachment.MediaType));
            }
            catch
            {
                content.Dispose();
                throw;
            }
        }
        using var smtp = new SmtpClient(_host, _port) { EnableSsl = true, Credentials = _credential };
        await smtp.SendMailAsync(message, cancellationToken).ConfigureAwait(false);
        return new(Name, DeliveryStatus.Accepted);
    }
}

public sealed partial class HttpNotificationChannel : INotificationChannel, IDisposable
{
    private readonly HttpMessageInvoker _http;
    private readonly Uri _endpoint;
    private readonly byte[]? _signingKey;

    internal HttpNotificationChannel(string name, Uri endpoint, string expectedHost, byte[]? signingKey = null,
        HttpMessageInvoker? transport = null)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != "https" ||
            !string.Equals(endpoint.IdnHost, expectedHost, StringComparison.OrdinalIgnoreCase) ||
            endpoint.HostNameType != UriHostNameType.Dns || endpoint.Port != 443 ||
            endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("An approved HTTPS provider URL on port 443 is required.", nameof(endpoint));
        if (signingKey is not null && signingKey.Length < 32)
            throw new ArgumentException("A webhook signing key must contain at least 32 bytes.", nameof(signingKey));

        Name = name;
        _endpoint = endpoint;
        _signingKey = signingKey?.ToArray();
        _http = transport ?? new HttpMessageInvoker(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxResponseHeadersLength = 32,
            MaxConnectionsPerServer = 8,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectPublicAsync
        });
    }

    public string Name { get; }

    public ChannelCapabilities Capabilities => new(MaximumBodyCharacters: Name switch
    {
        "discord" => 1600,
        "telegram" => 3600,
        _ => 32_000
    });

    public bool CanDeliverTo(Recipient recipient) =>
        Name != "telegram" || recipient.Address is not null && ChatId().IsMatch(recipient.Address);

    public static HttpNotificationChannel Telegram(string botToken)
    {
        if (botToken is null || !BotToken().IsMatch(botToken))
            throw new ArgumentException("Invalid Telegram bot token.", nameof(botToken));
        return new("telegram", new Uri("https://api.telegram.org/bot" + botToken + "/sendMessage"), "api.telegram.org");
    }

    public static HttpNotificationChannel Discord(Uri webhook) =>
        ForProvider("discord", webhook, "discord.com", "/api/webhooks/");

    public static HttpNotificationChannel Slack(Uri webhook) =>
        ForProvider("slack", webhook, "hooks.slack.com", "/services/");

    private static HttpNotificationChannel ForProvider(string name, Uri endpoint, string host, string pathPrefix)
    {
        if (!endpoint.IsAbsoluteUri || !endpoint.AbsolutePath.StartsWith(pathPrefix, StringComparison.Ordinal))
            throw new ArgumentException("Invalid provider webhook path.", nameof(endpoint));
        return new(name, endpoint, host);
    }
    public static HttpNotificationChannel Webhook(Uri endpoint, string allowedHost, byte[]? signingKey = null) =>
        new("webhook", endpoint, allowedHost, signingKey);

    public async ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken)
    {
        var text = notification.Title is null ? notification.Body : notification.Title + "\n" + notification.Body;
        if (!CanDeliverTo(recipient))
            return new(Name, DeliveryStatus.Rejected);
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Content = Name switch
        {
            "telegram" => JsonContent.Create(new { chat_id = recipient.Address, text }),
            "discord" => JsonContent.Create(new { content = text, allowed_mentions = new { parse = Array.Empty<string>() } }),
            "slack" => JsonContent.Create(new
            {
                text = text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                    .Replace(">", "&gt;", StringComparison.Ordinal),
                mrkdwn = false
            }),
            _ => JsonContent.Create(new { notification.Title, notification.Body, notification.Category, notification.Priority })
        };

        if (_signingKey is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _signingKey);
            hmac.AppendData(System.Text.Encoding.ASCII.GetBytes(timestamp + "."));
            hmac.AppendData(bytes);
            request.Headers.Add("X-Signal-Timestamp", timestamp);
            request.Headers.Add("X-Signal-Signature", Convert.ToHexString(hmac.GetHashAndReset()));
        }

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return new(Name, DeliveryStatus.Accepted);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
            return new(Name, DeliveryStatus.TransientFailure, RetryAfter: delay);
        }
        // A server or transport failure does not establish whether a POST had side effects.
        return new(Name, (int)response.StatusCode is >= 400 and < 500
            ? DeliveryStatus.Rejected : DeliveryStatus.Unknown);
    }

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, token)
            .ConfigureAwait(false);
        foreach (var address in addresses.Where(IsPublicIPv4).Take(8))
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (!token.IsCancellationRequested)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new HttpRequestException("The provider connection could not be established.");
    }

    internal static bool IsPublicIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        var octets = address.GetAddressBytes();
        var (a, b, c) = (octets[0], octets[1], octets[2]);
        return a is > 0 and < 224 and not (10 or 127) &&
            !(a == 100 && b is >= 64 and <= 127) && !(a == 169 && b == 254) &&
            !(a == 172 && b is >= 16 and <= 31) && !(a == 192 && (b is 0 or 168 || b == 88 && c == 99)) &&
            !(a == 198 && (b is 18 or 19 || b == 51 && c == 100)) && !(a == 203 && b == 0 && c == 113);
    }

    public void Dispose()
    {
        _http.Dispose();
        if (_signingKey is not null)
            CryptographicOperations.ZeroMemory(_signingKey);
    }

    [GeneratedRegex(@"\A[0-9]{1,24}:[A-Za-z0-9_-]{20,120}\z")]
    private static partial Regex BotToken();

    [GeneratedRegex(@"\A(?:-?[0-9]{1,24}|@[A-Za-z0-9_]{5,32})\z")]
    private static partial Regex ChatId();
}
