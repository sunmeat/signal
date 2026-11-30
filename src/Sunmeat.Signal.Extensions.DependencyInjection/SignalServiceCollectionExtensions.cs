using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sunmeat.Signal.Extensions.DependencyInjection;

public static class SignalServiceCollectionExtensions
{
    public static IServiceCollection AddSignal(this IServiceCollection services, Action<SignalOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.TryAddSingleton(_ => Signal.Create(configure));
        return services;
    }
}
