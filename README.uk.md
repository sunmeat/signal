![Логотип Sunmeat.Signal](https://raw.githubusercontent.com/sunmeat/signal/main/docs/signal.png)

# Sunmeat.Signal

**One message. Every channel.**

Бібліотека сповіщень для .NET 8–11. Відправляйте повідомлення напряму, перевіряйте маршрути в режимі preview або відкладайте доставку через чергу SQLite. Основний пакет не має зовнішніх залежностей.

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

## Попередній перегляд для Telegram

Отримайте токен бота й ідентифікатор чату зі змінних середовища. Приклад виконує лише попередній перегляд.

```csharp
using Sunmeat.Signal;

public static class TelegramExample
{
    public static async Task PreviewAsync(CancellationToken cancellationToken = default)
    {
        var token = Environment.GetEnvironmentVariable("SIGNAL_TELEGRAM_BOT_TOKEN")
            ?? throw new InvalidOperationException("Configure the Telegram bot token.");
        var chatId = Environment.GetEnvironmentVariable("SIGNAL_TELEGRAM_CHAT_ID")
            ?? throw new InvalidOperationException("Configure the Telegram chat ID.");

        using var channel = HttpNotificationChannel.Telegram(token);
        var client = Signal.Create(options => options.AddChannel(channel));
        var preview = await client.Message("Deployment completed.")
            .Telegram(chatId)
            .PreviewDetailsAsync(cancellationToken);
        Console.WriteLine(preview.Single().Status);
    }
}
```

## Маршрути, локалізація й HTML-звіт

Режим preview повертає підготовлений текст і метадані вкладень для сумісних каналів. Резервний маршрут зупиняється після успіху або неоднозначної відповіді. Приклад записує автономний звіт із підсумками без вмісту повідомлень.

```csharp
using Sunmeat.Signal;

public static class RoutingExample
{
    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var memory = new InMemoryChannel();
        var template = new NotificationTemplate("Export {{id}} is ready.", "Експорт {{id}} готовий.");
        var client = Signal.Create(options =>
        {
            options.AddChannel(memory);
            options.UseConsole();
            options.Route("exports",
                new Destination("memory", new Recipient("operator") { Locale = "uk-UA" }),
                new Destination("console", new Recipient("local")));
            options.Render("memory", (message, recipient) => message with
            {
                Body = template.Render(new Dictionary<string, string> { ["id"] = "42" }, recipient.Locale).Body
            });
        });

        var message = client.Message("Export 42 is ready.").Title("Export complete").Route("exports");
        var preview = await message.PreviewDetailsAsync(cancellationToken);
        foreach (var destination in preview)
            Console.WriteLine($"{destination.Channel}: {destination.Status}");

        var results = await message.SendAsync(fallback: true, cancellationToken: cancellationToken);
        var report = DeliveryReport.RenderHtml(results, "uk");
        await File.WriteAllTextAsync("delivery-report.html", report, cancellationToken);
    }
}
```

## Черга SQLite і фоновий сервіс

У застосунку ASP.NET Core або Generic Host передайте `builder.Services` у `HostedExample.Configure`. Зберігайте базу в каталозі, доступному лише застосунку. Перед надсиланням відкладених повідомлень перевіряйте поточну згоду отримувача через `AuthorizeAsync`.

```sh
dotnet add package Sunmeat.Signal.Persistence.Sqlite --version 1.0.0
dotnet add package Sunmeat.Signal.Extensions.DependencyInjection --version 1.0.0
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Sunmeat.Signal;
using Sunmeat.Signal.Extensions.DependencyInjection;
using Sunmeat.Signal.Persistence.Sqlite;

public static class HostedExample
{
    public static void Configure(IServiceCollection services, string sqlitePath)
    {
        services.AddSignal(options => options.UseConsole());
        services.AddSingleton<INotificationQueue>(_ => new SqliteNotificationQueue(sqlitePath));
        services.AddSignalWorker(new SignalWorkerOptions
        {
            Lease = TimeSpan.FromMinutes(2),
            PollInterval = TimeSpan.FromSeconds(1)
        });
    }

    public static ValueTask<string> ScheduleAsync(SignalClient signal, INotificationQueue queue,
        CancellationToken cancellationToken = default)
    {
        return signal.Message("The nightly export is ready.")
            .EnqueueAsync(queue, due: DateTimeOffset.UtcNow.AddMinutes(5),
                idempotencyKey: "export:42:operator", cancellationToken: cancellationToken);
    }
}
```

## Гарантії доставки

`Accepted` означає приймання провайдером. Після збою та відновлення оренди можливі дублікати. Ключ ідемпотентності запобігає повторному додаванню в межах черги та строку зберігання.

[Відповідність початковому ТЗ](https://github.com/sunmeat/signal/blob/main/docs/specification-status.md)

## Збірка пакетів

Із кореня репозиторію з .NET 11 SDK зберіть три пакети та символи для ядра. Файли з’являться в `artifacts`.

```sh
dotnet pack -c Release -o artifacts
```

## Екосистема Sunmeat

[Prism](https://github.com/sunmeat/prism) · [Pulse](https://github.com/sunmeat/pulse) · [Guard](https://github.com/sunmeat/guard) · [Diff](https://github.com/sunmeat/diff) · [Morph](https://github.com/sunmeat/morph) · [Forge](https://github.com/sunmeat/forge) · [Lens](https://github.com/sunmeat/lens) · [Nexus](https://github.com/sunmeat/nexus) · [Vault](https://github.com/sunmeat/vault)

## ❤️ Підтримайте проєкт

[![Підтримати розробку](https://img.shields.io/badge/Support_development-EA4AAA?style=for-the-badge)](https://sunmeat.dev/support)
[![Patreon](https://img.shields.io/badge/Patreon-000000?style=for-the-badge&logo=patreon)](https://www.patreon.com/sunmeat)
[![Monobank](https://img.shields.io/badge/Monobank-181717?style=for-the-badge)](https://send.monobank.ua/2YRyvEGWAn)
[![Star on GitHub](https://img.shields.io/badge/Star_on_GitHub-181717?style=for-the-badge)](https://github.com/sunmeat/signal)

Copyright © 2026 Oleksandr Zahoruiko · [sunmeat.dev](https://sunmeat.dev/)
