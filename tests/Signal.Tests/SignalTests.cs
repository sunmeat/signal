using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sunmeat.Signal.Extensions.DependencyInjection;
using Sunmeat.Signal;
using Sunmeat.Signal.Persistence.Sqlite;
using Xunit;

namespace Sunmeat.Signal.Tests;

public sealed class SignalTests
{
    private static readonly Destination Local = new("memory", new("local"));

    [Fact]
    public async Task PreviewDoesNotInvokeAnyProviderOrAuthorizationHook()
    {
        var channel = new InMemoryChannel();
        var client = Signal.Create(options =>
        {
            options.AddChannel(channel);
            options.AuthorizeAsync = (_, _, _) => throw new InvalidOperationException();
        });
        var result = await client.Message("draft").PreviewAsync();
        Assert.Equal(DeliveryStatus.Preview, Assert.Single(result).Status);
        Assert.Empty(channel.Snapshot());
    }

    [Fact]
    public async Task ConsentIsAppliedToEveryFallbackDestination()
    {
        var calls = 0;
        var channel = new Fake("test", (_, _, _) =>
        {
            calls++;
            return new("test", DeliveryStatus.Accepted);
        });
        var client = Signal.Create(options => options.AddChannel(channel));
        var result = await client.Message("offer").Category("marketing")
            .To("test", new("one") { Address = "synthetic-one" })
            .To("test", new("two") { MarketingAllowed = true, Suppressed = true })
            .To("test", new("three") { MarketingAllowed = true })
            .To("test", new("four") { MarketingAllowed = true }).SendAsync(fallback: true);
        Assert.Equal(new[] { DeliveryStatus.Suppressed, DeliveryStatus.Suppressed, DeliveryStatus.Accepted },
            result.Select(item => item.Status).ToArray());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RoutingAndRenderingUseRecipientLocale()
    {
        var channel = new InMemoryChannel();
        var template = new NotificationTemplate("Hello {{name}}", "Вітаю {{name}}");
        var client = Signal.Create(options =>
        {
            options.AddChannel(channel);
            options.Route("support", new Destination("memory", new("one") { Locale = "uk-UA" }));
            options.Render("memory", (_, recipient) => template.Render(new Dictionary<string, string>
            {
                ["name"] = "Олено"
            }, recipient.Locale));
        });
        Assert.True(Assert.Single(await client.Message("template").Route("support").SendAsync()).IsSuccess);
        Assert.Equal("Вітаю Олено", Assert.Single(channel.Snapshot()).Message.Body);
    }

    [Fact]
    public void HtmlTemplateEscapesSubstitutions()
    {
        var template = new NotificationTemplate("<p>{{name}}</p>", "<p>{{name}}</p>", html: true);
        var message = template.Render(new Dictionary<string, string> { ["name"] = "<strong>test</strong>" });
        Assert.Equal("<p>&lt;strong&gt;test&lt;/strong&gt;</p>", message.Body);
        Assert.True(message.Html);
    }

    [Fact]
    public async Task UncertainResultsDoNotRetryOrTriggerFallback()
    {
        var memory = new InMemoryChannel();
        var calls = 0;
        var client = Signal.Create(options =>
        {
            options.AdditionalRetries = 3;
            options.AddChannel(memory);
            options.AddChannel(new Fake("test", (_, _, _) =>
            {
                calls++;
                throw new HttpRequestException("synthetic request failure");
            }));
        });
        var results = await client.Message("notification").To("test", new("first"))
            .To("memory", new("fallback")).SendAsync(fallback: true);
        Assert.Equal(DeliveryStatus.Unknown, Assert.Single(results).Status);
        Assert.Equal(1, calls);
        Assert.Empty(memory.Snapshot());
    }

    [Fact]
    public async Task ExplicitTransientFailureCanRetryWithinQuota()
    {
        var attempts = 0;
        var client = Signal.Create(options =>
        {
            options.AdditionalRetries = 1;
            options.RequestsPerChannelPerMinute = 2;
            options.AddChannel(new Fake("test", (_, _, _) => ++attempts == 1
                ? new("test", DeliveryStatus.TransientFailure, RetryAfter: TimeSpan.Zero)
                : new("test", DeliveryStatus.Accepted)));
        });
        var delivery = Assert.Single(await client.Message("one").To("test", new("local")).SendAsync());
        Assert.Equal(2, delivery.Attempts);
        Assert.Equal(DeliveryStatus.Accepted, delivery.Status);
        var rejected = Assert.Single(await client.Message("two").To("test", new("local")).SendAsync());
        Assert.Equal(DeliveryStatus.TransientFailure, rejected.Status);
        Assert.Equal(0, rejected.Attempts);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task JsonLinesDoesNotRecordAddressesOrRecipientIds()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "out.jsonl");
            var client = Signal.Create(options => options.UseFile(path));
            var result = await client.Message("test\nline").To("file",
                new("recipient-id") { Address = "synthetic-address" }).SendAsync();
            Assert.True(Assert.Single(result).IsSuccess);
            var row = Assert.Single(await File.ReadAllLinesAsync(path));
            using var content = JsonDocument.Parse(row);
            Assert.Equal("test\nline", content.RootElement.GetProperty("Body").GetString());
            Assert.DoesNotContain("synthetic-address", row);
            Assert.DoesNotContain("recipient-id", row);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("100.64.1.2")]
    public void NetworkPolicyRejectsNonPublicAddresses(string address) =>
        Assert.False(HttpNotificationChannel.IsPublicIPv4(IPAddress.Parse(address)));

