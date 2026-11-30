using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Sunmeat.Signal.Extensions.DependencyInjection;

public sealed record SignalWorkerOptions
{
    public TimeSpan Lease { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
}

public static class SignalWorkerServiceCollectionExtensions
{
    public static IServiceCollection AddSignalWorker(this IServiceCollection services, SignalWorkerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        options ??= new();
        NotificationJobCodec.ValidateLease(options.Lease);
        if (options.PollInterval < TimeSpan.FromMilliseconds(50) || options.PollInterval > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(options));
        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, HostedNotificationWorker>());
        return services;
    }
}

internal sealed class HostedNotificationWorker(IServiceScopeFactory scopeFactory, SignalWorkerOptions options)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool processed;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var client = scope.ServiceProvider.GetRequiredService<SignalClient>();
                var queue = scope.ServiceProvider.GetRequiredService<INotificationQueue>();
                processed = await new NotificationWorker(client, queue).RunOnceAsync(options.Lease, stoppingToken)
                    .ConfigureAwait(false);
            }
            if (!processed)
                await Task.Delay(options.PollInterval, stoppingToken).ConfigureAwait(false);
        }
    }
}
