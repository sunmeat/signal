![Логотип Sunmeat.Signal](https://raw.githubusercontent.com/sunmeat/signal/main/docs/signal.png)

# Sunmeat.Signal

**One message. Every channel.**

[![NuGet](https://img.shields.io/nuget/v/Sunmeat.Signal)](https://www.nuget.org/packages/Sunmeat.Signal)
[![CI](https://github.com/sunmeat/signal/actions/workflows/ci.yml/badge.svg)](https://github.com/sunmeat/signal/actions/workflows/ci.yml)
[![MIT](https://img.shields.io/badge/license-MIT-blue)](https://github.com/sunmeat/signal/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%20%7C%2011-512BD4)](https://dotnet.microsoft.com/)

[English](https://github.com/sunmeat/signal/blob/main/README.md)

## Встановлення

```sh
dotnet add package Sunmeat.Signal --version 1.0.0
```

## Швидкий старт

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

## Канали

| Канал | Формат | Вкладення |
| --- | --- | --- |
| Консоль, JSONL, пам’ять | Текст | — |
| SMTP STARTTLS | Текст, HTML | До 8 файлів зі спільним лімітом 4 МіБ |
| Telegram Bot API | Текст | — |
| Discord та Slack | Текст у вхідному webhook | — |
| Webhook HTTPS | JSON, опційний підпис HMAC-SHA-256 | — |

Мережеві провайдери підключаються явно. Доступні маршрути, резервні канали,
налаштування отримувачів, preview, шаблони англійською й українською та
обмежені повтори. SQLite та реєстрація в DI доступні окремими пакетами.

[Документація з доставки та безпеки](https://github.com/sunmeat/signal/blob/main/docs/uk/delivery.md)

## Екосистема Sunmeat

[Prism](https://github.com/sunmeat/prism) · [Pulse](https://github.com/sunmeat/pulse) · [Guard](https://github.com/sunmeat/guard) · [Diff](https://github.com/sunmeat/diff) · [Morph](https://github.com/sunmeat/morph) · [Forge](https://github.com/sunmeat/forge) · [Lens](https://github.com/sunmeat/lens) · [Nexus](https://github.com/sunmeat/nexus) · [Vault](https://github.com/sunmeat/vault)

## ❤️ Підтримайте проєкт

[![Підтримати розробку](https://img.shields.io/badge/Support_development-EA4AAA?style=for-the-badge)](https://sunmeat.dev/support)
[![Patreon](https://img.shields.io/badge/Patreon-000000?style=for-the-badge&logo=patreon)](https://www.patreon.com/sunmeat)
[![Monobank](https://img.shields.io/badge/Monobank-181717?style=for-the-badge)](https://send.monobank.ua/2YRyvEGWAn)
[![Star on GitHub](https://img.shields.io/badge/Star_on_GitHub-181717?style=for-the-badge)](https://github.com/sunmeat/signal)

Copyright © 2026 Oleksandr Zahoruiko · [sunmeat.dev](https://sunmeat.dev/)