    [Fact]
    public async Task WebhookSendsAuthenticatedPayloadAndReportsProviderAcceptance()
    {
        var key = new byte[32];
        using var channel = new HttpNotificationChannel("webhook", new Uri("https://example.test/hook"),
            "example.test", key, new HttpMessageInvoker(new FakeHttp(async request =>
            {
                var body = await request.Content!.ReadAsByteArrayAsync();
                var timestamp = request.Headers.GetValues("X-Signal-Timestamp").Single();
                var signed = Encoding.ASCII.GetBytes(timestamp + ".").Concat(body).ToArray();
                Assert.Equal(Convert.ToHexString(HMACSHA256.HashData(key, signed)),
                    request.Headers.GetValues("X-Signal-Signature").Single());
                Assert.DoesNotContain("synthetic-recipient", Encoding.UTF8.GetString(body));
                return new(HttpStatusCode.Accepted);
            })));
        var result = await channel.SendAsync(new("hello"), new("synthetic-recipient"), default);
        Assert.Equal(DeliveryStatus.Accepted, result.Status);
        Assert.Throws<ArgumentException>(() => HttpNotificationChannel.Webhook(new Uri("https://localhost/"), "example.test"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuesScheduleDeduplicateRecoverLeaseAndReplayDeadLetter(bool sqlite)
    {
        var folder = Directory.CreateTempSubdirectory();
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var path = Path.Combine(folder.FullName, "queue.sqlite");
        INotificationQueue queue = sqlite ? new SqliteNotificationQueue(path, clock: clock) :
            new InMemoryNotificationQueue(clock: clock);
        try
        {
            var due = clock.GetUtcNow().AddMinutes(15);
            var job = new NotificationJob(new("scheduled"), [Local], due, "job-42");
            var id = await queue.EnqueueAsync(job);
            Assert.Equal(id, await queue.EnqueueAsync(job));
            Assert.Null(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            clock.Advance(TimeSpan.FromMinutes(15));
            var first = Assert.IsType<NotificationLease>(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            Assert.Equal(id, first.Id);
            if (sqlite)
                queue = new SqliteNotificationQueue(path, clock: clock);
            Assert.Null(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            clock.Advance(TimeSpan.FromMinutes(2));
            var recovered = Assert.IsType<NotificationLease>(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            Assert.Equal(2, recovered.Attempts);
            Assert.NotEqual(first.Token, recovered.Token);
            Assert.False(await queue.SettleAsync(first, deadLetter: false));
            Assert.True(await queue.SettleAsync(recovered, deadLetter: true));
            Assert.Equal(id, Assert.Single(await queue.ListDeadLettersAsync()).Id);
            Assert.True(await queue.RequeueDeadLetterAsync(id, clock.GetUtcNow()));
            var replay = Assert.IsType<NotificationLease>(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            Assert.Equal("scheduled", replay.Job.Notification.Body);
            Assert.True(await queue.SettleAsync(replay, deadLetter: false));
            Assert.Empty(await queue.ListDeadLettersAsync());
            Assert.Equal(id, await queue.EnqueueAsync(job));
            clock.Advance(TimeSpan.FromDays(8));
            Assert.Equal(1, await queue.PruneExpiredAsync());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task QueueWorkerDeliversLocally()
    {
        var queue = new InMemoryNotificationQueue();
        var channel = new InMemoryChannel();
        var client = Signal.Create(options => options.AddChannel(channel));
        await client.Message("queued").EnqueueAsync(queue);
        Assert.True(await new NotificationWorker(client, queue).RunOnceAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal("queued", Assert.Single(channel.Snapshot()).Message.Body);
        Assert.Null(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task SqliteClaimsAreAtomicAcrossConnections()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "concurrent.sqlite");
            var producer = new SqliteNotificationQueue(path);
            var consumer = new SqliteNotificationQueue(path);
            await producer.EnqueueAsync(new(new("queued"), [Local], DateTimeOffset.UtcNow));
            var claims = await Task.WhenAll(
                Task.Run(async () => await producer.ClaimAsync(TimeSpan.FromMinutes(1))),
                Task.Run(async () => await consumer.ClaimAsync(TimeSpan.FromMinutes(1))));
            Assert.Single(claims.OfType<NotificationLease>());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredJobsCannotBeClaimedOrRequeued(bool sqlite)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var clock = new TestClock(DateTimeOffset.UtcNow);
            INotificationQueue queue = sqlite ? new SqliteNotificationQueue(Path.Combine(folder.FullName, "expiry.sqlite"), clock: clock) :
                new InMemoryNotificationQueue(clock: clock);
            var due = clock.GetUtcNow();
            var id = await queue.EnqueueAsync(new(new("expired"), [Local], due, ExpiresAt: due.AddMinutes(1)));
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Null(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
            Assert.Equal(id, Assert.Single(await queue.ListDeadLettersAsync()).Id);
            Assert.False(await queue.RequeueDeadLetterAsync(id, clock.GetUtcNow()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnkeyedSuccessesDoNotConsumeDeduplicationHistory(bool sqlite)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            INotificationQueue queue = sqlite ? new SqliteNotificationQueue(Path.Combine(folder.FullName, "history.sqlite"), capacity: 1) :
                new InMemoryNotificationQueue(capacity: 1);
            for (var i = 0; i < 6; i++)
            {
                await queue.EnqueueAsync(new(new("one-off"), [Local], DateTimeOffset.UtcNow));
                var lease = Assert.IsType<NotificationLease>(await queue.ClaimAsync(TimeSpan.FromMinutes(1)));
                Assert.True(await queue.SettleAsync(lease, deadLetter: false));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void DependencyInjectionRegistersOneSingleton()
    {
        var services = new ServiceCollection();
        services.AddSignal(options => options.UseConsole());
        services.AddSignal(_ => throw new InvalidOperationException());
        var service = Assert.Single(services);
        Assert.Equal(ServiceLifetime.Singleton, service.Lifetime);
        Assert.Equal(typeof(SignalClient), service.ServiceType);
    }

    [Fact]
    public async Task DetailedPreviewReturnsRenderedContentWithoutExposingRecipientOrSending()
    {
        var client = Signal.Create(options =>
        {
            options.AddChannel(new PreviewOnlyChannel());
            options.Render("preview-email", (message, _) => message with { Body = "<p>Rendered</p>", Html = true });
            options.AuthorizeAsync = (_, _, _) => throw new InvalidOperationException("Preview called authorization.");
        });
        var preview = Assert.Single(await client.PreviewDetailsAsync(new("source")
        {
            Attachments = [new("document.txt", "text/plain", [1, 2])]
        }, [new("preview-email", new("private-recipient") { Address = "private@example.test" })]));

        Assert.Equal(DeliveryStatus.Preview, preview.Status);
        Assert.Equal("<p>Rendered</p>", preview.Body);
        Assert.Equal(new AttachmentPreview("document.txt", "text/plain", 2), Assert.Single(preview.Attachments));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(preview));
        Assert.DoesNotContain("Rendered", preview.ToString());
    }

    [Fact]
    public async Task TelegramPreviewRejectsInvalidChatIdentifiersBeforeSending()
    {
        using var channel = HttpNotificationChannel.Telegram("123456:synthetic_token_for_unit_tests");
        var client = Signal.Create(options => options.AddChannel(channel));

        var invalid = Assert.Single(await client.Message("draft").Telegram("not-a-chat-id").PreviewDetailsAsync());
        var valid = Assert.Single(await client.Message("draft").Telegram("-123456").PreviewDetailsAsync());

        Assert.Equal(DeliveryStatus.Rejected, invalid.Status);
        Assert.Null(invalid.Body);
        Assert.Equal(DeliveryStatus.Preview, valid.Status);
    }

    [Fact]
    public void HtmlReportShowsRetriesAndAcceptanceWithoutEchoingChannelLabels()
    {
        var report = DeliveryReport.RenderHtml([new("<opaque-secret>", DeliveryStatus.Accepted, 3)], "uk-UA");
        Assert.Contains("Повторні спроби 2", report);
        Assert.Contains("Прийнято провайдером</th><td>1", report);
        Assert.DoesNotContain("opaque-secret", report);
    }

    [Fact]
    public async Task HostedWorkerUsesScopedQueueAndHandlesShutdown()
    {
        var queue = new InMemoryNotificationQueue();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddSignal(options => options.AddChannel(new Fake("test", (_, _, _) =>
        {
            delivered.TrySetResult();
            return new("test", DeliveryStatus.DeliveredLocally);
        })));
        services.AddScoped<INotificationQueue>(_ => queue);
        services.AddSignalWorker(new SignalWorkerOptions { PollInterval = TimeSpan.FromMilliseconds(50) });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await queue.EnqueueAsync(new(new("scheduled"), [new("test", new("local"))], DateTimeOffset.UtcNow));
        var worker = provider.GetRequiredService<IHostedService>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(deadline.Token);
        try
        {
            await delivered.Task.WaitAsync(deadline.Token);
        }
        finally
        {
            await worker.StopAsync(deadline.Token);
        }
    }

    private sealed class PreviewOnlyChannel : INotificationChannel
    {
        public string Name => "preview-email";
        public ChannelCapabilities Capabilities => new(Html: true, Attachments: true);
        public ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Preview invoked the provider.");
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class Fake(string name, Func<Notification, Recipient, CancellationToken, DeliveryResult> send)
        : INotificationChannel
    {
        public string Name => name;
        public ValueTask<DeliveryResult> SendAsync(Notification notification, Recipient recipient, CancellationToken cancellationToken) =>
            ValueTask.FromResult(send(notification, recipient, cancellationToken));
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
