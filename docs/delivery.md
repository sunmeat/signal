# Delivery and security

Signal uses the console when called as `Signal.SendAsync`. Configure a
separate client using `Signal.Create` before enabling network delivery.
Add `SmtpChannel` for authenticated STARTTLS email or use
`HttpNotificationChannel.Telegram`, `Discord`, `Slack`, and `Webhook`.
Supply provider credentials from configuration or a secret store. Signal does
not include credentials in standard delivery results or metric dimensions.
Apply redaction to any independent network tracing and application middleware.
Own and dispose configured disposable channels at application shutdown.

The core package supports .NET 8–11. Install
`Sunmeat.Signal.Persistence.Sqlite` for the persistent queue and
`Sunmeat.Signal.Extensions.DependencyInjection` for `services.AddSignal`.
DI registers a singleton `SignalClient`. `AddSignalWorker` starts a hosted
queue poller that resolves the client and queue in a fresh DI scope per poll. Keep scoped services outside its
configuration and middleware closures.

## Routing and content

`MessageBuilder.To` and `Route` select recipients. The client checks recipient
suppression, blocked categories and channels, and explicit marketing opt-in
for every destination. Use `SignalOptions.AuthorizeAsync` to apply current
consent and recipient policy when sending queued jobs. Queued recipient
preferences are snapshots.

`SignalOptions.Render` registers a channel-specific renderer. Keep renderers
side-effect-free because preview may call them. `NotificationTemplate` picks
English or Ukrainian by locale and substitutes named variables. Its HTML mode
encodes variable values suitable for HTML text nodes. Trusted templates should
keep variables out of URLs, scripts, style rules and raw markup. The SMTP
channel accepts HTML and attachments. Other channels reject unsupported
formats. Preview checks routing, built-in preferences, capabilities, and channel-specific
address syntax. It skips transport and the external authorization hook. `PreviewDetailsAsync`
adds rendered content and attachment metadata for eligible channels. It
omits recipients and attachment bytes. Treat rendered content as sensitive.

## Results and retry policy

- `DeliveredLocally` means the configured local operation completed.
- `Accepted` means SMTP or the HTTP provider accepted the request. Final
  recipient delivery and read receipts require additional provider capabilities.
- `Suppressed` means policy blocked a destination.
- `Rejected` represents a known refusal or unsupported configuration.
- `TransientFailure` represents a retryable result without known acceptance,
  such as HTTP 429 or local rate or concurrency exhaustion.
- `Unknown` represents ambiguous results such as a timeout or transport failure.

Delivery is sequential per message. Sequential fallback stops on acceptance
or an ambiguous result. Each channel has a per-client fixed-window rate limit
and a concurrent-send limit. Automatic retries are opt-in, capped at five
additional attempts, and restricted to provider-marked transient failures.
HTTP adapters recognize 429 and respect `Retry-After` up to 30 seconds. A
greater delay returns the result to the caller. Custom transports and
middleware must honor cancellation.

## Scheduling and persistence

Both queues support bounded capacity, priority, a due time, optional expiry,
idempotency keys, claim leases, and dead letters. Use `NotificationWorker`
from an application timer or hosted service to process ready jobs. Choose a
lease longer than the expected total delivery time. Configure a current
authorization callback to re-check consent before replay.

SQLite uses WAL, full synchronization and transactions on a local disk.
Workers can reclaim an expired lease after a restart. Tokens prevent a worker
with a stale lease from settling a newer claim. An interrupted worker may
already have sent the notification. A replay after a crash can therefore
cause duplicate sends or repeat an earlier successful destination. Provider
delivery is not exactly-once.

A supplied idempotency key scopes enqueue deduplication to the queue. Use
distinct keys for distinct delivery operations. Completed entries with idempotency keys and dead letters
are retained for seven days, subject to cleanup by a later enqueue
or `PruneExpiredAsync`. Manual replay requires an explicit
`RequeueDeadLetterAsync` call. The in-memory queue and its deduplication table
are process-local. SQLite has bounded row counts and uses the local filesystem
for durability.

Message bodies, attachments and recipient addresses are stored in plaintext
in queued jobs and dead letters. Keep the SQLite database and its sidecar
files in an application-controlled directory. Cleared and deleted content
can remain in database pages, sidecar files or backups. JSONL records contain
message text for local use. Avoid production secrets in notification bodies.

## HTTP endpoints

Configure trusted HTTPS DNS hosts on port 443. HTTP adapters disable redirects,
proxies and cookies. DNS is resolved at connection time and the socket is
connected directly to a checked public IPv4 address while retaining normal
hostname and certificate validation. IPv6-only destinations are outside this
transport profile. Apply a network egress policy in sensitive environments.

Signed webhooks send `X-Signal-Timestamp` and `X-Signal-Signature`. The
signature is uppercase hexadecimal HMAC-SHA-256 of the ASCII Unix seconds
and a dot followed by the exact request bytes. Receivers should verify with
a constant-time comparison, enforce a bounded time window, and reject replay
using their own request history.

Cloud push, SMS, Teams, SignalR, desktop channels, recurring scheduling and a
transactional application outbox are outside this implementation.
