using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting;

/// <summary>Registers a Nexer application with the .NET generic host.</summary>
public static class NexerServiceCollectionExtensions
{
    private const string ConsoleLoggerProvider = "Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider";

    /// <summary>
    /// Registers <typeparamref name="TApplication"/> (a singleton, also resolvable as <see cref="Application"/>) and a
    /// hosted service that runs it on a terminal while the host runs. Also removes the console logger provider registered
    /// so far, since log output on the console would corrupt the screen; add file or other loggers instead.
    /// </summary>
    public static NexerBuilder AddNexer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TApplication>(
        this IHostApplicationBuilder builder, Action<NexerHostOptions>? configure = null)
        where TApplication : Application
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        for (int i = services.Count - 1; i >= 0; i--)
        {
            var d = services[i];
            if (d.ServiceType == typeof(ILoggerProvider) && !d.IsKeyedService && d.ImplementationType?.FullName == ConsoleLoggerProvider)
            {
                services.RemoveAt(i);
            }
        }

        return services.AddNexer<TApplication>(configure);
    }

    /// <summary>
    /// Registers <typeparamref name="TApplication"/> (a singleton, also resolvable as <see cref="Application"/>) and a
    /// hosted service that runs it on a terminal while the host runs. Unlike the <see cref="IHostApplicationBuilder"/>
    /// overload, this leaves logging alone: make sure no logger writes to the console.
    /// </summary>
    /// <exception cref="InvalidOperationException">An application is already registered.</exception>
    public static NexerBuilder AddNexer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TApplication>(
        this IServiceCollection services, Action<NexerHostOptions>? configure = null)
        where TApplication : Application
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(Application)))
        {
            throw new InvalidOperationException("A Nexer application is already registered; call AddNexer once.");
        }

        services.AddOptions<NexerHostOptions>();
        if (configure != null) services.Configure(configure);
        services.AddSingleton<TApplication>();
        if (typeof(TApplication) != typeof(Application))
        {
            services.AddSingleton<Application>(sp => sp.GetRequiredService<TApplication>());
        }

        services.AddHostedService<NexerHostedService>();
        return new NexerBuilder(services);
    }
}
