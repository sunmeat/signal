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
