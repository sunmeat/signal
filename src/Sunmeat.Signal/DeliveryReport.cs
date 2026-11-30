using System.Globalization;
using System.Text;

namespace Sunmeat.Signal;

public static class DeliveryReport
{
    /// <summary>Creates an offline HTML summary from delivery results without including channel names or message content.</summary>
    public static string RenderHtml(IEnumerable<DeliveryResult> results, string language = "en")
    {
        ArgumentNullException.ThrowIfNull(results);
        var uk = string.Equals(language, "uk", StringComparison.OrdinalIgnoreCase) ||
            language.StartsWith("uk-", StringComparison.OrdinalIgnoreCase);
        var statuses = Enum.GetValues<DeliveryStatus>();
        var counts = statuses.ToDictionary(status => status, _ => 0L);
        long retries = 0;
        foreach (var result in results)
        {
            if (!counts.TryGetValue(result.Status, out var count))
                throw new ArgumentException("The result contains an unknown delivery status.", nameof(results));
            counts[result.Status] = checked(count + 1);
            retries = checked(retries + Math.Max(0L, (long)result.Attempts - 1));
        }

        var title = uk ? "Звіт про доставку" : "Delivery report";
        var html = new StringBuilder($$"""
            <!doctype html>
            <html lang="{{(uk ? "uk" : "en")}}">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>{{title}}</title>
            <style>
            :root { color-scheme: light dark; }
            body { font: 1rem/1.5 system-ui; margin: 3rem auto; max-width: 44rem; padding: 0 1rem; }
            table { width: 100%; border-collapse: collapse; }
            th, td { border-bottom: 1px solid GrayText; padding: .75rem; text-align: left; }
            td { text-align: right; font-variant-numeric: tabular-nums; }
            </style>
            <h1>{{title}}</h1>
            <p>{{(uk ? "Повторні спроби" : "Retry attempts")}} {{retries.ToString(CultureInfo.InvariantCulture)}}</p>
            <table><thead><tr><th>{{(uk ? "Результат" : "Outcome")}}</th><th>{{(uk ? "Кількість" : "Count")}}</th></tr></thead><tbody>
            """);
        foreach (var status in statuses)
            html.Append("<tr><th scope=\"row\">").Append(Label(status, uk)).Append("</th><td>")
                .Append(counts[status].ToString(CultureInfo.InvariantCulture)).AppendLine("</td></tr>");
        html.AppendLine("</tbody></table>");
        html.AppendLine(uk
            ? "<p>Прийнято означає, що провайдер прийняв запит. Доставка отримувачу потребує окремого підтвердження.</p>"
            : "<p>Accepted means the provider acknowledged the request. Delivery to the recipient requires separate confirmation.</p>");
        return html.AppendLine("</html>").ToString();
    }

    private static string Label(DeliveryStatus status, bool uk) => (status, uk) switch
    {
        (DeliveryStatus.DeliveredLocally, true) => "Доставлено локально",
        (DeliveryStatus.Accepted, true) => "Прийнято провайдером",
        (DeliveryStatus.Suppressed, true) => "Заблоковано політикою",
        (DeliveryStatus.Preview, true) => "Попередній перегляд",
        (DeliveryStatus.Rejected, true) => "Відхилено",
        (DeliveryStatus.TransientFailure, true) => "Тимчасова помилка",
        (DeliveryStatus.Unknown, true) => "Результат невідомий",
        (DeliveryStatus.DeliveredLocally, false) => "Delivered locally",
        (DeliveryStatus.Accepted, false) => "Accepted by provider",
        (DeliveryStatus.TransientFailure, false) => "Transient failure",
        _ => status.ToString()
    };
}
