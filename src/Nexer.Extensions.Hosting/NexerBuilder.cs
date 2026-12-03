using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting;

/// <summary>Configures the Nexer application registered by <c>AddNexer</c>.</summary>
public sealed class NexerBuilder
{
    internal NexerBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers <typeparamref name="TWindow"/> as a transient service (if not already registered) and opens it when the
    /// application starts. Startup windows are added in registration order, so the last one ends up in front.
    /// </summary>
    public NexerBuilder AddStartupWindow<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWindow>()
        where TWindow : Window
    {
        Services.TryAddTransient<TWindow>();
        Services.Configure<NexerHostOptions>(o => o.StartupWindows.Add(typeof(TWindow)));
        return this;
    }

    /// <summary>
    /// Registers <typeparamref name="TWindow"/> as a transient service so it can be resolved later, e.g. by injecting
    /// <see cref="IServiceProvider"/> and calling <c>GetRequiredService&lt;TWindow&gt;()</c> from a command handler.
    /// </summary>
    public NexerBuilder AddWindow<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWindow>()
        where TWindow : Window
    {
        Services.TryAddTransient<TWindow>();
        return this;
    }

    /// <summary>Configures <see cref="NexerHostOptions"/>.</summary>
    public NexerBuilder Configure(Action<NexerHostOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Services.Configure(configure);
        return this;
    }
}
