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
