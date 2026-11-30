# Original specification coverage

This page tracks the initial project brief. Package version 1.0.0 is unchanged.

| Brief sections | Implemented | Remaining |
| --- | --- | --- |
| 5–13 · Core and local channels | Fluent API, unified message and result types, priorities, categories, console, JSONL, bounded memory, provider interface | Full multi-address/device recipient profiles and group management |
| 14–28 · Network channels | SMTP STARTTLS with HTML and attachments, Telegram bot messages, Discord and Slack webhooks, HTTPS webhooks with HMAC and public IPv4 restrictions | Provider SDK adapters, Teams, SMS, WhatsApp, Viber, FCM, APNs, Web Push, and live provider certification |
| 29–31 · Application channels | Extensible channel contract and local memory channel | Recipient inbox with read state, SignalR, and desktop delivery |
| 32–39 · Routing and rendering | Named routes, sequential fan-out and fallback, preference snapshots, live authorization hook, localized templates, per-channel renderers, email attachments | Quiet hours, time zones, subscription management, richer layout templates, and custom routing strategies |
| 40–49 · Scheduling and persistence | Due times and expiry, memory and SQLite queues, lease recovery, enqueue deduplication, and dead letters with manual replay | Recurrence, transactional outbox, delivery callbacks and receipts, per-attempt history and additional database providers |
| 50–58 · Execution and hosting | Per-client channel quotas and concurrency limits, bounded retries, middleware, DI registration, scoped hosted queue worker | Circuit breakers, provider health checks, dedicated batch APIs, digests, event hooks, and typed HTTP registrations |
| 59–66 · Operational features | Status counters, offline bilingual aggregate HTML report, rendered preview, redacted standard records and optional HTTP signature | Live dashboard, provider/channel trend history, queue latency and confirmation metrics, report search and filters |
| 67–75 · Ecosystem and tools | Links to ecosystem projects and compiled local examples | Direct integrations with other Sunmeat packages, CLI, interactive Playground |
| 76–99 · Packaging and verification | Bilingual READMEs, funding links, MIT, package icon, .NET 8–11, checks for compiled examples and package contents, CI matrix, tests and local preview benchmark | Specialized demonstration applications and provider-specific end-to-end tests |

The minimum list in §98 has implementations for its named channel, routing,
queue, template, DI and packaging features. Live services require explicit
configuration. Transport acceptance, queue acceptance, and recipient
delivery have distinct meanings. See the [delivery guide](https://github.com/sunmeat/signal/blob/main/docs/delivery.md).
