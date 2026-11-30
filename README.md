![Sunmeat.Signal logo](https://raw.githubusercontent.com/sunmeat/signal/main/docs/signal.png)

# Sunmeat.Signal

**One message. Every channel.**

[![NuGet](https://img.shields.io/nuget/v/Sunmeat.Signal)](https://www.nuget.org/packages/Sunmeat.Signal)
[![CI](https://github.com/sunmeat/signal/actions/workflows/ci.yml/badge.svg)](https://github.com/sunmeat/signal/actions/workflows/ci.yml)
[![MIT](https://img.shields.io/badge/license-MIT-blue)](https://github.com/sunmeat/signal/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%20%7C%2011-512BD4)](https://dotnet.microsoft.com/)

[Українська](https://github.com/sunmeat/signal/blob/main/README.uk.md)

## Install

```sh
dotnet add package Sunmeat.Signal --version 1.0.0
```

## Quick start

```csharp
using Sunmeat.Signal;

await Signal.SendAsync("Hello, world!");

var memory = new InMemoryChannel();
var client = Signal.Create(options => options.AddChannel(memory));
var queue = new InMemoryNotificationQueue();

await client.Message("The export is ready.")
    .Title("Export completed")
    .Priority(NotificationPriority.High)
    .EnqueueAsync(queue, idempotencyKey: "export-42");

await new NotificationWorker(client, queue).RunOnceAsync(TimeSpan.FromMinutes(1));
Console.WriteLine($"Recorded notifications: {memory.Snapshot().Length}");
```

## Channels

| Channel | Format | Attachments |
| --- | --- | --- |
| Console, JSONL, in-memory | Text | — |
| SMTP STARTTLS | Text, HTML | Up to 8 files totaling 4 MiB |
| Telegram Bot API | Text | — |
| Discord and Slack | Text via incoming webhook | — |
| HTTPS webhook | JSON with optional HMAC-SHA-256 signature | — |

Network delivery requires explicit channel configuration. Signal supports
named routes, fallback, recipient preferences, preview, English and Ukrainian
templates, and bounded retries. SQLite and DI registration are optional packages.

[Delivery and security documentation](https://github.com/sunmeat/signal/blob/main/docs/delivery.md)

## Sunmeat ecosystem

[Prism](https://github.com/sunmeat/prism) · [Pulse](https://github.com/sunmeat/pulse) · [Guard](https://github.com/sunmeat/guard) · [Diff](https://github.com/sunmeat/diff) · [Morph](https://github.com/sunmeat/morph) · [Forge](https://github.com/sunmeat/forge) · [Lens](https://github.com/sunmeat/lens) · [Nexus](https://github.com/sunmeat/nexus) · [Vault](https://github.com/sunmeat/vault)

## ❤️ Support the project

[![Support development](https://img.shields.io/badge/Support_development-EA4AAA?style=for-the-badge)](https://sunmeat.dev/support)
[![Patreon](https://img.shields.io/badge/Patreon-000000?style=for-the-badge&logo=patreon)](https://www.patreon.com/sunmeat)
[![Monobank](https://img.shields.io/badge/Monobank-181717?style=for-the-badge)](https://send.monobank.ua/2YRyvEGWAn)
[![Star on GitHub](https://img.shields.io/badge/Star_on_GitHub-181717?style=for-the-badge)](https://github.com/sunmeat/signal)

Copyright © 2026 Oleksandr Zahoruiko · [sunmeat.dev](https://sunmeat.dev/)
