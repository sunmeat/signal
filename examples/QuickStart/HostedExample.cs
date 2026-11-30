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
